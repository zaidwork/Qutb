namespace AgencyManager.Core.Entities;

/// <summary>
/// سجل إصدارات وتطويرات هيكل النظام (Evolution Audit + 1-Click Rollback)
/// يُسجّل كل تعديل يجريه زيد أو الإدارة على المناصب أو الحقول أو الشاشات أو قواعد الأتمتة.
/// </summary>
public class AgencyExtensionRevision
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ExtensionType { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string Action { get; set; } = "create"; // create | update | toggle | delete | rollback
    public string PreviousTitle { get; set; } = string.Empty;
    public string? PreviousPayloadJson { get; set; }
    public bool? PreviousIsEnabled { get; set; }
    public string NewTitle { get; set; } = string.Empty;
    public string? NewPayloadJson { get; set; }
    public bool? NewIsEnabled { get; set; }
    public string Actor { get; set; } = "ZaidAi";
    public string Reason { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
