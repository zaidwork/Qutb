using System.Collections.Concurrent;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using AgencyManager.Core.Interfaces;
using Microsoft.Data.Sqlite;

namespace AgencyManager.Infrastructure.Services;

public sealed record TeamAuthResult(bool Success, string Message, TeamMember? Member = null, bool IsLockedOut = false, int RemainingLockoutSeconds = 0);

public class TeamAuthService
{
    private const int LockoutThreshold = 5;
    private static readonly ConcurrentDictionary<Guid, (int Fails, DateTime? UntilUtc)> MemberAttempts = new();

    private readonly ISecurityService _security;
    private readonly string? _sqliteDbPath;
    private readonly Func<DateTime> _utcNow;

    public TeamAuthService(
        ISecurityService security,
        SecurityStorageOptions? options = null,
        Func<DateTime>? utcNow = null)
        : this(security, options?.SqliteDbPath, utcNow)
    {
    }

    public TeamAuthService(
        ISecurityService security,
        string? sqliteDbPath,
        Func<DateTime>? utcNow = null)
    {
        _security = security ?? throw new ArgumentNullException(nameof(security));
        _sqliteDbPath = sqliteDbPath;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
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
        cmd.CommandText = "UPDATE TeamMembers SET AccessPinHash = @Hash WHERE Id = @Id;";
        cmd.Parameters.AddWithValue("@Hash", hash);
        cmd.Parameters.AddWithValue("@Id", memberId.ToString());
        var rows = cmd.ExecuteNonQuery();

        if (rows == 0)
        {
            // دعم صيغ UUID المنسّقة بحروف كبيرة/صغيرة في SQLite EF Core
            using var fallbackCmd = conn.CreateCommand();
            fallbackCmd.CommandText = "UPDATE TeamMembers SET AccessPinHash = @Hash WHERE UPPER(Id) = UPPER(@Id);";
            fallbackCmd.Parameters.AddWithValue("@Hash", hash);
            fallbackCmd.Parameters.AddWithValue("@Id", memberId.ToString("D"));
            rows = fallbackCmd.ExecuteNonQuery();
        }

        return rows > 0
            ? new PinOperationResult(true, "تم حفظ رمز الدخول الخاص بعضو الفريق بتجزئة PBKDF2 بنجاح.")
            : new PinOperationResult(false, "لم يتم العثور على عضو الفريق.");
    }

    public TeamAuthResult AuthenticateMember(Guid memberId, string enteredCredential)
    {
        if (string.IsNullOrWhiteSpace(_sqliteDbPath) || !File.Exists(_sqliteDbPath))
        {
            return new TeamAuthResult(false, "قاعدة البيانات غير متاحة.");
        }

        var now = _utcNow();
        if (MemberAttempts.TryGetValue(memberId, out var state) && state.UntilUtc is DateTime until && until > now)
        {
            var secs = (int)Math.Ceiling((until - now).TotalSeconds);
            return new TeamAuthResult(false, $"تم تقييد الدخول مؤقتاً. انتظر {secs} ثانية.", null, true, secs);
        }

        TeamMember? member = null;
        var authConnStr = new SqliteConnectionStringBuilder { DataSource = _sqliteDbPath }.ToString();
        using (var conn = new SqliteConnection(authConnStr))
        {
            conn.Open();
            EnsureColumnExists(conn);
            AgencyDynamicExtensionService.EnsureDynamicSchema(conn);

            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT Id, FullName, Username, PasswordHash, AccessPinHash, Role, Phone, Email, MonthlyRateOrSalary, IsActive, CustomRoleKey, CustomRoleTitle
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

        if (string.IsNullOrWhiteSpace(member.AccessPinHash))
        {
            return new TeamAuthResult(false, "لم يقم المدير بتعيين رمز PIN مخصص لهذا الحساب بعد.");
        }

        var normalizedPin = AdminPinService.NormalizeDigits(enteredCredential);
        bool validPin = normalizedPin.Length == 6 && _security.VerifyPassword(normalizedPin, member.AccessPinHash);

        if (validPin)
        {
            MemberAttempts.TryRemove(memberId, out _);
            return new TeamAuthResult(true, $"مرحباً {member.FullName}، تم تسجيل الدخول بصلاحية {member.DisplayRoleTitle}.", member);
        }

        int nextFails = (MemberAttempts.TryGetValue(memberId, out var prev) ? prev.Fails : 0) + 1;
        int lockoutSeconds = 0;
        if (nextFails >= LockoutThreshold)
        {
            var extraWaves = nextFails - LockoutThreshold;
            lockoutSeconds = extraWaves switch
            {
                0 => 30,
                1 => 60,
                2 => 120,
                3 => 300,
                _ => 600
            };
        }
        DateTime? lockUntil = lockoutSeconds > 0 ? now.AddSeconds(lockoutSeconds) : null;
        MemberAttempts[memberId] = (nextFails, lockUntil);

        if (lockUntil.HasValue)
        {
            return new TeamAuthResult(false, $"تم تقييد محاولات الحساب مؤقتاً لمدة {lockoutSeconds} ثانية.", null, true, lockoutSeconds);
        }

        return new TeamAuthResult(false, $"الرمز السري غير صحيح. المحاولات المتبقية: {LockoutThreshold - nextFails}.");
    }

    public static void EnsureColumnExists(SqliteConnection conn)
    {
        bool hasColumn = false;
        using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA table_info(TeamMembers);";
            using var reader = pragma.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), "AccessPinHash", StringComparison.OrdinalIgnoreCase))
                {
                    hasColumn = true;
                    break;
                }
            }
        }

        if (!hasColumn)
        {
            using var alter = conn.CreateCommand();
            alter.CommandText = "ALTER TABLE TeamMembers ADD COLUMN AccessPinHash TEXT NOT NULL DEFAULT '';";
            alter.ExecuteNonQuery();
        }
    }
}
