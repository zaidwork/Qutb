namespace AgencyManager.Core.Entities;

/// <summary>
/// امتدادات وقواعد ومظاهر ديناميكية ينشئها المساعد الذكي زيد أو الإدارة في وقت التشغيل وتُحفظ بأمان في SQLite.
/// </summary>
public class AgencyCustomExtension
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ExtensionType { get; set; } = "CustomRule"; // ThemePreset | CustomRule | ClientField | WorkflowMacro
    public string Key { get; set; } = string.Empty;
    public string DisplayTitle { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = "{}";
    public bool IsEnabled { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
