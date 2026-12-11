using AgencyManager.Core.Enums;

namespace AgencyManager.Core.Entities;

public class Client
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string FullName { get; set; } = string.Empty;
    public string CompanyName { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public string BrandColors { get; set; } = string.Empty;
    public string BrandFonts { get; set; } = string.Empty;
    public string BrandLinks { get; set; } = string.Empty;
    public DateTime? LastCollectionReminderAtUtc { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    // العقود والدفعات والشيكات
    public ICollection<Contract> Contracts { get; set; } = new List<Contract>();
    public ICollection<PaymentRecord> Payments { get; set; } = new List<PaymentRecord>();
    public ICollection<VaultCredential> Credentials { get; set; } = new List<VaultCredential>();
    public ICollection<BankCheck> Checks { get; set; } = new List<BankCheck>();

    // حسابات مالية مجمعة بالشيكل ₪ (تستبعد العقود الملغاة)
    public decimal TotalAgreedDeals => Contracts?.Where(c => c.Status != ContractStatus.Cancelled).Sum(c => Math.Max(0m, c.TotalAmount)) ?? 0m;
    public decimal TotalPaid => Payments?.Where(p => p.IsConfirmed && p.Amount > 0m).Sum(p => p.Amount) ?? 0m;
    public decimal BalanceDue => Math.Round(TotalAgreedDeals - TotalPaid, 2, MidpointRounding.AwayFromZero);
    public decimal OutstandingDebt => Math.Max(0m, BalanceDue);
    public decimal AdvanceCredit => Math.Max(0m, -BalanceDue);
}
