using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgencyManager.Core.Enums;
using AgencyManager.Core.Interfaces;
using Microsoft.Data.Sqlite;

namespace AgencyManager.Infrastructure.Services;

public sealed class SecurityStorageOptions
{
    public string PrimaryDirectory { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AgencyManager");

    public string ShadowDirectory { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AgencyManager");

    public string? SqliteDbPath { get; init; }
    public string KeyFileName { get; init; } = "master_security.key";
    public string ShadowFileName { get; init; } = ".agency_shield.dat";
    public string EnrolledMarkerFileName { get; init; } = "pin_enrolled.seal";
    public string ShadowEnrolledMarkerFileName { get; init; } = ".pin_enrolled_shadow.seal";
}

public sealed record PinAuthResult(
    bool Success,
    string Message,
    bool IsLockedOut = false,
    int RemainingLockoutSeconds = 0,
    int RemainingAttemptsBeforeLockout = 5,
    bool IsTamperedLocked = false);

public sealed record InitialSetupResult(
    bool Success,
    string Message,
    string? RecoveryKey = null);

public sealed record PinOperationResult(
    bool Success,
    string Message,
    string? NewRecoveryKey = null,
    bool IsLockedOut = false,
    int RemainingLockoutSeconds = 0);

/// <summary>
/// خدمة إدارة رمز القفل والمصادقة الإدارية (Hardened Triple-Store Architecture):
/// - لا توجد كلمات مرور افتراضية ثابتة بعد الإعداد الأولي (Fail-Closed).
/// - التخزين متزامن عبر 3 مخازن مستقلة (ملف أساسي + ملف ظلي محمي + جدول SQLite SecurityStates)
///   مختومة بتشفير AES-GCM وتوقيع HMAC-SHA256 مشتق من مفتاح Windows DPAPI.
/// - حذف master_security.key لا يعيد الرمز إلى 123456 ولا يتلف القفل بل يرمّم نفسه تلقائياً.
/// - حماية من التخمين الآلي عبر عداد محاولات مستمر وقفل مؤقت تصاعدي (Exponential Backoff).
/// - حالة القفل IsLocked معزولة لكل مثيل/جلسة مستخدم.
/// </summary>
public class AdminPinService
{
    private const int LockoutThreshold = 5;
    private const string RecordPurposeSeal = "AgencyManager.PinStore.RecordSeal.v2";
    private const string RecordPurposeHmac = "AgencyManager.PinStore.HmacIntegrity.v2";
    private const string EnrolledPurposeHmac = "AgencyManager.EnrollmentMarker.v2";

    private static readonly string[] BlockedWeakPins =
    [
        "123456",
        "654321",
        "000000",
        "111111",
        "222222",
        "333333",
        "444444",
        "555555",
        "666666",
        "777777",
        "888888",
        "999999",
        "012345",
        "543210"
    ];

    private static readonly char[] RecoveryAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789".ToCharArray();
    private static readonly ConcurrentDictionary<string, object> StoreLocks = new(StringComparer.OrdinalIgnoreCase);

    private readonly ISecurityService _security;
    private readonly SecurityStorageOptions _options;
    private readonly SecurityAuditService? _audit;
    private readonly Func<DateTime> _utcNow;
    private readonly object _storeSync;

    private PinRecordPayload? _cachedRecord;

    public bool IsLocked { get; private set; } = true;
    public bool NeedsInitialSetup { get; private set; }
    public bool IsTamperedLocked { get; private set; }
    public bool TamperHealNotice { get; private set; }
    public int FailedAttempts { get; private set; }
    public long CurrentRevision { get; private set; }
    public int IntegrityStoreCount { get; private set; }

    public bool IsLockedOut => RemainingLockoutSeconds > 0;

    public int RemainingLockoutSeconds
    {
        get
        {
            lock (_storeSync)
            {
                if (_cachedRecord?.LockoutUntilUtc is DateTime until)
                {
                    var remaining = (until - _utcNow()).TotalSeconds;
                    if (remaining > 0)
                    {
                        return (int)Math.Ceiling(remaining);
                    }
                }
                return 0;
            }
        }
    }

    public int RemainingAttemptsBeforeLockout
    {
        get
        {
            lock (_storeSync)
            {
                return Math.Max(0, LockoutThreshold - FailedAttempts);
            }
        }
    }

    public event Action? OnLockStateChanged;

    public AdminPinService(
        ISecurityService security,
        SecurityStorageOptions? options = null,
        Func<DateTime>? utcNow = null,
        SecurityAuditService? audit = null)
    {
        _security = security ?? throw new ArgumentNullException(nameof(security));
        _options = options ?? new SecurityStorageOptions();
        _audit = audit ?? (!string.IsNullOrWhiteSpace(_options.SqliteDbPath) ? new SecurityAuditService(_options.SqliteDbPath) : null);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);

        var dbNorm = string.IsNullOrWhiteSpace(_options.SqliteDbPath) ? "" : Path.GetFullPath(_options.SqliteDbPath);
        var lockKey = $"{Path.GetFullPath(_options.PrimaryDirectory)}|{Path.GetFullPath(_options.ShadowDirectory)}|{dbNorm}";
        _storeSync = StoreLocks.GetOrAdd(lockKey, _ => new object());

        RefreshStateFromStores();
    }

    public static string NormalizeDigits(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var chars = input.Select(c =>
            c >= '٠' && c <= '٩' ? (char)('0' + (c - '٠')) :
            c >= '۰' && c <= '۹' ? (char)('0' + (c - '۰')) : c
        ).Where(char.IsDigit).ToArray();
        return new string(chars);
    }

    public static bool IsWeakDefaultPin(string? pin)
    {
        var normalized = NormalizeDigits(pin);
        return normalized.Length != 6 || BlockedWeakPins.Contains(normalized, StringComparer.Ordinal);
    }

    public InitialSetupResult CompleteInitialSetup(string newPin)
    {
        var normalized = NormalizeDigits(newPin);
        if (normalized.Length != 6)
        {
            return new InitialSetupResult(false, "يجب أن يتكون الرمز السري من 6 أرقام بالضبط.");
        }

        if (BlockedWeakPins.Contains(normalized, StringComparer.Ordinal))
        {
            return new InitialSetupResult(false, "لا يُسمح باستخدام الرموز الافتراضية الضعيفة مثل 123456 أو 000000.");
        }

        lock (_storeSync)
        {
            RefreshStateLocked();

            if (!NeedsInitialSetup || IsTamperedLocked)
            {
                return new InitialSetupResult(false, "النظام مهيأ مسبقاً؛ لا يمكن إعادة تهيئته عبر الإعداد الأولي.");
            }

            var recoveryKey = GenerateRecoveryKey();
            var normalizedRecovery = NormalizeRecoveryKey(recoveryKey);
            var now = _utcNow();

            var record = new PinRecordPayload
            {
                Version = 2,
                Revision = 1,
                PinHash = _security.HashPassword(normalized),
                RecoveryKeyHash = _security.HashPassword(normalizedRecovery),
                FailedAttempts = 0,
                LockoutUntilUtc = null,
                UpdatedAtUtc = now
            };

            PersistRecordToAllStoresLocked(record);
            WriteEnrollmentMarkersLocked(now);

            _cachedRecord = record;
            NeedsInitialSetup = false;
            IsTamperedLocked = false;
            TamperHealNotice = false;
            FailedAttempts = 0;
            CurrentRevision = record.Revision;
            IntegrityStoreCount = ExpectedStoreCount;
            _audit?.LogEvent("SecurityEnrolled", "المدير العام", Core.Enums.RoleType.Admin, "تفعيل الحماية المشددة وتوليد مفتاح الطوارئ", "Info");

            return new InitialSetupResult(
                true,
                "تم تفعيل الحماية المشددة وحفظ الرمز السري في المخازن الثلاثة المشفرة بنجاح.",
                recoveryKey);
        }
    }

    public PinAuthResult VerifyAndUnlock(string enteredPin)
    {
        var normalized = NormalizeDigits(enteredPin);
        PinAuthResult result;
        var shouldRaiseUnlockEvent = false;

        lock (_storeSync)
        {
            RefreshStateLocked();

            if (IsTamperedLocked)
            {
                return new PinAuthResult(
                    false,
                    "تم رصد تلف أو عبث شامل بملفات الأمان. تم إقفال الدخول لحماية البيانات (Fail-Closed).",
                    IsTamperedLocked: true);
            }

            if (NeedsInitialSetup || _cachedRecord == null)
            {
                return new PinAuthResult(false, "يرجى إتمام الإعداد الأولي وتعيين رمز سري مخصص أولاً.");
            }

            var lockSeconds = GetRemainingSecondsLocked(_cachedRecord);
            if (lockSeconds > 0)
            {
                return new PinAuthResult(
                    false,
                    $"تم تقييد المحاولات مؤقتاً لحماية النظام. يرجى الانتظار {lockSeconds} ثانية.",
                    IsLockedOut: true,
                    RemainingLockoutSeconds: lockSeconds,
                    RemainingAttemptsBeforeLockout: 0);
            }

            if (normalized.Length == 6 && _security.VerifyPassword(normalized, _cachedRecord.PinHash))
            {
                if (_cachedRecord.FailedAttempts > 0 || _cachedRecord.LockoutUntilUtc != null)
                {
                    var resetRecord = _cachedRecord with
                    {
                        Revision = _cachedRecord.Revision + 1,
                        FailedAttempts = 0,
                        LockoutUntilUtc = null,
                        UpdatedAtUtc = _utcNow()
                    };
                    PersistRecordToAllStoresLocked(resetRecord);
                    _cachedRecord = resetRecord;
                    FailedAttempts = 0;
                    CurrentRevision = resetRecord.Revision;
                }

                IsLocked = false;
                shouldRaiseUnlockEvent = true;
                _audit?.LogEvent("AdminPinUnlock", "المدير العام", Core.Enums.RoleType.Admin, "تم فتح المنظومة برمز الأمان المشدد", "Info");
                result = new PinAuthResult(true, "تم التحقق وفتح المنظومة بنجاح.");
            }
            else
            {
                // فشل التحقق -> تسجيل المحاولة وتطبيق التقييد التصاعدي المستمر
                var updated = RecordFailedAttemptLocked(_cachedRecord);
                var newLockSecs = GetRemainingSecondsLocked(updated);
                if (newLockSecs > 0)
                {
                    _audit?.LogEvent("LockoutTriggered", "المدير العام", Core.Enums.RoleType.Admin, $"تم قفل الدخول مؤقتاً لمدة {newLockSecs} ثانية بعد تجاوز المحاولات", "Critical");
                    result = new PinAuthResult(
                        false,
                        $"تم تجاوز الحد المسموح للمحاولات الخاطئة. تم قفل التحقق لمدة {newLockSecs} ثانية.",
                        IsLockedOut: true,
                        RemainingLockoutSeconds: newLockSecs,
                        RemainingAttemptsBeforeLockout: 0);
                }
                else
                {
                    var left = Math.Max(0, LockoutThreshold - updated.FailedAttempts);
                    _audit?.LogEvent("LoginFailed", "المدير العام", Core.Enums.RoleType.Admin, $"محاولة PIN خاطئة (المتبقي {left})", "Warning");
                    result = new PinAuthResult(
                        false,
                        $"الرمز السري غير صحيح. المحاولات المتبقية قبل التقييد: {left}.",
                        IsLockedOut: false,
                        RemainingLockoutSeconds: 0,
                        RemainingAttemptsBeforeLockout: left);
                }
            }
        }

        if (shouldRaiseUnlockEvent)
        {
            OnLockStateChanged?.Invoke();
        }
        return result;
    }

    public PinOperationResult ChangePin(string oldPin, string newPin)
    {
        var normalizedOld = NormalizeDigits(oldPin);
        var normalizedNew = NormalizeDigits(newPin);

        if (normalizedNew.Length != 6)
        {
            return new PinOperationResult(false, "الرمز السري الجديد يجب أن يتكون من 6 أرقام فقط.");
        }

        if (BlockedWeakPins.Contains(normalizedNew, StringComparer.Ordinal))
        {
            return new PinOperationResult(false, "لا يُسمح باختيار رمز افتراضي ضعيف مثل 123456 أو 000000.");
        }

        lock (_storeSync)
        {
            RefreshStateLocked();

            if (IsTamperedLocked || NeedsInitialSetup || _cachedRecord == null)
            {
                return new PinOperationResult(false, "تعذر تحديث الرمز السري: حالة الأمان غير مهيأة أو مقفلة.");
            }

            var lockSeconds = GetRemainingSecondsLocked(_cachedRecord);
            if (lockSeconds > 0)
            {
                return new PinOperationResult(
                    false,
                    $"الحساب مقيد مؤقتاً بعد محاولات فاشلة. يرجى الانتظار {lockSeconds} ثانية.",
                    IsLockedOut: true,
                    RemainingLockoutSeconds: lockSeconds);
            }

            if (normalizedOld.Length != 6 || !_security.VerifyPassword(normalizedOld, _cachedRecord.PinHash))
            {
                var updatedFail = RecordFailedAttemptLocked(_cachedRecord);
                var secs = GetRemainingSecondsLocked(updatedFail);
                return new PinOperationResult(
                    false,
                    secs > 0
                        ? $"الرمز السري الحالي غير صحيح. تم التقييد المؤقت لمدة {secs} ثانية."
                        : "الرمز السري الحالي غير صحيح!",
                    IsLockedOut: secs > 0,
                    RemainingLockoutSeconds: secs);
            }

            var updatedRecord = _cachedRecord with
            {
                Revision = _cachedRecord.Revision + 1,
                PinHash = _security.HashPassword(normalizedNew),
                FailedAttempts = 0,
                LockoutUntilUtc = null,
                UpdatedAtUtc = _utcNow()
            };

            PersistRecordToAllStoresLocked(updatedRecord);
            _cachedRecord = updatedRecord;
            FailedAttempts = 0;
            CurrentRevision = updatedRecord.Revision;
            _audit?.LogEvent("PinChanged", "المدير العام", Core.Enums.RoleType.Admin, "تم تغيير الرمز السري المشدد", "Warning");

            return new PinOperationResult(true, "تم تحديث وحفظ الرمز السري الجديد وتأمينه في المخازن الثلاثة.");
        }
    }

    public PinOperationResult RegenerateRecoveryKey(string currentPin)
    {
        var normalizedPin = NormalizeDigits(currentPin);

        lock (_storeSync)
        {
            RefreshStateLocked();

            if (IsTamperedLocked || NeedsInitialSetup || _cachedRecord == null)
            {
                return new PinOperationResult(false, "تعذر توليد مفتاح الاسترداد في الوضع الحالي.");
            }

            var lockSeconds = GetRemainingSecondsLocked(_cachedRecord);
            if (lockSeconds > 0)
            {
                return new PinOperationResult(
                    false,
                    $"الحساب مقيد مؤقتاً. يرجى الانتظار {lockSeconds} ثانية.",
                    IsLockedOut: true,
                    RemainingLockoutSeconds: lockSeconds);
            }

            if (normalizedPin.Length != 6 || !_security.VerifyPassword(normalizedPin, _cachedRecord.PinHash))
            {
                var updatedFail = RecordFailedAttemptLocked(_cachedRecord);
                var secs = GetRemainingSecondsLocked(updatedFail);
                return new PinOperationResult(
                    false,
                    "الرمز السري الحالي غير صحيح لتأكيد توليد مفتاح استرداد جديد.",
                    IsLockedOut: secs > 0,
                    RemainingLockoutSeconds: secs);
            }

            var newRecoveryKey = GenerateRecoveryKey();
            var updatedRecord = _cachedRecord with
            {
                Revision = _cachedRecord.Revision + 1,
                RecoveryKeyHash = _security.HashPassword(NormalizeRecoveryKey(newRecoveryKey)),
                FailedAttempts = 0,
                LockoutUntilUtc = null,
                UpdatedAtUtc = _utcNow()
            };

            PersistRecordToAllStoresLocked(updatedRecord);
            _cachedRecord = updatedRecord;
            FailedAttempts = 0;
            CurrentRevision = updatedRecord.Revision;
            _audit?.LogEvent("RecoveryKeyRotated", "المدير العام", Core.Enums.RoleType.Admin, "تم تدوير مفتاح الطوارئ بناءً على طلب الإدارة", "Warning");

            return new PinOperationResult(
                true,
                "تم توليد مفتاح استرداد جديد وإبطال المفتاح السابق.",
                NewRecoveryKey: newRecoveryKey);
        }
    }

    public PinOperationResult ResetPinWithRecoveryKey(string recoveryKey, string newPin)
    {
        var normalizedRecovery = NormalizeRecoveryKey(recoveryKey);
        var normalizedPin = NormalizeDigits(newPin);

        if (normalizedPin.Length != 6)
        {
            return new PinOperationResult(false, "الرمز السري الجديد يجب أن يتكون من 6 أرقام فقط.");
        }

        if (BlockedWeakPins.Contains(normalizedPin, StringComparer.Ordinal))
        {
            return new PinOperationResult(false, "لا يُسمح باستخدام الرموز الافتراضية الضعيفة مثل 123456 أو 000000.");
        }

        lock (_storeSync)
        {
            RefreshStateLocked();

            if (IsTamperedLocked || NeedsInitialSetup || _cachedRecord == null)
            {
                return new PinOperationResult(false, "تعذر الاسترداد في حالة التلف الشامل أو قبل الإعداد الأولي.");
            }

            var lockSeconds = GetRemainingSecondsLocked(_cachedRecord);
            if (lockSeconds > 0)
            {
                return new PinOperationResult(
                    false,
                    $"تم تقييد محاولات الاسترداد مؤقتاً. يرجى الانتظار {lockSeconds} ثانية.",
                    IsLockedOut: true,
                    RemainingLockoutSeconds: lockSeconds);
            }

            if (string.IsNullOrEmpty(normalizedRecovery) ||
                !_security.VerifyPassword(normalizedRecovery, _cachedRecord.RecoveryKeyHash))
            {
                var updatedFail = RecordFailedAttemptLocked(_cachedRecord);
                var secs = GetRemainingSecondsLocked(updatedFail);
                return new PinOperationResult(
                    false,
                    secs > 0
                        ? $"مفتاح الاسترداد غير صحيح. تم التقييد المؤقت لمدة {secs} ثانية."
                        : "مفتاح الاسترداد غير صحيح.",
                    IsLockedOut: secs > 0,
                    RemainingLockoutSeconds: secs);
            }

            // نجاح الاسترداد: تحديث الـ PIN + تدوير مفتاح الاسترداد لمنع إعادة استخدامه
            var rotatedRecoveryKey = GenerateRecoveryKey();
            var updatedRecord = _cachedRecord with
            {
                Revision = _cachedRecord.Revision + 1,
                PinHash = _security.HashPassword(normalizedPin),
                RecoveryKeyHash = _security.HashPassword(NormalizeRecoveryKey(rotatedRecoveryKey)),
                FailedAttempts = 0,
                LockoutUntilUtc = null,
                UpdatedAtUtc = _utcNow()
            };

            PersistRecordToAllStoresLocked(updatedRecord);
            _cachedRecord = updatedRecord;
            FailedAttempts = 0;
            CurrentRevision = updatedRecord.Revision;
            _audit?.LogEvent("PinResetViaRecoveryKey", "المدير العام", Core.Enums.RoleType.Admin, "تمت إعادة تعيين رمز PIN باستخدام مفتاح الاسترداد وتدوير المفتاح", "Warning");

            return new PinOperationResult(
                true,
                "تمت استعادة وتعيين الرمز السري الجديد بنجاح مع تدوير مفتاح الاسترداد.",
                NewRecoveryKey: rotatedRecoveryKey);
        }
    }

    public PinAuthResult TryBiometricUnlock(bool hardwareVerified)
    {
        if (!hardwareVerified)
        {
            _audit?.LogEvent("BiometricFailed", "المدير العام", Core.Enums.RoleType.Admin, "فشل التحقق عبر Windows Hello", "Warning");
            return new PinAuthResult(false, "لم تكتمل المصادقة الحيوية (Windows Hello).");
        }

        lock (_storeSync)
        {
            RefreshStateLocked();

            if (IsTamperedLocked || NeedsInitialSetup || _cachedRecord == null)
            {
                return new PinAuthResult(false, "الدخول الحيوي معطل حتى اكتمال الإعداد وسلامة مخازن الأمان.", IsTamperedLocked: IsTamperedLocked);
            }

            var lockSeconds = GetRemainingSecondsLocked(_cachedRecord);
            if (lockSeconds > 0)
            {
                return new PinAuthResult(false, $"الحساب مقيد مؤقتاً. انتظر {lockSeconds} ثانية.", IsLockedOut: true, RemainingLockoutSeconds: lockSeconds);
            }

            if (_cachedRecord.FailedAttempts > 0 || _cachedRecord.LockoutUntilUtc != null)
            {
                var cleared = _cachedRecord with
                {
                    Revision = _cachedRecord.Revision + 1,
                    FailedAttempts = 0,
                    LockoutUntilUtc = null,
                    UpdatedAtUtc = _utcNow()
                };
                PersistRecordToAllStoresLocked(cleared);
                _cachedRecord = cleared;
                CurrentRevision = cleared.Revision;
            }

            FailedAttempts = 0;
            IsLocked = false;
        }
        OnLockStateChanged?.Invoke();
        _audit?.LogEvent("BiometricUnlock", "المدير العام", Core.Enums.RoleType.Admin, "تم فتح النظام عبر Windows Hello", "Info");
        return new PinAuthResult(true, "تم فتح المنظومة عبر بصمة/وجه Windows Hello بنجاح.");
    }

    public void UnlockAsTeamMember(Core.Entities.TeamMember member)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (member.Role == Core.Enums.RoleType.Admin || !member.IsActive)
        {
            throw new InvalidOperationException("لا يُسمح باستخدام مسار دخول أعضاء الفريق لحساب مدير النظام أو لحساب معطّل.");
        }
        lock (_storeSync)
        {
            RefreshStateLocked();
            if (IsTamperedLocked || NeedsInitialSetup)
            {
                throw new InvalidOperationException("لا يمكن تسجيل دخول الفريق قبل تفعيل الحماية المشددة.");
            }
            IsLocked = false;
        }
        OnLockStateChanged?.Invoke();
        _audit?.LogEvent("TeamMemberUnlock", member.FullName, member.Role, $"تسجيل دخول عضو فريق ({member.DisplayRoleTitle})", "Info");
    }

    /// <summary>
    /// مسار دخول آمن ومفصول لنائب المدير / المدير المساعد بصلاحيات كاملة (Co-Admin)
    /// يشترط تفعيل الحساب + وجود رمز PIN شخصي مشفّر بـ PBKDF2 + عدم كونه حساب المدير الرئيسي (admin).
    /// </summary>
    public void UnlockAsAuthenticatedCoAdmin(Core.Entities.TeamMember coAdmin)
    {
        ArgumentNullException.ThrowIfNull(coAdmin);
        if (!coAdmin.IsActive ||
            coAdmin.Role != Core.Enums.RoleType.Admin ||
            string.IsNullOrWhiteSpace(coAdmin.AccessPinHash) ||
            string.Equals(coAdmin.Username, "admin", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("دخول المدير المساعد يتطلب حساباً نشطاً برمز PIN شخصي مستقل غير حساب المدير الرئيسي.");
        }
        lock (_storeSync)
        {
            RefreshStateLocked();
            if (IsTamperedLocked || NeedsInitialSetup)
            {
                throw new InvalidOperationException("لا يمكن تسجيل الدخول قبل تفعيل الحماية المشددة.");
            }
            IsLocked = false;
        }
        OnLockStateChanged?.Invoke();
        _audit?.LogEvent("CoAdminUnlock", coAdmin.FullName, coAdmin.Role, $"تسجيل دخول مدير مساعد/نائب مدير ({coAdmin.DisplayRoleTitle})", "Info");
    }

    public void Lock(string reason = "قفل يدوي")
    {
        lock (_storeSync)
        {
            IsLocked = true;
        }
        OnLockStateChanged?.Invoke();
        _audit?.LogEvent("SystemLocked", "النظام", null, reason, "Info");
    }

    public void RefreshStateFromStores()
    {
        lock (_storeSync)
        {
            RefreshStateLocked();
        }
    }

    private int ExpectedStoreCount => string.IsNullOrWhiteSpace(_options.SqliteDbPath) ? 2 : 3;

    private string PrimaryKeyPath => Path.Combine(_options.PrimaryDirectory, _options.KeyFileName);
    private string ShadowKeyPath => Path.Combine(_options.ShadowDirectory, _options.ShadowFileName);
    private string PrimaryEnrolledPath => Path.Combine(_options.PrimaryDirectory, _options.EnrolledMarkerFileName);
    private string ShadowEnrolledPath => Path.Combine(_options.ShadowDirectory, _options.ShadowEnrolledMarkerFileName);

    private void RefreshStateLocked()
    {
        var candidates = new List<PinRecordPayload>();
        bool anyCorruptOrInvalid = false;
        bool primaryFailedAsUnenrolledLegacy = false;
        bool shadowFileExists = File.Exists(ShadowKeyPath);
        bool dbRowExists = false;
        int storesPresent = 0;

        // 1. القراءة من الملف الأساسي master_security.key
        if (File.Exists(PrimaryKeyPath))
        {
            storesPresent++;
            if (TryReadSealedFile(PrimaryKeyPath, out var primaryPayload, out bool looksLikeV2Json))
            {
                candidates.Add(primaryPayload);
            }
            else if (!looksLikeV2Json)
            {
                // قد يكون ملف v1 قديم قبل الترقية للحصانة المشددة
                primaryFailedAsUnenrolledLegacy = true;
            }
            else
            {
                anyCorruptOrInvalid = true;
            }
        }

        // 2. القراءة من الملف الظلي المحمي .agency_shield.dat
        if (shadowFileExists)
        {
            storesPresent++;
            if (TryReadSealedFile(ShadowKeyPath, out var shadowPayload, out _))
            {
                candidates.Add(shadowPayload);
            }
            else
            {
                anyCorruptOrInvalid = true;
            }
        }

        // 3. القراءة من قاعدة بيانات SQLite (SecurityStates)
        if (!string.IsNullOrWhiteSpace(_options.SqliteDbPath) && File.Exists(_options.SqliteDbPath))
        {
            var dbLoad = TryReadSqliteStore();
            if (dbLoad.RowExists)
            {
                dbRowExists = true;
                storesPresent++;
                if (dbLoad.Record != null)
                {
                    candidates.Add(dbLoad.Record);
                }
                else
                {
                    anyCorruptOrInvalid = true;
                }
            }
        }

        if (candidates.Count > 0)
        {
            var best = candidates
                .OrderByDescending(c => c.Revision)
                .ThenByDescending(c => c.UpdatedAtUtc)
                .First();

            bool staleOrMissingStore =
                storesPresent < ExpectedStoreCount ||
                anyCorruptOrInvalid ||
                primaryFailedAsUnenrolledLegacy ||
                candidates.Any(c => c.Revision < best.Revision);

            if (staleOrMissingStore)
            {
                // ترميم ذاتي فوري للمخازن المفقودة أو المزورة أو المتقادمة (Rollback repair)
                PersistRecordToAllStoresLocked(best);
                TamperHealNotice = true;
            }

            if (!HasAnyValidEnrollmentMarker() || !HasSqliteEnrollmentEpoch())
            {
                WriteEnrollmentMarkersLocked(best.UpdatedAtUtc);
            }

            _cachedRecord = best;
            NeedsInitialSetup = false;
            IsTamperedLocked = false;
            FailedAttempts = best.FailedAttempts;
            CurrentRevision = best.Revision;
            IntegrityStoreCount = ExpectedStoreCount;
            return;
        }

        // لم يتم العثور على أي سجل صحيح: التمييز الصارم بين الترقية الأولى من v1 والعبث بعد التفعيل
        bool hasEnrolledEvidence =
            HasAnyEnrollmentFilePresent() ||
            HasSqliteEnrollmentEpoch() ||
            shadowFileExists ||
            dbRowExists;

        bool previouslyEnrolled = hasEnrolledEvidence || anyCorruptOrInvalid;

        // إذا كان الملف الأساسي غير v2 لكن وُجدت أي أدلة تفعيل مسبقة فهو عبث صريح وليس ترقية
        if (primaryFailedAsUnenrolledLegacy && hasEnrolledEvidence)
        {
            previouslyEnrolled = true;
        }

        _cachedRecord = null;
        FailedAttempts = 0;
        CurrentRevision = 0;
        IntegrityStoreCount = 0;

        if (previouslyEnrolled)
        {
            // مبدأ Fail-Closed: تم محو أو إتلاف المخازن بعد التهيئة المسبقة -> إغلاق دائم بدون تراجع لـ 123456
            NeedsInitialSetup = false;
            IsTamperedLocked = true;
        }
        else
        {
            NeedsInitialSetup = true;
            IsTamperedLocked = false;
        }
    }

    private PinRecordPayload RecordFailedAttemptLocked(PinRecordPayload current)
    {
        var now = _utcNow();
        var nextAttempts = current.FailedAttempts + 1;
        DateTime? lockoutUntil = nextAttempts >= LockoutThreshold
            ? now.AddSeconds(GetLockoutDurationSeconds(nextAttempts))
            : null;

        var updated = current with
        {
            Revision = current.Revision + 1,
            FailedAttempts = nextAttempts,
            LockoutUntilUtc = lockoutUntil,
            UpdatedAtUtc = now
        };

        PersistRecordToAllStoresLocked(updated);
        _cachedRecord = updated;
        FailedAttempts = updated.FailedAttempts;
        CurrentRevision = updated.Revision;
        return updated;
    }

    private static int GetLockoutDurationSeconds(int failedAttempts) => failedAttempts switch
    {
        <= 4 => 0,
        5 => 30,
        6 => 60,
        7 => 300,
        _ => 900
    };

    private int GetRemainingSecondsLocked(PinRecordPayload record)
    {
        if (record.LockoutUntilUtc is not DateTime until) return 0;
        var diff = (until - _utcNow()).TotalSeconds;
        return diff > 0 ? (int)Math.Ceiling(diff) : 0;
    }

    private bool TryReadSealedFile(string path, out PinRecordPayload payload, out bool looksLikeV2Json)
    {
        payload = default!;
        looksLikeV2Json = true;
        try
        {
            var raw = File.ReadAllText(path, Encoding.UTF8).Trim();
            looksLikeV2Json = raw.StartsWith('{');
            if (!looksLikeV2Json)
            {
                return false;
            }

            var envelope = JsonSerializer.Deserialize<SignedPinEnvelope>(raw);
            if (envelope == null ||
                string.IsNullOrWhiteSpace(envelope.SealedPayload) ||
                string.IsNullOrWhiteSpace(envelope.HmacSignature))
            {
                return false;
            }

            if (!_security.TryUnsealRecord(envelope.SealedPayload, RecordPurposeSeal, out var json))
            {
                return false;
            }

            var decoded = JsonSerializer.Deserialize<PinRecordPayload>(json);
            if (decoded == null || decoded.Version != 2)
            {
                return false;
            }

            if (!_security.VerifyHmac(BuildCanonicalString(decoded), RecordPurposeHmac, envelope.HmacSignature))
            {
                return false;
            }

            payload = decoded;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private (bool RowExists, PinRecordPayload? Record) TryReadSqliteStore()
    {
        if (string.IsNullOrWhiteSpace(_options.SqliteDbPath) || !File.Exists(_options.SqliteDbPath))
        {
            return (false, null);
        }

        try
        {
            using var conn = new SqliteConnection(AgencyManager.Infrastructure.Data.SqliteDurabilityHelper.BuildConnectionString(_options.SqliteDbPath!));
            conn.Open();

            // التحقق من وجود الجدول أولاً
            using (var checkCmd = conn.CreateCommand())
            {
                checkCmd.CommandText = "SELECT COUNT(1) FROM sqlite_master WHERE type = 'table' AND name = 'SecurityStates';";
                var exists = Convert.ToInt32(checkCmd.ExecuteScalar()) > 0;
                if (!exists) return (false, null);
            }

            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT Version, Revision, PinHash, RecoveryKeyHash, FailedAttempts, LockoutUntilUtc, UpdatedAtUtc, SealedPayload, HmacSignature
                FROM SecurityStates
                WHERE Id = 1
                LIMIT 1;";

            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
            {
                return (false, null);
            }

            int version = reader.GetInt32(0);
            long revision = reader.GetInt64(1);
            string pinHash = reader.GetString(2);
            string recoveryHash = reader.GetString(3);
            int failedAttempts = reader.GetInt32(4);
            string? lockoutStr = reader.IsDBNull(5) ? null : reader.GetString(5);
            string updatedStr = reader.GetString(6);
            string sealedPayload = reader.GetString(7);
            string hmacSig = reader.GetString(8);

            if (!_security.TryUnsealRecord(sealedPayload, RecordPurposeSeal, out var json))
            {
                return (true, null);
            }

            var decoded = JsonSerializer.Deserialize<PinRecordPayload>(json);
            if (decoded == null || decoded.Version != 2)
            {
                return (true, null);
            }

            if (!_security.VerifyHmac(BuildCanonicalString(decoded), RecordPurposeHmac, hmacSig))
            {
                return (true, null);
            }

            // التحقق المزدوج من تطابق الحقول العلائقية مع الحمولة المختومة لمنع تعديل SQL المباشر
            DateTime? parsedLockout = string.IsNullOrWhiteSpace(lockoutStr)
                ? null
                : DateTime.Parse(lockoutStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            DateTime parsedUpdated = DateTime.Parse(updatedStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

            if (decoded.Version != version ||
                decoded.Revision != revision ||
                !string.Equals(decoded.PinHash, pinHash, StringComparison.Ordinal) ||
                !string.Equals(decoded.RecoveryKeyHash, recoveryHash, StringComparison.Ordinal) ||
                decoded.FailedAttempts != failedAttempts ||
                decoded.LockoutUntilUtc?.Ticks != parsedLockout?.Ticks ||
                decoded.UpdatedAtUtc.Ticks != parsedUpdated.Ticks)
            {
                return (true, null);
            }

            return (true, decoded);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 5 || ex.SqliteErrorCode == 6)
        {
            // خطأ انشغال عابر لا يعني تلف أو تلاعب بالسجل
            return (false, null);
        }
        catch (IOException)
        {
            return (false, null);
        }
        catch
        {
            return (true, null);
        }
    }

    private void PersistRecordToAllStoresLocked(PinRecordPayload record)
    {
        var json = JsonSerializer.Serialize(record);
        var sealedPayload = _security.SealRecord(json, RecordPurposeSeal);
        var hmac = _security.ComputeHmac(BuildCanonicalString(record), RecordPurposeHmac);

        var envelope = new SignedPinEnvelope
        {
            SealedPayload = sealedPayload,
            HmacSignature = hmac
        };
        var envelopeJson = JsonSerializer.Serialize(envelope);

        WriteAtomicFile(PrimaryKeyPath, envelopeJson);
        WriteAtomicFile(ShadowKeyPath, envelopeJson);

        if (!string.IsNullOrWhiteSpace(_options.SqliteDbPath))
        {
            WriteSqliteStore(record, sealedPayload, hmac);
        }
    }

    private void WriteSqliteStore(PinRecordPayload record, string sealedPayload, string hmac)
    {
        var dbDir = Path.GetDirectoryName(_options.SqliteDbPath);
        if (!string.IsNullOrEmpty(dbDir) && !Directory.Exists(dbDir))
        {
            Directory.CreateDirectory(dbDir);
        }

        using var conn = new SqliteConnection(AgencyManager.Infrastructure.Data.SqliteDurabilityHelper.BuildConnectionString(_options.SqliteDbPath!));
        conn.Open();

        using (var ddl = conn.CreateCommand())
        {
            ddl.CommandText = @"
                CREATE TABLE IF NOT EXISTS SecurityStates (
                    Id INTEGER NOT NULL PRIMARY KEY,
                    Version INTEGER NOT NULL,
                    Revision INTEGER NOT NULL,
                    PinHash TEXT NOT NULL,
                    RecoveryKeyHash TEXT NOT NULL,
                    FailedAttempts INTEGER NOT NULL,
                    LockoutUntilUtc TEXT NULL,
                    UpdatedAtUtc TEXT NOT NULL,
                    SealedPayload TEXT NOT NULL,
                    HmacSignature TEXT NOT NULL
                );";
            ddl.ExecuteNonQuery();
        }

        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            INSERT INTO SecurityStates
                (Id, Version, Revision, PinHash, RecoveryKeyHash, FailedAttempts, LockoutUntilUtc, UpdatedAtUtc, SealedPayload, HmacSignature)
            VALUES
                (1, @Version, @Revision, @PinHash, @RecoveryKeyHash, @FailedAttempts, @LockoutUntilUtc, @UpdatedAtUtc, @SealedPayload, @HmacSignature)
            ON CONFLICT(Id) DO UPDATE SET
                Version = excluded.Version,
                Revision = excluded.Revision,
                PinHash = excluded.PinHash,
                RecoveryKeyHash = excluded.RecoveryKeyHash,
                FailedAttempts = excluded.FailedAttempts,
                LockoutUntilUtc = excluded.LockoutUntilUtc,
                UpdatedAtUtc = excluded.UpdatedAtUtc,
                SealedPayload = excluded.SealedPayload,
                HmacSignature = excluded.HmacSignature;";

        cmd.Parameters.AddWithValue("@Version", record.Version);
        cmd.Parameters.AddWithValue("@Revision", record.Revision);
        cmd.Parameters.AddWithValue("@PinHash", record.PinHash);
        cmd.Parameters.AddWithValue("@RecoveryKeyHash", record.RecoveryKeyHash);
        cmd.Parameters.AddWithValue("@FailedAttempts", record.FailedAttempts);
        cmd.Parameters.AddWithValue("@LockoutUntilUtc",
            record.LockoutUntilUtc.HasValue
                ? record.LockoutUntilUtc.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
                : DBNull.Value);
        cmd.Parameters.AddWithValue("@UpdatedAtUtc",
            record.UpdatedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@SealedPayload", sealedPayload);
        cmd.Parameters.AddWithValue("@HmacSignature", hmac);

        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    private void WriteEnrollmentMarkersLocked(DateTime timestampUtc)
    {
        var ticks = timestampUtc.ToUniversalTime().Ticks;
        var canonical = $"ENROLLED|v2|{ticks}";
        var sig = _security.ComputeHmac(canonical, EnrolledPurposeHmac);
        var markerContent = $"{canonical}|{sig}";

        WriteAtomicFile(PrimaryEnrolledPath, markerContent);
        WriteAtomicFile(ShadowEnrolledPath, markerContent);

        if (!string.IsNullOrWhiteSpace(_options.SqliteDbPath))
        {
            WriteSqliteEnrollmentEpoch(ticks, sig);
        }
    }

    private void WriteSqliteEnrollmentEpoch(long ticks, string sig)
    {
        var dbDir = Path.GetDirectoryName(_options.SqliteDbPath);
        if (!string.IsNullOrEmpty(dbDir) && !Directory.Exists(dbDir))
        {
            Directory.CreateDirectory(dbDir);
        }

        using var conn = new SqliteConnection(AgencyManager.Infrastructure.Data.SqliteDurabilityHelper.BuildConnectionString(_options.SqliteDbPath!));
        conn.Open();
        Data.SqliteDurabilityHelper.ConfigureConnection(conn, enableWal: false);

        using var tx = conn.BeginTransaction();
        using (var ddl = conn.CreateCommand())
        {
            ddl.Transaction = tx;
            ddl.CommandText = @"
                CREATE TABLE IF NOT EXISTS SecurityEpoch (
                    Id INTEGER NOT NULL PRIMARY KEY,
                    EnrolledAtUtc TEXT NOT NULL,
                    HmacSignature TEXT NOT NULL
                );";
            ddl.ExecuteNonQuery();
        }

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            INSERT OR IGNORE INTO SecurityEpoch (Id, EnrolledAtUtc, HmacSignature)
            VALUES (1, @Ticks, @Sig);";
        cmd.Parameters.AddWithValue("@Ticks", ticks.ToString(CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@Sig", sig);
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    private bool HasSqliteEnrollmentEpoch()
    {
        if (string.IsNullOrWhiteSpace(_options.SqliteDbPath) || !File.Exists(_options.SqliteDbPath))
        {
            return false;
        }

        try
        {
            using var conn = new SqliteConnection(AgencyManager.Infrastructure.Data.SqliteDurabilityHelper.BuildConnectionString(_options.SqliteDbPath!));
            conn.Open();

            using (var checkCmd = conn.CreateCommand())
            {
                checkCmd.CommandText = "SELECT COUNT(1) FROM sqlite_master WHERE type = 'table' AND name = 'SecurityEpoch';";
                if (Convert.ToInt32(checkCmd.ExecuteScalar()) == 0) return false;
            }

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(1) FROM SecurityEpoch WHERE Id = 1;";
            return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
        }
        catch
        {
            return false;
        }
    }

    private bool HasAnyEnrollmentFilePresent() =>
        File.Exists(PrimaryEnrolledPath) || File.Exists(ShadowEnrolledPath);

    private bool HasAnyValidEnrollmentMarker() =>
        IsValidEnrollmentMarkerFile(PrimaryEnrolledPath) || IsValidEnrollmentMarkerFile(ShadowEnrolledPath);

    private bool IsValidEnrollmentMarkerFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            var parts = File.ReadAllText(path, Encoding.UTF8).Trim().Split('|');
            if (parts.Length != 4) return false;
            var canonical = $"{parts[0]}|{parts[1]}|{parts[2]}";
            return _security.VerifyHmac(canonical, EnrolledPurposeHmac, parts[3]);
        }
        catch
        {
            return false;
        }
    }

    private static void WriteAtomicFile(string path, string content)
    {
        AtomicFileWriter.WriteAllTextAtomic(path, content, Encoding.UTF8, restrictiveUnixMode: true);
    }

    private static string BuildCanonicalString(PinRecordPayload p)
    {
        var lockTicks = p.LockoutUntilUtc?.ToUniversalTime().Ticks ?? -1L;
        var updatedTicks = p.UpdatedAtUtc.ToUniversalTime().Ticks;
        return string.Join('|',
            p.Version.ToString(CultureInfo.InvariantCulture),
            p.Revision.ToString(CultureInfo.InvariantCulture),
            p.PinHash,
            p.RecoveryKeyHash,
            p.FailedAttempts.ToString(CultureInfo.InvariantCulture),
            lockTicks.ToString(CultureInfo.InvariantCulture),
            updatedTicks.ToString(CultureInfo.InvariantCulture));
    }

    private static string GenerateRecoveryKey()
    {
        var sb = new StringBuilder("AGY");
        for (int group = 0; group < 4; group++)
        {
            sb.Append('-');
            for (int c = 0; c < 5; c++)
            {
                int idx = RandomNumberGenerator.GetInt32(RecoveryAlphabet.Length);
                sb.Append(RecoveryAlphabet[idx]);
            }
        }
        return sb.ToString();
    }

    private static string NormalizeRecoveryKey(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var chars = input.Trim().ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray();
        return new string(chars);
    }

    private sealed record PinRecordPayload
    {
        public int Version { get; init; } = 2;
        public long Revision { get; init; }
        public string PinHash { get; init; } = string.Empty;
        public string RecoveryKeyHash { get; init; } = string.Empty;
        public int FailedAttempts { get; init; }
        public DateTime? LockoutUntilUtc { get; init; }
        public DateTime UpdatedAtUtc { get; init; }
    }

    private sealed class SignedPinEnvelope
    {
        public string SealedPayload { get; set; } = string.Empty;
        public string HmacSignature { get; set; } = string.Empty;
    }
}
