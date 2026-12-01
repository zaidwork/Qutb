namespace AgencyManager.Core.Entities;

/// <summary>
/// قيم الحقول المخصصة الديناميكية لأي كيان في النظام (عميل، عقد، مهمة، موظف، شيك)
/// تُمكّن زيد والإدارة من إضافة حقول جديدة تظهر فوراً على الشاشات وتُحفظ وتُبحث بأمان.
/// </summary>
public class EntityCustomValue
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string EntityType { get; set; } = "client"; // client | contract | task | team_member | check
    public Guid EntityId { get; set; }
    public string FieldKey { get; set; } = string.Empty;
    public string FieldValue { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
