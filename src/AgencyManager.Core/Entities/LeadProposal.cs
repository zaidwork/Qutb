namespace AgencyManager.Core.Entities;

public class LeadProposal
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string FullName { get; set; } = string.Empty;
    public string CompanyName { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string ProjectTitle { get; set; } = string.Empty;
    public decimal ProposedAmount { get; set; }
    public string Scope { get; set; } = string.Empty;
    public string QuoteItemsJson { get; set; } = "[]";
    public int QuoteValidityDays { get; set; } = 14;
    public string Status { get; set; } = "new"; // new | sent | approved | converted | archived
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
