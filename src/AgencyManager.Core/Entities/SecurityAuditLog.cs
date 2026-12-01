using AgencyManager.Core.Enums;

namespace AgencyManager.Core.Entities;

public class SecurityAuditLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string EventType { get; set; } = string.Empty;
    public string ActorName { get; set; } = string.Empty;
    public RoleType? ActorRole { get; set; }
    public string Details { get; set; } = string.Empty;
    public string Severity { get; set; } = "Info"; // Info, Warning, Critical
}
