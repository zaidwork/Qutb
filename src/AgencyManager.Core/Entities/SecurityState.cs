namespace AgencyManager.Core.Entities;

/// <summary>
/// سجل حالة الأمان والتشفير الموقّع رقمياً والمخزن داخل قاعدة البيانات
/// كنسخة احتياطية متزامنة ضد حذف أو تزوير ملفات الأمان المحلية.
/// </summary>
public class SecurityState
{
    public int Id { get; set; } = 1;
    public int Version { get; set; } = 2;
    public long Revision { get; set; }
    public string PinHash { get; set; } = string.Empty;
    public string RecoveryKeyHash { get; set; } = string.Empty;
    public int FailedAttempts { get; set; }
    public DateTime? LockoutUntilUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public string SealedPayload { get; set; } = string.Empty;
    public string HmacSignature { get; set; } = string.Empty;
}
