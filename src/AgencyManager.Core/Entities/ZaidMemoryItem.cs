namespace AgencyManager.Core.Entities;

public class ZaidMemoryItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Category { get; set; } = "preference"; // preference | client_note | workflow | fact | correction
    public string Key { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public int Importance { get; set; } = 3; // 1..5
    public int UsageCount { get; set; } = 1;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastUsedAtUtc { get; set; } = DateTime.UtcNow;
}
