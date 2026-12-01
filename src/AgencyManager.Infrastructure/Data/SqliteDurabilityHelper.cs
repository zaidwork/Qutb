using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace AgencyManager.Infrastructure.Data;

/// <summary>
/// ضبط إعدادات الصمود القصوى لـ SQLite ضد انقطاع الكهرباء وتداخل الكتابة (WAL + FULL Sync + BusyTimeout + Integrity Check).
/// </summary>
public static class SqliteDurabilityHelper
{
    public static string BuildConnectionString(string dbPath, bool readOnly = false, bool pooling = true)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Pooling = pooling
        };
        if (readOnly)
        {
            builder.Mode = SqliteOpenMode.ReadOnly;
        }
        return builder.ToString();
    }

    public static void ConfigureConnection(SqliteConnection conn, bool enableWal = true)
    {
        ArgumentNullException.ThrowIfNull(conn);
        if (conn.State != System.Data.ConnectionState.Open) conn.Open();

        using var cmd = conn.CreateCommand();
        cmd.CommandText = enableWal
            ? "PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL; PRAGMA busy_timeout = 5000; PRAGMA foreign_keys = ON; PRAGMA temp_store = MEMORY;"
            : "PRAGMA synchronous = FULL; PRAGMA busy_timeout = 5000; PRAGMA foreign_keys = ON; PRAGMA temp_store = MEMORY;";
        cmd.ExecuteNonQuery();
    }

    public static void ConfigureDbCommand(DbConnection connection)
    {
        if (connection is SqliteConnection sqliteConn)
        {
            ConfigureConnection(sqliteConn, enableWal: false);
            return;
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA synchronous = FULL; PRAGMA busy_timeout = 5000; PRAGMA foreign_keys = ON; PRAGMA temp_store = MEMORY;";
        cmd.ExecuteNonQuery();
    }

    public static bool RunQuickIntegrityCheck(string dbPath, out string detail)
    {
        detail = string.Empty;
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
        {
            detail = "ملف قاعدة البيانات غير موجود.";
            return false;
        }

        try
        {
            var header = new byte[16];
            using (var fs = new FileStream(dbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (fs.Read(header, 0, 16) < 16 ||
                    System.Text.Encoding.ASCII.GetString(header, 0, 15) != "SQLite format 3")
                {
                    detail = "ترويسة SQLite تالفة.";
                    return false;
                }
            }

            using var conn = new SqliteConnection(BuildConnectionString(dbPath, readOnly: true, pooling: false));
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA quick_check(10);";
            var result = cmd.ExecuteScalar()?.ToString()?.Trim();
            detail = result ?? "unknown";
            return string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            detail = ex.Message;
            return false;
        }
    }

    public static void CheckpointWal(string? dbPath, bool truncate = true)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath)) return;
        try
        {
            using var conn = new SqliteConnection(BuildConnectionString(dbPath, pooling: false));
            conn.Open();
            ConfigureConnection(conn, enableWal: false);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = truncate ? "PRAGMA wal_checkpoint(TRUNCATE);" : "PRAGMA wal_checkpoint(PASSIVE);";
            cmd.ExecuteNonQuery();
        }
        catch { }
    }

    public static void RemoveSidecarFiles(string dbPath)
    {
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
        {
            var sidecar = dbPath + suffix;
            try
            {
                if (File.Exists(sidecar)) File.Delete(sidecar);
            }
            catch { }
        }
    }

    public static bool TryAutoRecoverCorruptDatabase(string dbPath, string backupDirectory, out string message)
    {
        message = string.Empty;
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath)) return false;
        if (RunQuickIntegrityCheck(dbPath, out _)) return false;

        SqliteConnection.ClearAllPools();
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var quarantine = $"{dbPath}.corrupt_{stamp}";
        try
        {
            File.Move(dbPath, quarantine, overwrite: true);
            RemoveSidecarFiles(dbPath);
        }
        catch (Exception ex)
        {
            message = $"تعذر عزل قاعدة البيانات التالفة: {ex.Message}";
            return false;
        }

        if (!Directory.Exists(backupDirectory))
        {
            message = "تم عزل الملف التالف وتهيئة قاعدة جديدة لعدم توفر نسخ احتياطية سابقة.";
            return false;
        }

        var candidates = new DirectoryInfo(backupDirectory)
            .GetFiles("*.db")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ToList();

        foreach (var candidate in candidates)
        {
            if (RunQuickIntegrityCheck(candidate.FullName, out _))
            {
                var tmpRestore = $"{dbPath}.{Guid.NewGuid():N}.recover.tmp";
                try
                {
                    File.Copy(candidate.FullName, tmpRestore, overwrite: true);
                    if (RunQuickIntegrityCheck(tmpRestore, out _))
                    {
                        File.Move(tmpRestore, dbPath, overwrite: true);
                        message = $"تم كشف تلف مفاجئ واستعادة قاعدة البيانات ذاتياً من النسخة السليمة {candidate.Name}.";
                        return true;
                    }
                }
                catch { }
                finally
                {
                    try { if (File.Exists(tmpRestore)) File.Delete(tmpRestore); } catch { }
                }
            }
        }

        message = "تعذر العثور على نسخة احتياطية سليمة؛ تم حفظ الملف التالف للمراجعة وتهيئة قاعدة نظيفة.";
        return false;
    }

    public sealed class DurabilityConnectionInterceptor : DbConnectionInterceptor
    {
        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
        {
            ConfigureDbCommand(connection);
            base.ConnectionOpened(connection, eventData);
        }

        public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            ConfigureDbCommand(connection);
            return base.ConnectionOpenedAsync(connection, eventData, cancellationToken);
        }
    }
}
