using AgencyManager.Infrastructure.Services;
using Microsoft.Data.Sqlite;

namespace AgencyManager.Infrastructure.Data;

/// <summary>
/// توحيد مسار قاعدة البيانات والنسخ الاحتياطية في مجلد دائم واحد (%LocalAppData%\VividPulse)
/// مع ترحيل غير إتلافي للبيانات والنسخ الاحتياطية السابقة من مجلدات التشغيل القديمة عند أول تشغيل.
/// </summary>
public static class DatabasePathResolver
{
    public const string DatabaseFileName = "agency_system.db";
    private const string MigrationMarkerFileName = ".unified_storage_v1";

    public static string GetDefaultCanonicalRoot() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VividPulse");

    public static string GetDefaultCanonicalDatabasePath() =>
        Path.Combine(GetDefaultCanonicalRoot(), DatabaseFileName);

    public static string ResolveCanonicalDatabasePath(
        string? baseDirectory = null,
        string? canonicalRootOverride = null,
        IEnumerable<string>? extraCandidateDirs = null)
    {
        var effectiveBaseDir = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppDomain.CurrentDomain.BaseDirectory
            : baseDirectory;

        var canonicalRoot = string.IsNullOrWhiteSpace(canonicalRootOverride)
            ? GetDefaultCanonicalRoot()
            : canonicalRootOverride;

        if (!EnsureWritableDirectory(canonicalRoot))
        {
            return Path.Combine(effectiveBaseDir, DatabaseFileName);
        }

        var canonicalDb = Path.Combine(canonicalRoot, DatabaseFileName);
        var canonicalBackupsDir = Path.Combine(canonicalRoot, "backups");
        Directory.CreateDirectory(canonicalBackupsDir);

        var markerPath = Path.Combine(canonicalRoot, MigrationMarkerFileName);
        var canonicalExists = File.Exists(canonicalDb);
        var markerExists = File.Exists(markerPath);

        // المسار السريع بعد الترحيل الأول
        if (canonicalExists && markerExists)
        {
            return canonicalDb;
        }

        var candidates = BuildCandidateDirectories(effectiveBaseDir, canonicalRoot, extraCandidateDirs);

        // ترحيل كل النسخ الاحتياطية غير المنسوخة بعد إلى المجلد الموحد
        CopyMissingBackups(candidates, canonicalBackupsDir);

        var canonicalScore = canonicalExists ? ScoreDatabaseRichness(canonicalDb) : -1;
        if (!canonicalExists || (!markerExists && canonicalScore == 0))
        {
            var bestCandidate = SelectRichestValidDatabase(candidates);
            if (bestCandidate.HasValue && bestCandidate.Value.Score > canonicalScore)
            {
                if (canonicalExists)
                {
                    var safetyBackup = Path.Combine(
                        canonicalBackupsDir,
                        $"pre_unify_empty_{DateTime.Now:yyyyMMdd_HHmmss_fff}.db");
                    try { CopyDatabaseSafe(canonicalDb, safetyBackup); } catch { }
                }

                CopyDatabaseSafe(bestCandidate.Value.Path, canonicalDb);
            }
        }

        try
        {
            AtomicFileWriter.WriteAllTextAtomic(
                markerPath,
                $"unified_at_utc={DateTime.UtcNow:O}");
        }
        catch { }

        return canonicalDb;
    }

    public static IReadOnlyList<string> BuildCandidateDirectories(
        string baseDirectory,
        string canonicalRoot,
        IEnumerable<string>? extraCandidateDirs = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();

        void TryAdd(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                var full = Path.GetFullPath(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.Equals(full, Path.GetFullPath(canonicalRoot), StringComparison.OrdinalIgnoreCase)) return;
                if (Directory.Exists(full) && seen.Add(full))
                {
                    list.Add(full);
                }
            }
            catch { }
        }

        if (extraCandidateDirs != null)
        {
            foreach (var extra in extraCandidateDirs)
            {
                TryAdd(extra);
            }
        }

        TryAdd(baseDirectory);

        var localProgramsVivid = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "VividPulse");
        TryAdd(localProgramsVivid);

        // استكشاف مجلدات التطوير والإطلاق في بيئة المطور فقط إن كانت موجودة على القرص
        try
        {
            var probe = new DirectoryInfo(baseDirectory);
            for (int depth = 0; depth < 6 && probe != null; depth++, probe = probe.Parent)
            {
                TryAdd(Path.Combine(probe.FullName, "src", "AgencyManager.Desktop", "bin", "Debug", "net10.0-windows10.0.19041.0"));
                TryAdd(Path.Combine(probe.FullName, "src", "AgencyManager.Desktop", "bin", "Release", "net10.0-windows10.0.19041.0"));
                TryAdd(Path.Combine(probe.FullName, "release", "desktop-win64"));
            }
        }
        catch { }

        return list;
    }

    private static (string Path, int Score, DateTime LastWriteUtc, long Size)? SelectRichestValidDatabase(
        IReadOnlyList<string> candidateDirs)
    {
        (string Path, int Score, DateTime LastWriteUtc, long Size)? best = null;

        foreach (var dir in candidateDirs)
        {
            var dbPath = Path.Combine(dir, DatabaseFileName);
            if (!File.Exists(dbPath)) continue;

            var score = ScoreDatabaseRichness(dbPath);
            if (score < 0) continue;

            var info = new FileInfo(dbPath);
            if (!best.HasValue ||
                score > best.Value.Score ||
                (score == best.Value.Score && info.LastWriteTimeUtc > best.Value.LastWriteUtc) ||
                (score == best.Value.Score && info.LastWriteTimeUtc == best.Value.LastWriteUtc && info.Length > best.Value.Size))
            {
                best = (dbPath, score, info.LastWriteTimeUtc, info.Length);
            }
        }

        return best;
    }

    /// <summary>
    /// تقييم ثراء قاعدة البيانات بالبيانات الفعلية لاختيار النسخة الحقيقية بدل النسخ الفارغة المنشأة حديثاً.
    /// يُعيد -1 إن كانت القاعدة معطوبة أو غير صالحة.
    /// </summary>
    public static int ScoreDatabaseRichness(string dbPath)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath)) return -1;
        if (!SqliteDurabilityHelper.RunQuickIntegrityCheck(dbPath, out _)) return -1;

        var tempCopy = Path.Combine(Path.GetTempPath(), $"vp_probe_{Guid.NewGuid():N}.db");
        try
        {
            using (var src = new SqliteConnection(SqliteDurabilityHelper.BuildConnectionString(dbPath, pooling: false)))
            using (var dst = new SqliteConnection(SqliteDurabilityHelper.BuildConnectionString(tempCopy, pooling: false)))
            {
                src.Open();
                SqliteDurabilityHelper.ConfigureConnection(src, enableWal: false);
                dst.Open();
                src.BackupDatabase(dst);
            }

            using var conn = new SqliteConnection(SqliteDurabilityHelper.BuildConnectionString(tempCopy, readOnly: true, pooling: false));
            conn.Open();

            int QueryCount(string table)
            {
                using var existsCmd = conn.CreateCommand();
                existsCmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name;";
                existsCmd.Parameters.AddWithValue("$name", table);
                if (existsCmd.ExecuteScalar() is null) return 0;

                using var cntCmd = conn.CreateCommand();
                cntCmd.CommandText = $"SELECT COUNT(*) FROM \"{table}\";";
                return Convert.ToInt32(cntCmd.ExecuteScalar());
            }

            var clients = QueryCount("Clients");
            var contracts = QueryCount("Contracts");
            var payments = QueryCount("PaymentRecords");
            var tasks = QueryCount("TaskItems");
            var expenses = QueryCount("CompanyExpenses");
            var checks = QueryCount("BankChecks");
            var subs = QueryCount("SubscriptionItems");
            var members = QueryCount("TeamMembers");

            var businessScore =
                clients * 20 +
                contracts * 20 +
                payments * 10 +
                tasks * 10 +
                expenses * 10 +
                checks * 10 +
                subs * 10 +
                Math.Max(0, members - 1) * 15;

            return businessScore;
        }
        catch
        {
            return -1;
        }
        finally
        {
            try
            {
                SqliteConnection.ClearAllPools();
                SqliteDurabilityHelper.RemoveSidecarFiles(tempCopy);
                if (File.Exists(tempCopy)) File.Delete(tempCopy);
            }
            catch { }
        }
    }

    private static void CopyDatabaseSafe(string sourceDbPath, string destDbPath)
    {
        var destDir = Path.GetDirectoryName(destDbPath);
        if (!string.IsNullOrWhiteSpace(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        var tempStage = $"{destDbPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var src = new SqliteConnection(SqliteDurabilityHelper.BuildConnectionString(sourceDbPath, pooling: false)))
            using (var dst = new SqliteConnection(SqliteDurabilityHelper.BuildConnectionString(tempStage, pooling: false)))
            {
                src.Open();
                SqliteDurabilityHelper.ConfigureConnection(src, enableWal: false);
                dst.Open();
                src.BackupDatabase(dst);
            }

            SqliteConnection.ClearAllPools();
            if (!SqliteDurabilityHelper.RunQuickIntegrityCheck(tempStage, out var err))
            {
                throw new InvalidOperationException($"فشل التحقق من سلامة القاعدة المرحّلة: {err}");
            }

            SqliteDurabilityHelper.RemoveSidecarFiles(tempStage);
            SqliteDurabilityHelper.RemoveSidecarFiles(destDbPath);
            File.Move(tempStage, destDbPath, overwrite: true);
        }
        finally
        {
            try
            {
                SqliteConnection.ClearAllPools();
                SqliteDurabilityHelper.RemoveSidecarFiles(tempStage);
                if (File.Exists(tempStage)) File.Delete(tempStage);
            }
            catch { }
        }
    }

    private static void CopyMissingBackups(IReadOnlyList<string> candidateDirs, string canonicalBackupsDir)
    {
        foreach (var dir in candidateDirs)
        {
            var srcBackups = Path.Combine(dir, "backups");
            if (!Directory.Exists(srcBackups)) continue;

            try
            {
                foreach (var srcFile in Directory.EnumerateFiles(srcBackups))
                {
                    var ext = Path.GetExtension(srcFile);
                    if (!ext.Equals(".db", StringComparison.OrdinalIgnoreCase) &&
                        !ext.Equals(".agb", StringComparison.OrdinalIgnoreCase) &&
                        !ext.Equals(".agbp", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var destFile = Path.Combine(canonicalBackupsDir, Path.GetFileName(srcFile));
                    if (File.Exists(destFile)) continue;

                    File.Copy(srcFile, destFile, overwrite: false);
                    try
                    {
                        File.SetLastWriteTimeUtc(destFile, File.GetLastWriteTimeUtc(srcFile));
                    }
                    catch { }
                }
            }
            catch { }
        }
    }

    private static bool EnsureWritableDirectory(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $".vp_write_probe_{Guid.NewGuid():N}");
            using (File.Create(probe)) { }
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
