namespace AgencyManager.Core.Entities;

/// <summary>
/// سجل مستند مُصدّر ومحفوظ داخل أرشيف النظام (عقود، فواتير، كشوف حسابات، عروض أسعار، تقارير).
/// </summary>
public class ArchivedDocument
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public string Category { get; set; } = "Contract"; // Contract, Invoice, Statement, Quote, Digest, Portal, Other
    public string LanguageCode { get; set; } = "ar";   // ar, he, ar-he
    public string MimeType { get; set; } = "application/pdf";
    public long FileSizeBytes { get; set; }
    public string ReferenceCode { get; set; } = string.Empty;
    public Guid? ClientId { get; set; }
    public string ClientName { get; set; } = string.Empty;
    public Guid? ContractId { get; set; }
    public string CreatedByUser { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string Notes { get; set; } = string.Empty;
}
