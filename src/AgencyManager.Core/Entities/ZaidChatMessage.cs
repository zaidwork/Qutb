namespace AgencyManager.Core.Entities;

public class ZaidChatMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ThreadId { get; set; } = Guid.Empty;
    public string ThreadTitle { get; set; } = string.Empty;
    public bool IsPinned { get; set; } = false;
    public string Role { get; set; } = "user"; // user | assistant
    public string AckPhrase { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string ProviderUsed { get; set; } = string.Empty;
    public string ModelUsed { get; set; } = string.Empty;
    public string ImagePreviewsJson { get; set; } = "[]";
    public string ActionLogsJson { get; set; } = "[]";
    public string PendingConfirmationsJson { get; set; } = "[]";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
