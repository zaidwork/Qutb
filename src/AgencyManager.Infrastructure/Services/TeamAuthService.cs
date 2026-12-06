using System.Globalization;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using AgencyManager.Core.Interfaces;
using Microsoft.Data.Sqlite;

namespace AgencyManager.Infrastructure.Services;

public sealed record TeamAuthResult(bool Success, string Message, TeamMember? Member = null, bool IsLockedOut = false, int RemainingLockoutSeconds = 0);

public class TeamAuthService
{
    private const int LockoutThreshold = 5;
    private static readonly object AuthGate = new();

    private readonly ISecurityService _security;
    private readonly string? _sqliteDbPath;
    private readonly SecurityAuditService? _auditSvc;
    private readonly Func<DateTime> _utcNow;

    public TeamAuthService(
        ISecurityService security,
        SecurityStorageOptions? options = null,
        Func<DateTime>? utcNow = null,
        SecurityAuditService? auditSvc = null)
        : this(security, options?.SqliteDbPath, utcNow, auditSvc)
    {
    }

    public TeamAuthService(
        ISecurityService security,
        string? sqliteDbPath,
        Func<DateTime>? utcNow = null,
        SecurityAuditService? auditSvc = null)
    {
        _security = security ?? throw new ArgumentNullException(nameof(security));
        _sqliteDbPath = sqliteDbPath;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _auditSvc = auditSvc;
    }

    public PinOperationResult SetMemberAccessPin(Guid memberId, string newPin, RoleType callerRole)
    {
        if (callerRole != RoleType.Admin)
        {
            return new PinOperationResult(false, "عملية غير مصرح بها: تعيين رموز الفريق مقتصر على المدير العام فقط.");
        }

        var normalized = AdminPinService.NormalizeDigits(newPin);
        if (normalized.Length != 6 || AdminPinService.IsWeakDefaultPin(normalized))
        {
            return new PinOperationResult(false, "يجب اختيار رمز مخصص من 6 أرقام وعدم استخدام 123456 أو 000000.");
        }

        if (string.IsNullOrWhiteSpace(_sqliteDbPath) || !File.Exists(_sqliteDbPath))
        {
            return new PinOperationResult(false, "قاعدة بيانات الفريق غير متوفرة.");
        }

        var hash = _security.HashPassword(normalized);
        var connStr = new SqliteConnectionStringBuilder { DataSource = _sqliteDbPath }.ToString();
        using var conn = new SqliteConnection(connStr);
        conn.Open();
        EnsureColumnExists(conn);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE TeamMembers SET AccessPinHash = @Hash, FailedPinAttempts = 0, PinLockoutUntilUtc = NULL WHERE Id = @Id;";
        cmd.Parameters.AddWithValue("@Hash", hash);
        cmd.Parameters.AddWithValue("@Id", memberId.ToString());
        var rows = cmd.ExecuteNonQuery();

        if (rows == 0)
        {
            using var fallbackCmd = conn.CreateCommand();
            fallbackCmd.CommandText = "UPDATE TeamMembers SET AccessPinHash = @Hash, FailedPinAttempts = 0, PinLockoutUntilUtc = NULL WHERE UPPER(Id) = UPPER(@Id);";
            fallbackCmd.Parameters.AddWithValue("@Hash", hash);
            fallbackCmd.Parameters.AddWithValue("@Id", memberId.ToString("D"));
            rows = fallbackCmd.ExecuteNonQuery();
        }

        if (rows > 0)
        {
            _auditSvc?.LogEvent("TeamPinUpdated", "Admin", RoleType.Admin, $"MemberId={memberId}", "Info");
        }

        return rows > 0
            ? new PinOperationResult(true, "تم حفظ رمز الدخول الخاص بعضو الفريق بتجزئة PBKDF2 بنجاح.")
            : new PinOperationResult(false, "لم يتم العثور على عضو الفريق.");
    }

    /// <summary>
    /// تهيئة رمز PIN سريع محلي لعضو فريق موثّق سحابياً على جهازه الشخصي (لا يُسمح به نهائياً لحسابات Admin).
    /// </summary>
    public PinOperationResult EnrollSelfWorkstationPin(Guid verifiedTeamMemberId, string newPin)
    {
        var normalized = AdminPinService.NormalizeDigits(newPin);
        if (normalized.Length != 6 || AdminPinService.IsWeakDefaultPin(normalized))
        {
            return new PinOperationResult(false, "يجب اختيار رمز شخصي من 6 أرقام وعدم استخدام 123456 أو 000000.");
        }

        if (string.IsNullOrWhiteSpace(_sqliteDbPath) || !File.Exists(_sqliteDbPath))
        {
            return new PinOperationResult(false, "قاعدة البيانات المحلية غير متوفرة.");
        }

        var hash = _security.HashPassword(normalized);
        var connStr = new SqliteConnectionStringBuilder { DataSource = _sqliteDbPath }.ToString();
        using var conn = new SqliteConnection(connStr);
        conn.Open();
        EnsureColumnExists(conn);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE TeamMembers
            SET AccessPinHash = @Hash, FailedPinAttempts = 0, PinLockoutUntilUtc = NULL
            WHERE UPPER(Id) = UPPER(@Id) AND Role <> @AdminRole AND LOWER(Username) <> 'admin';";
        cmd.Parameters.AddWithValue("@Hash", hash);
        cmd.Parameters.AddWithValue("@Id", verifiedTeamMemberId.ToString("D"));
        cmd.Parameters.AddWithValue("@AdminRole", (int)RoleType.Admin);
        var rows = cmd.ExecuteNonQuery();

        if (rows > 0)
        {
            _auditSvc?.LogEvent("TeamWorkstationPinEnrolled", "TeamMember", RoleType.Developer, $"MemberId={verifiedTeamMemberId}", "Info");
        }

        return rows > 0
            ? new PinOperationResult(true, "تم تعيين رمز الدخول السريع لحسابك على هذا الجهاز بنجاح.")
            : new PinOperationResult(false, "تعذر ربط الرمز السريع بحساب عضو الفريق.");
    }

    public TeamAuthResult AuthenticateMember(Guid memberId, string enteredCredential)
    {
        if (string.IsNullOrWhiteSpace(_sqliteDbPath) || !File.Exists(_sqliteDbPath))
        {
            return new TeamAuthResult(false, "قاعدة البيانات غير متاحة.");
        }

        lock (AuthGate)
        {
            var now = _utcNow();
            TeamMember? member = null;
            int failedAttempts = 0;
            DateTime? lockedUntilUtc = null;

            var authConnStr = new SqliteConnectionStringBuilder { DataSource = _sqliteDbPath }.ToString();
            using var conn = new SqliteConnection(authConnStr);
            conn.Open();
            EnsureColumnExists(conn);
            AgencyDynamicExtensionService.EnsureDynamicSchema(conn);

            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    SELECT Id, FullName, Username, PasswordHash, AccessPinHash, Role, Phone, Email,
                           MonthlyRateOrSalary, IsActive, CustomRoleKey, CustomRoleTitle,
                           FailedPinAttempts, PinLockoutUntilUtc
                    FROM TeamMembers
                    WHERE UPPER(Id) = UPPER(@Id)
                    LIMIT 1;";
                cmd.Parameters.AddWithValue("@Id", memberId.ToString("D"));

                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    member = new TeamMember
                    {
                        Id = Guid.Parse(reader.GetString(0)),
                        FullName = reader.GetString(1),
                        Username = reader.GetString(2),
                        PasswordHash = reader.GetString(3),
                        AccessPinHash = reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                        Role = (RoleType)reader.GetInt32(5),
                        Phone = reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                        Email = reader.IsDBNull(7) ? string.Empty : reader.GetString(7),
                        MonthlyRateOrSalary = reader.GetDecimal(8),
                        IsActive = reader.GetInt32(9) == 1,
                        CustomRoleKey = reader.IsDBNull(10) ? string.Empty : reader.GetString(10),
                        CustomRoleTitle = reader.IsDBNull(11) ? string.Empty : reader.GetString(11)
                    };
                    failedAttempts = reader.IsDBNull(12) ? 0 : reader.GetInt32(12);
                    if (!reader.IsDBNull(13) &&
                        DateTime.TryParse(reader.GetString(13), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedUntil))
                    {
                        lockedUntilUtc = parsedUntil.ToUniversalTime();
                    }
                }
            }

            if (member == null || !member.IsActive)
            {
                return new TeamAuthResult(false, "هذا الحساب غير مفعّل أو غير موجود.");
            }

            if (string.Equals(member.Username, "admin", StringComparison.OrdinalIgnoreCase))
            {
                return new TeamAuthResult(false, "حساب المدير الرئيسي يدخل عبر رمز القفل الرئيسي فقط.");
            }

            if (lockedUntilUtc.HasValue && lockedUntilUtc.Value > now)
            {
                var secs = (int)Math.Ceiling((lockedUntilUtc.Value - now).TotalSeconds);
                _auditSvc?.LogEvent("TeamPinLockedAttempt", member.FullName, member.Role, $"Remaining={secs}s", "Warning");
                return new TeamAuthResult(false, $"تم تقييد الدخول مؤقتاً. انتظر {secs} ثانية.", null, true, secs);
            }

            if (string.IsNullOrWhiteSpace(member.AccessPinHash))
            {
                return new TeamAuthResult(false, "لم يقم المدير بتعيين رمز PIN مخصص لهذا الحساب بعد.");
            }

            var normalizedPin = AdminPinService.NormalizeDigits(enteredCredential);
            bool validPin = normalizedPin.Length == 6 && _security.VerifyPassword(normalizedPin, member.AccessPinHash);

            if (validPin)
            {
                UpdateLockoutState(conn, tx, member.Id, 0, null);
                tx.Commit();
                _auditSvc?.LogEvent("TeamPinLoginSuccess", member.FullName, member.Role, "Authenticated via PIN", "Info");
                return new TeamAuthResult(true, $"مرحباً {member.FullName}، تم تسجيل الدخول بصلاحية {member.DisplayRoleTitle}.", member);
            }

            int nextFails = failedAttempts + 1;
            int lockoutSeconds = 0;
            if (nextFails >= LockoutThreshold)
            {
                var extraWaves = nextFails - LockoutThreshold;
                lockoutSeconds = extraWaves switch
                {
                    0 => 30,
                    1 => 60,
                    2 => 180,
                    3 => 600,
                    _ => 1800
                };
            }
            DateTime? lockUntil = lockoutSeconds > 0 ? now.AddSeconds(lockoutSeconds) : null;
            UpdateLockoutState(conn, tx, member.Id, nextFails, lockUntil);
            tx.Commit();

            var severity = member.Role == RoleType.Admin ? "Critical" : "Warning";
            _auditSvc?.LogEvent("TeamPinLoginFailed", member.FullName, member.Role, $"Attempts={nextFails}, LockoutSec={lockoutSeconds}", severity);

            if (lockUntil.HasValue)
            {
                return new TeamAuthResult(false, $"تم تقييد محاولات الحساب مؤقتاً لمدة {lockoutSeconds} ثانية.", null, true, lockoutSeconds);
            }

            return new TeamAuthResult(false, $"الرمز السري غير صحيح. المحاولات المتبقية: {LockoutThreshold - nextFails}.");
        }
    }

    private static void UpdateLockoutState(SqliteConnection conn, SqliteTransaction tx, Guid memberId, int fails, DateTime? untilUtc)
    {
        using var upd = conn.CreateCommand();
        upd.Transaction = tx;
        upd.CommandText = @"
            UPDATE TeamMembers
            SET FailedPinAttempts = @Fails, PinLockoutUntilUtc = @Until
            WHERE UPPER(Id) = UPPER(@Id);";
        upd.Parameters.AddWithValue("@Fails", fails);
        upd.Parameters.AddWithValue("@Until", untilUtc.HasValue ? untilUtc.Value.ToString("O") : DBNull.Value);
        upd.Parameters.AddWithValue("@Id", memberId.ToString("D"));
        upd.ExecuteNonQuery();
    }

    public static void EnsureColumnExists(SqliteConnection conn)
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA table_info(TeamMembers);";
            using var reader = pragma.ExecuteReader();
            while (reader.Read())
            {
                cols.Add(reader.GetString(1));
            }
        }

        if (!cols.Contains("AccessPinHash"))
        {
            using var alter = conn.CreateCommand();
            alter.CommandText = "ALTER TABLE TeamMembers ADD COLUMN AccessPinHash TEXT NOT NULL DEFAULT '';";
            alter.ExecuteNonQuery();
        }
        if (!cols.Contains("FailedPinAttempts"))
        {
            using var alter = conn.CreateCommand();
            alter.CommandText = "ALTER TABLE TeamMembers ADD COLUMN FailedPinAttempts INTEGER NOT NULL DEFAULT 0;";
            alter.ExecuteNonQuery();
        }
        if (!cols.Contains("PinLockoutUntilUtc"))
        {
            using var alter = conn.CreateCommand();
            alter.CommandText = "ALTER TABLE TeamMembers ADD COLUMN PinLockoutUntilUtc TEXT NULL;";
            alter.ExecuteNonQuery();
        }
    }
}
