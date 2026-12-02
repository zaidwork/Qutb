using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgencyManager.Core.Interfaces;
using AgencyManager.Infrastructure.Data;
using Microsoft.Data.Sqlite;

namespace AgencyManager.Infrastructure.Services;

public class BackupFileInfo
{
    public string FileName { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public long SizeInBytes { get; set; }
    public bool IsEncrypted { get; set; }
    public bool IsPortable { get; set; }
    public string FormattedSize => SizeInBytes < 1024 * 1024
        ? $"{SizeInBytes / 1024.0:F1} KB"
        : $"{SizeInBytes / (1024.0 * 1024.0):F2} MB";
}

public sealed record BackupOperationResult(bool Success, string Message, string? FilePath = null);

public class BackupService
{
    private const string EncryptedBackupPurpose = "AgencyManager.EncryptedBackup.v2";
    private const string BackupHmacPurpose = "AgencyManager.EncryptedBackup.Hmac.v2";
    private const int PortablePbkdf2Iterations = 310_000;

    private readonly AppDbContext _context;

    public BackupService(AppDbContext context)
    {
        _context = context;
    }

    public string GetDatabasePath(string rootDirectory)
    {
        var localPath = Path.Combine(rootDirectory, DatabasePathResolver.DatabaseFileName);
        if (File.Exists(localPath)) return localPath;

        var canonicalDb = DatabasePathResolver.GetDefaultCanonicalDatabasePath();
        if (File.Exists(canonicalDb)) return canonicalDb;

        var binPath = Path.Combine(rootDirectory, "src", "AgencyManager.Desktop", "bin", "Debug", "net10.0-windows10.0.19041.0", DatabasePathResolver.DatabaseFileName);
        if (File.Exists(binPath)) return binPath;

        var baseAppPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, DatabasePathResolver.DatabaseFileName);
        if (File.Exists(baseAppPath)) return baseAppPath;

        return localPath;
    }

    public long GetDatabaseSize(string rootDirectory)
    {
        try
        {
            var path = GetDatabasePath(rootDirectory);
            if (File.Exists(path))
            {
                return new FileInfo(path).Length;
            }
        }
        catch { }
        return 0;
    }

    public string CreateDatabaseBackup(string rootDirectory, string? explicitDbPath = null, string prefix = "agency_backup_")
    {
        var backupDir = Path.Combine(rootDirectory, "backups");
        Directory.CreateDirectory(backupDir);

        var sourceDbPath = !string.IsNullOrWhiteSpace(explicitDbPath) ? explicitDbPath : GetDatabasePath(rootDirectory);
        if (!File.Exists(sourceDbPath)) return string.Empty;

        var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
        var destinationPath = Path.Combine(backupDir, $"{prefix}{timestamp}.db");
        var tempStagePath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            using (var srcConn = new SqliteConnection(SqliteDurabilityHelper.BuildConnectionString(sourceDbPath, pooling: false)))
            using (var dstConn = new SqliteConnection(SqliteDurabilityHelper.BuildConnectionString(tempStagePath, pooling: false)))
            {
                srcConn.Open();
                SqliteDurabilityHelper.ConfigureConnection(srcConn, enableWal: false);
                dstConn.Open();
                srcConn.BackupDatabase(dstConn);
            }

            if (!SqliteDurabilityHelper.RunQuickIntegrityCheck(tempStagePath, out var err))
            {
                throw new InvalidOperationException($"فشل التحقق من سلامة النسخة الاحتياطية: {err}");
            }

            SqliteDurabilityHelper.RemoveSidecarFiles(tempStagePath);
            File.Move(tempStagePath, destinationPath, overwrite: true);
            return destinationPath;
        }
        finally
        {
            try { if (File.Exists(tempStagePath)) File.Delete(tempStagePath); } catch { }
        }
    }

    public string CreateEncryptedBackup(string rootDirectory, ISecurityService security, string? explicitDbPath = null, string prefix = "agency_secure_")
    {
        ArgumentNullException.ThrowIfNull(security);
        var backupDir = Path.Combine(rootDirectory, "backups");
        Directory.CreateDirectory(backupDir);

        var sourceDbPath = !string.IsNullOrWhiteSpace(explicitDbPath) ? explicitDbPath : GetDatabasePath(rootDirectory);
        if (!File.Exists(sourceDbPath)) return string.Empty;

        var stagingDir = Path.Combine(backupDir, ".staging");
        Directory.CreateDirectory(stagingDir);
        var tempDbSnapshot = Path.Combine(stagingDir, $"agb_snap_{Guid.NewGuid():N}.db");
        try
        {
            using (var srcConn = new SqliteConnection(SqliteDurabilityHelper.BuildConnectionString(sourceDbPath, pooling: false)))
            using (var snapConn = new SqliteConnection(SqliteDurabilityHelper.BuildConnectionString(tempDbSnapshot, pooling: false)))
            {
                srcConn.Open();
                SqliteDurabilityHelper.ConfigureConnection(srcConn, enableWal: false);
                snapConn.Open();
                srcConn.BackupDatabase(snapConn);
            }

            SqliteConnection.ClearAllPools();
            var rawBytes = File.ReadAllBytes(tempDbSnapshot);

            using var compressedStream = new MemoryStream();
            using (var gzip = new GZipStream(compressedStream, CompressionLevel.Optimal, leaveOpen: true))
            {
                gzip.Write(rawBytes, 0, rawBytes.Length);
            }

            var b64Compressed = Convert.ToBase64String(compressedStream.ToArray());
            var sealedPayload = security.SealRecord(b64Compressed, EncryptedBackupPurpose);
            var hmac = security.ComputeHmac(sealedPayload, BackupHmacPurpose);

            var envelopeJson = JsonSerializer.Serialize(new EncryptedBackupEnvelope
            {
                Format = "AGB2",
                CreatedAtUtc = DateTime.UtcNow,
                SealedPayload = sealedPayload,
                HmacSignature = hmac
            });

            var destinationPath = Path.Combine(backupDir, $"{prefix}{DateTime.Now:yyyyMMdd_HHmmss_fff}.agb");
            AtomicFileWriter.WriteAllTextAtomic(destinationPath, envelopeJson, Encoding.UTF8);
            return destinationPath;
        }
        finally
        {
            try
            {
                SqliteConnection.ClearAllPools();
                if (File.Exists(tempDbSnapshot)) File.Delete(tempDbSnapshot);
            }
            catch { }
        }
    }

    /// <summary>
    /// نسخة احتياطية محمولة ومضغوطة مشفرة بكلمة مرور قوية (PBKDF2-SHA256 + AES-256-GCM) قابلة للاستعادة على أي جهاز جديد.
    /// </summary>
    public string CreatePortableEncryptedBackup(string rootDirectory, string passphrase, string? explicitDbPath = null)
    {
        if (string.IsNullOrWhiteSpace(passphrase) || passphrase.Trim().Length < 8)
        {
            throw new ArgumentException("كلمة مرور النسخة المحمولة يجب أن تكون 8 أحرف على الأقل.");
        }

        var backupDir = Path.Combine(rootDirectory, "backups");
        Directory.CreateDirectory(backupDir);

        var sourceDbPath = !string.IsNullOrWhiteSpace(explicitDbPath) ? explicitDbPath : GetDatabasePath(rootDirectory);
        if (!File.Exists(sourceDbPath)) return string.Empty;

        var stagingDir = Path.Combine(backupDir, ".staging");
        Directory.CreateDirectory(stagingDir);
        var tempDbSnapshot = Path.Combine(stagingDir, $"agbp_snap_{Guid.NewGuid():N}.db");
        try
        {
            using (var srcConn = new SqliteConnection(SqliteDurabilityHelper.BuildConnectionString(sourceDbPath, pooling: false)))
            using (var snapConn = new SqliteConnection(SqliteDurabilityHelper.BuildConnectionString(tempDbSnapshot, pooling: false)))
            {
                srcConn.Open();
                SqliteDurabilityHelper.ConfigureConnection(srcConn, enableWal: false);
                snapConn.Open();
                srcConn.BackupDatabase(snapConn);
            }

            SqliteConnection.ClearAllPools();
            var rawBytes = File.ReadAllBytes(tempDbSnapshot);

            using var compressedStream = new MemoryStream();
            using (var gzip = new GZipStream(compressedStream, CompressionLevel.Optimal, leaveOpen: true))
            {
                gzip.Write(rawBytes, 0, rawBytes.Length);
            }
            var gzBytes = compressedStream.ToArray();

            var salt = RandomNumberGenerator.GetBytes(16);
            var key = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(passphrase.Trim()),
                salt,
                PortablePbkdf2Iterations,
                HashAlgorithmName.SHA256,
                32);

            var nonce = RandomNumberGenerator.GetBytes(12);
            var cipher = new byte[gzBytes.Length];
            var tag = new byte[16];
            using (var aes = new AesGcm(key, 16))
            {
                aes.Encrypt(nonce, gzBytes, cipher, tag);
            }
            CryptographicOperations.ZeroMemory(key);

            var envelope = new PortableBackupEnvelope
            {
                Format = "AGBP1",
                Iterations = PortablePbkdf2Iterations,
                SaltBase64 = Convert.ToBase64String(salt),
                NonceBase64 = Convert.ToBase64String(nonce),
                TagBase64 = Convert.ToBase64String(tag),
                CipherBase64 = Convert.ToBase64String(cipher),
                CreatedAtUtc = DateTime.UtcNow
            };

            var destPath = Path.Combine(backupDir, $"agency_portable_{DateTime.Now:yyyyMMdd_HHmmss_fff}.agbp");
            AtomicFileWriter.WriteAllTextAtomic(destPath, JsonSerializer.Serialize(envelope), Encoding.UTF8);
            return destPath;
        }
        finally
        {
            try
            {
                SqliteConnection.ClearAllPools();
                if (File.Exists(tempDbSnapshot)) File.Delete(tempDbSnapshot);
            }
            catch { }
        }
    }

    public const int MaxRestoredDbBytes = 256 * 1024 * 1024; // 256 MB حد أقصى لحماية الذاكرة من قنابل الضغط (GZip Bomb)
    private const long MaxEnvelopeFileBytes = 400L * 1024L * 1024L;
    private const int MaxPortableIterations = 2_000_000;

    public static byte[] DecompressBoundedGzip(byte[] compressedBytes, int maxBytes = MaxRestoredDbBytes)
    {
        using var inMs = new MemoryStream(compressedBytes);
        using var gz = new GZipStream(inMs, CompressionMode.Decompress);
        using var outMs = new MemoryStream();
        var buffer = new byte[81920];
        long totalRead = 0;
        int read;
        while ((read = gz.Read(buffer, 0, buffer.Length)) > 0)
        {
            totalRead += read;
            if (totalRead > maxBytes)
            {
                throw new InvalidDataException($"حجم البيانات بعد فك الضغط يتجاوز الحد الآمن ({maxBytes / (1024 * 1024)} MB).");
            }
            outMs.Write(buffer, 0, read);
        }
        return outMs.ToArray();
    }

    public BackupOperationResult RestorePortableEncryptedBackup(
        string portableFilePath,
        string rootDirectory,
        string passphrase,
        string? explicitDbPath = null)
    {
        if (string.IsNullOrWhiteSpace(portableFilePath) || !File.Exists(portableFilePath))
        {
            return new BackupOperationResult(false, "ملف النسخة المحمولة غير موجود.");
        }
        if (string.IsNullOrWhiteSpace(passphrase))
        {
            return new BackupOperationResult(false, "أدخل كلمة مرور فك تشفير النسخة المحمولة.");
        }

        try
        {
            if (new FileInfo(portableFilePath).Length > MaxEnvelopeFileBytes)
            {
                return new BackupOperationResult(false, "حجم ملف النسخة المحمولة يتجاوز الحد الآمن المسموح.");
            }
            var rawJson = File.ReadAllText(portableFilePath, Encoding.UTF8);
            var env = JsonSerializer.Deserialize<PortableBackupEnvelope>(rawJson);
            if (env == null || env.Format != "AGBP1" || env.Iterations < 100_000 || env.Iterations > MaxPortableIterations)
            {
                return new BackupOperationResult(false, "صيغة النسخة المحمولة غير مدعومة أو تالفة.");
            }

            var salt = Convert.FromBase64String(env.SaltBase64);
            var nonce = Convert.FromBase64String(env.NonceBase64);
            var tag = Convert.FromBase64String(env.TagBase64);
            var cipher = Convert.FromBase64String(env.CipherBase64);
            if (salt.Length < 16 || nonce.Length != 12 || tag.Length != 16 || cipher.Length == 0)
            {
                return new BackupOperationResult(false, "بيانات التشفير في النسخة المحمولة غير صالحة.");
            }

            var key = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(passphrase.Trim()),
                salt,
                env.Iterations,
                HashAlgorithmName.SHA256,
                32);

            var gzBytes = new byte[cipher.Length];
            try
            {
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(nonce, cipher, tag, gzBytes);
            }
            catch (CryptographicException)
            {
                return new BackupOperationResult(false, "كلمة المرور غير صحيحة أو أن ملف النسخة تالف.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }

            var dbBytes = DecompressBoundedGzip(gzBytes, MaxRestoredDbBytes);

            var targetDbPath = !string.IsNullOrWhiteSpace(explicitDbPath) ? explicitDbPath : GetDatabasePath(rootDirectory);
            return CommitVerifiedSqliteRestoreBytes(dbBytes, rootDirectory, targetDbPath);
        }
        catch (Exception ex)
        {
            return new BackupOperationResult(false, $"تعذر استعادة النسخة المحمولة: {ex.Message}");
        }
    }

    public BackupOperationResult RestoreDatabaseBackup(
        string backupFilePath,
        string rootDirectory,
        ISecurityService? security = null,
        string? explicitDbPath = null)
    {
        if (string.IsNullOrWhiteSpace(backupFilePath) || !File.Exists(backupFilePath))
        {
            return new BackupOperationResult(false, "ملف النسخة الاحتياطية المحدد غير موجود.");
        }

        var targetDbPath = !string.IsNullOrWhiteSpace(explicitDbPath) ? explicitDbPath : GetDatabasePath(rootDirectory);
        byte[] restoredBytes;

        try
        {
            if (backupFilePath.EndsWith(".agb", StringComparison.OrdinalIgnoreCase))
            {
                if (security == null)
                {
                    return new BackupOperationResult(false, "مطلوب خدمة التشفير لفك تشفير النسخة الاحتياطية المشفرة.");
                }

                if (new FileInfo(backupFilePath).Length > MaxEnvelopeFileBytes)
                {
                    return new BackupOperationResult(false, "حجم ملف النسخة الاحتياطية المشفرة يتجاوز الحد الآمن المسموح.");
                }
                var rawJson = File.ReadAllText(backupFilePath, Encoding.UTF8);
                var envelope = JsonSerializer.Deserialize<EncryptedBackupEnvelope>(rawJson);
                if (envelope == null ||
                    envelope.Format != "AGB2" ||
                    !security.VerifyHmac(envelope.SealedPayload, BackupHmacPurpose, envelope.HmacSignature) ||
                    !security.TryUnsealRecord(envelope.SealedPayload, EncryptedBackupPurpose, out var b64Compressed))
                {
                    return new BackupOperationResult(false, "فشل التحقق الأمني: النسخة الاحتياطية المشفرة تالفة أو تم العبث بها.");
                }

                var compressedBytes = Convert.FromBase64String(b64Compressed);
                restoredBytes = DecompressBoundedGzip(compressedBytes, MaxRestoredDbBytes);
            }
            else
            {
                var fileInfo = new FileInfo(backupFilePath);
                if (fileInfo.Length > MaxRestoredDbBytes)
                {
                    return new BackupOperationResult(false, "حجم ملف قاعدة البيانات يتجاوز الحد الآمن للاستعادة.");
                }
                restoredBytes = File.ReadAllBytes(backupFilePath);
            }

            return CommitVerifiedSqliteRestoreBytes(restoredBytes, rootDirectory, targetDbPath, security);
        }
        catch (Exception ex)
        {
            return new BackupOperationResult(false, $"تعذر استعادة النسخة الاحتياطية: {ex.Message}");
        }
    }

    private BackupOperationResult CommitVerifiedSqliteRestoreBytes(byte[] restoredBytes, string rootDirectory, string targetDbPath, ISecurityService? security = null)
    {
        if (restoredBytes.Length < 16 ||
            Encoding.ASCII.GetString(restoredBytes, 0, 15) != "SQLite format 3")
        {
            return new BackupOperationResult(false, "الملف المحدد لا يحتوي على قاعدة بيانات SQLite صالحة.");
        }

        var tempVerifyFile = $"{targetDbPath}.{Guid.NewGuid():N}.restore.tmp";
        try
        {
            AtomicFileWriter.WriteAllBytesAtomic(tempVerifyFile, restoredBytes);
            if (!SqliteDurabilityHelper.RunQuickIntegrityCheck(tempVerifyFile, out var checkErr))
            {
                return new BackupOperationResult(false, $"فشل فحص سلامة قاعدة البيانات (PRAGMA quick_check): {checkErr}");
            }

            if (File.Exists(targetDbPath))
            {
                SqliteDurabilityHelper.CheckpointWal(targetDbPath, truncate: true);
                if (security != null)
                {
                    CreateEncryptedBackup(rootDirectory, security, targetDbPath, "pre_restore_");
                }
                else
                {
                    CreateDatabaseBackup(rootDirectory, targetDbPath, "pre_restore_");
                }
            }

            SqliteConnection.ClearAllPools();
            SqliteDurabilityHelper.RemoveSidecarFiles(targetDbPath);
            File.Move(tempVerifyFile, targetDbPath, overwrite: true);

            using (var conn = new SqliteConnection(SqliteDurabilityHelper.BuildConnectionString(targetDbPath, pooling: false)))
            {
                conn.Open();
                SqliteDurabilityHelper.ConfigureConnection(conn, enableWal: true);
            }

            return new BackupOperationResult(true, "تمت استعادة قاعدة البيانات والتحقق الفعلي من سلامتها بنجاح.", targetDbPath);
        }
        finally
        {
            try
            {
                SqliteConnection.ClearAllPools();
                if (File.Exists(tempVerifyFile)) File.Delete(tempVerifyFile);
            }
            catch { }
        }
    }

    public int PruneRollingBackups(string rootDirectory, string prefix = "auto_rolling_", int keepCount = 7)
    {
        try
        {
            var backupDir = Path.Combine(rootDirectory, "backups");
            if (!Directory.Exists(backupDir)) return 0;

            var matches = new DirectoryInfo(backupDir)
                .GetFiles($"{prefix}*.*")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();

            int deleted = 0;
            foreach (var extra in matches.Skip(Math.Max(1, keepCount)))
            {
                try
                {
                    extra.Delete();
                    deleted++;
                }
                catch { }
            }
            return deleted;
        }
        catch
        {
            return 0;
        }
    }

    public List<BackupFileInfo> GetBackups(string rootDirectory)
    {
        var list = new List<BackupFileInfo>();
        try
        {
            var backupDir = Path.Combine(rootDirectory, "backups");
            if (Directory.Exists(backupDir))
            {
                var files = new DirectoryInfo(backupDir).GetFiles("*.*")
                    .Where(f => f.Extension.Equals(".db", StringComparison.OrdinalIgnoreCase) ||
                                f.Extension.Equals(".agb", StringComparison.OrdinalIgnoreCase) ||
                                f.Extension.Equals(".agbp", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.CreationTime);

                foreach (var f in files)
                {
                    list.Add(new BackupFileInfo
                    {
                        FileName = f.Name,
                        FullPath = f.FullName,
                        CreatedAt = f.CreationTime,
                        SizeInBytes = f.Length,
                        IsEncrypted = f.Extension.Equals(".agb", StringComparison.OrdinalIgnoreCase) ||
                                      f.Extension.Equals(".agbp", StringComparison.OrdinalIgnoreCase),
                        IsPortable = f.Extension.Equals(".agbp", StringComparison.OrdinalIgnoreCase)
                    });
                }
            }
        }
        catch { }

        return list;
    }

    private sealed class EncryptedBackupEnvelope
    {
        public string Format { get; set; } = string.Empty;
        public DateTime CreatedAtUtc { get; set; }
        public string SealedPayload { get; set; } = string.Empty;
        public string HmacSignature { get; set; } = string.Empty;
    }

    private sealed class PortableBackupEnvelope
    {
        public string Format { get; set; } = string.Empty;
        public int Iterations { get; set; }
        public string SaltBase64 { get; set; } = string.Empty;
        public string NonceBase64 { get; set; } = string.Empty;
        public string TagBase64 { get; set; } = string.Empty;
        public string CipherBase64 { get; set; } = string.Empty;
        public DateTime CreatedAtUtc { get; set; }
    }
}
