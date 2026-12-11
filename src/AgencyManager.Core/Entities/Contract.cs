using System.Security.Cryptography;
using AgencyManager.Core.Enums;

namespace AgencyManager.Core.Entities;

public class Contract
{
    public static string GenerateSecureTrackingToken() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    public Guid Id { get; set; } = Guid.NewGuid();
    public string ContractNumber { get; set; } = $"CNT-{DateTime.Now:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..5].ToUpperInvariant()}";
    public string Title { get; set; } = string.Empty;
    public Guid ClientId { get; set; }
    public Client? Client { get; set; }

    public decimal TotalAmount { get; set; } // بالشيكل ₪
    public DateTime StartDate { get; set; } = DateTime.Now;
    public DateTime DeliveryDeadline { get; set; } = DateTime.Now.AddDays(30);
    public ContractStatus Status { get; set; } = ContractStatus.Draft;
    public bool IsRetainer { get; set; } = false;
    public int BillingDay { get; set; } = 1;
    public DateTime? NextBillingDate { get; set; }

    // بنود ونطاق المشروع
    public string ProjectScope { get; set; } = string.Empty;
    public string TermsAndConditions { get; set; } = "1. يعتبر هذا العقد ملزماً للطرفين.\n2. يتم تسليم العمل وفق المراحل المتفق عليها.\n3. الدفعات تتم حسب التواريخ الموضحة.";

    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    // التوقيع الإلكتروني الموثّق للعميل عبر البوابة
    public string ClientSignedName { get; set; } = string.Empty;
    public DateTime? ClientSignedAtUtc { get; set; }
    public string ClientSignatureCode { get; set; } = string.Empty;
    public bool IsClientSigned => ClientSignedAtUtc.HasValue && !string.IsNullOrWhiteSpace(ClientSignedName);

    public string TrackingToken { get; set; } = GenerateSecureTrackingToken();
    public ICollection<ContractItem> Items { get; set; } = new List<ContractItem>();
    public ICollection<PaymentRecord> Payments { get; set; } = new List<PaymentRecord>();
    public ICollection<TaskItem> GeneratedTasks { get; set; } = new List<TaskItem>();
    public ICollection<BankCheck> Checks { get; set; } = new List<BankCheck>();

    public decimal EffectiveTotalAmount => Status == ContractStatus.Cancelled ? 0m : Math.Max(0m, TotalAmount);
    public decimal TotalPaid => Status == ContractStatus.Cancelled ? 0m : (Payments?.Where(p => p.IsConfirmed && p.Amount > 0m && (ClientId == Guid.Empty || p.ClientId == ClientId)).Sum(p => p.Amount) ?? 0m);
    public decimal RemainingBalance => Status == ContractStatus.Cancelled ? 0m : Math.Round(Math.Max(0m, EffectiveTotalAmount - TotalPaid), 2, MidpointRounding.AwayFromZero);

    // محرك حساب التكلفة وصافي الأرباح الفعلية للمشروع بالشيكل ₪
    public decimal ActualLaborCost => GeneratedTasks?.Sum(t => Math.Max(0m, t.ActualHoursSpent) * (t.AssignedToUser?.HourlyRate ?? 50m)) ?? 0;
    public decimal ActualNetProfit => EffectiveTotalAmount - ActualLaborCost;
    public decimal ProfitMarginPercentage => EffectiveTotalAmount > 0 ? Math.Round((ActualNetProfit / EffectiveTotalAmount) * 100m, 1, MidpointRounding.AwayFromZero) : 0;

    public int ProgressPercentage
    {
        get
        {
            if (Status == ContractStatus.Cancelled) return 0;
            if (Status == ContractStatus.Completed) return 100;
            if (GeneratedTasks != null && GeneratedTasks.Count > 0)
            {
                var completed = GeneratedTasks.Count(t => t.Status == TaskItemStatus.Completed);
                return (int)Math.Round((double)completed / GeneratedTasks.Count * 100);
            }
            if (EffectiveTotalAmount > 0 && TotalPaid > 0)
            {
                return (int)Math.Min(100, Math.Round((TotalPaid / EffectiveTotalAmount) * 100));
            }
            return Status == ContractStatus.Active ? 40 : 15;
        }
    }
}
