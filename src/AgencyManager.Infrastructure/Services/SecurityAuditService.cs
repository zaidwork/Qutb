using System.Globalization;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using Microsoft.Data.Sqlite;

namespace AgencyManager.Infrastructure.Services;

public class SecurityAuditService
{
    private readonly string? _sqliteDbPath;
    private readonly object _sync = new();

    public SecurityAuditService(SecurityStorageOptions? options = null)
        : this(options?.SqliteDbPath)
    {
    }

    public SecurityAuditService(string? sqliteDbPath)
    {
        _sqliteDbPath = sqliteDbPath;
    }

    public void LogEvent(
        string eventType,
        string actorName,
        RoleType? actorRole,
        string details,
        string severity = "Info")
    {
        if (string.IsNullOrWhiteSpace(_sqliteDbPath)) return;

        try
        {
            lock (_sync)
            {
                var dir = Path.GetDirectoryName(_sqliteDbPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                using var conn = new SqliteConnection(AgencyManager.Infrastructure.Data.SqliteDurabilityHelper.BuildConnectionString(_sqliteDbPath));
                conn.Open();
                EnsureTable(conn);

                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    INSERT INTO SecurityAuditLogs
                        (Id, TimestampUtc, EventType, ActorName, ActorRole, Details, Severity)
                    VALUES
                        (@Id, @TimestampUtc, @EventType, @ActorName, @ActorRole, @Details, @Severity);";
                cmd.Parameters.AddWithValue("@Id", Guid.NewGuid().ToString("D"));
                cmd.Parameters.AddWithValue("@TimestampUtc", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("@EventType", eventType ?? "SecurityEvent");
                cmd.Parameters.AddWithValue("@ActorName", string.IsNullOrWhiteSpace(actorName) ? "النظام" : actorName.Trim());
                cmd.Parameters.AddWithValue("@ActorRole", actorRole.HasValue ? (int)actorRole.Value : DBNull.Value);
                cmd.Parameters.AddWithValue("@Details", details ?? string.Empty);
                cmd.Parameters.AddWithValue("@Severity", string.IsNullOrWhiteSpace(severity) ? "Info" : severity);
                cmd.ExecuteNonQuery();
            }
        }
        catch
        {
            // عدم تعطيل مسار النظام في حال تعذر كتابة السجل الفرعي
        }
    }

    public List<SecurityAuditLog> GetRecentLogs(int limit = 50)
    {
        var result = new List<SecurityAuditLog>();
        if (string.IsNullOrWhiteSpace(_sqliteDbPath) || !File.Exists(_sqliteDbPath))
        {
            return result;
        }

        try
        {
            lock (_sync)
            {
                using var conn = new SqliteConnection(AgencyManager.Infrastructure.Data.SqliteDurabilityHelper.BuildConnectionString(_sqliteDbPath));
                conn.Open();

                using (var checkCmd = conn.CreateCommand())
                {
                    checkCmd.CommandText = "SELECT COUNT(1) FROM sqlite_master WHERE type = 'table' AND name = 'SecurityAuditLogs';";
                    if (Convert.ToInt32(checkCmd.ExecuteScalar()) == 0)
                    {
                        return result;
                    }
                }

                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT Id, TimestampUtc, EventType, ActorName, ActorRole, Details, Severity
                    FROM SecurityAuditLogs
                    ORDER BY TimestampUtc DESC, rowid DESC
                    LIMIT @Limit;";
                cmd.Parameters.AddWithValue("@Limit", Math.Clamp(limit, 1, 500));

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var role = reader.IsDBNull(4) ? (RoleType?)null : (RoleType)reader.GetInt32(4);
                    result.Add(new SecurityAuditLog
                    {
                        Id = Guid.Parse(reader.GetString(0)),
                        TimestampUtc = DateTime.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                        EventType = reader.GetString(2),
                        ActorName = reader.GetString(3),
                        ActorRole = role,
                        Details = reader.GetString(5),
                        Severity = reader.GetString(6)
                    });
                }
            }
        }
        catch
        {
            // fallback empty
        }

        return result;
    }

    public static void EnsureTable(SqliteConnection conn)
    {
        using var ddl = conn.CreateCommand();
        ddl.CommandText = @"
            CREATE TABLE IF NOT EXISTS SecurityAuditLogs (
                Id TEXT NOT NULL PRIMARY KEY,
                TimestampUtc TEXT NOT NULL,
                EventType TEXT NOT NULL,
                ActorName TEXT NOT NULL,
                ActorRole INTEGER NULL,
                Details TEXT NOT NULL,
                Severity TEXT NOT NULL
            );";
        ddl.ExecuteNonQuery();
    }
}
