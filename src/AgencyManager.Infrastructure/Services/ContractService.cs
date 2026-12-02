using System.Net;
using System.Text;
using AgencyManager.Core.Common;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using AgencyManager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgencyManager.Infrastructure.Services;

public class ContractService
{
    private readonly AppDbContext _context;

    public ContractService(AppDbContext context)
    {
        _context = context;
    }

    private static readonly SemaphoreSlim DecomposeGate = new(1, 1);

    /// <summary>
    /// تفكيك بنود العقد تلقائياً إلى تاسكات مخصصة لكل تخصص في الفريق (مبرمج، مصمم، مونتير)
    /// </summary>
    public async Task<int> DecomposeContractToTasksAsync(Guid contractId)
    {
        await DecomposeGate.WaitAsync();
        try
        {
            await using var tx = await _context.Database.BeginTransactionAsync();

            var contract = await _context.Contracts
                .Include(c => c.Items)
                .FirstOrDefaultAsync(c => c.Id == contractId);

            if (contract == null || contract.Items.Count == 0 || contract.Status == ContractStatus.Cancelled)
                return 0;

            var pendingItems = contract.Items.Where(i => !i.IsConvertedToTask).ToList();
            if (pendingItems.Count == 0) return 0;

            var teamMembers = await _context.TeamMembers.Where(m => m.IsActive).ToListAsync();
            if (teamMembers.Count == 0) return 0;

            int tasksCreated = 0;

            foreach (var item in pendingItems)
            {
                TeamMember? targetMember = null;
                if (!string.IsNullOrWhiteSpace(item.CustomRoleKey))
                {
                    targetMember = teamMembers.FirstOrDefault(m =>
                        string.Equals(m.CustomRoleKey, item.CustomRoleKey, StringComparison.OrdinalIgnoreCase));
                }
                targetMember ??= teamMembers.FirstOrDefault(m => m.Role == item.TargetRole)
                                 ?? teamMembers.FirstOrDefault(m => m.Role != RoleType.Admin)
                                 ?? teamMembers.First();

                var task = new TaskItem
                {
                    Title = $"[{contract.Title}] {item.Title}",
                    Description = item.Description,
                    ContractId = contract.Id,
                    AssignedToUserId = item.AssignedToUserId ?? targetMember.Id,
                    Deadline = contract.DeliveryDeadline,
                    EstimatedHours = Math.Max(0m, item.EstimatedHours),
                    ActualHoursSpent = 0,
                    ProgressPercentage = 0,
                    Status = TaskItemStatus.Pending,
                    Priority = TaskPriority.High,
                    DeliverableLinkOrNotes = "مهمة تم توليدها تلقائياً من بنود العقد الرسمي"
                };

                item.IsConvertedToTask = true;
                item.AssignedToUserId = task.AssignedToUserId;
                _context.TaskItems.Add(task);
                tasksCreated++;
            }

            await _context.SaveChangesAsync();
            await tx.CommitAsync();
            return tasksCreated;
        }
        finally
        {
            DecomposeGate.Release();
        }
    }

    /// <summary>
    /// توليد صفحة عقد رسمي قابلة للطباعة الفورية على الورق قياس A4 بأسلوب تحريري أنيق
    /// </summary>
    public string GenerateContractHtml(
        Contract contract,
        string? agencyName = null,
        string? agencySlogan = null,
        string? agencyPhone = null,
        string? agencyAddress = null,
        decimal? effectivePaidOverride = null,
        decimal? remainingBalanceOverride = null)
    {
        var providerName = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(agencyName) ? "Vivid Pulse" : agencyName);
        var providerSlogan = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(agencySlogan) ? "Brand. Strategy. Digital." : agencySlogan);
        var providerPhone = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(agencyPhone) ? "059-9001122" : agencyPhone);
        var providerAddress = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(agencyAddress) ? "فلسطين" : agencyAddress);

        var clientName = WebUtility.HtmlEncode(contract.Client?.FullName ?? "العميل المحترم");
        var companyName = WebUtility.HtmlEncode(contract.Client?.CompanyName ?? "الشركة الشريكة");
        var phone = WebUtility.HtmlEncode(contract.Client?.Phone ?? "-");
        var clientAddress = WebUtility.HtmlEncode(contract.Client?.Address ?? "فلسطين");
        var contractNumber = WebUtility.HtmlEncode(contract.ContractNumber);
        var contractTitle = WebUtility.HtmlEncode(contract.Title);
        var terms = WebUtility.HtmlEncode(contract.TermsAndConditions);

        var sb = new StringBuilder();
        sb.Append($@"<!DOCTYPE html>
<html lang=""ar"" dir=""rtl"">
<head>
    <meta charset=""UTF-8"">
    <title>عقد اتفاق وتقديم خدمات - {contractNumber}</title>
    <style>
        @page {{ size: A4; margin: 14mm; }}
        body {{
            font-family: 'IBM Plex Sans Arabic', -apple-system, BlinkMacSystemFont, 'Segoe UI', Tahoma, sans-serif;
            color: #0F172A;
            background: #FFFFFF;
            margin: 0;
            padding: 18px;
            direction: rtl;
            line-height: 1.6;
        }}
        .header {{
            display: flex;
            justify-content: space-between;
            align-items: center;
            border-bottom: 2px solid #E2E8F0;
            padding-bottom: 16px;
            margin-bottom: 22px;
        }}
        .brand-row {{
            display: flex;
            align-items: center;
            gap: 12px;
        }}
        .brand-mark {{
            width: 42px;
            height: 42px;
            border-radius: 12px;
            background: #2563EB;
            color: #FFFFFF;
            display: flex;
            align-items: center;
            justify-content: center;
            font-weight: 900;
            font-size: 20px;
        }}
        .logo-area h1 {{
            margin: 0;
            color: #0F172A;
            font-size: 20px;
            font-weight: 800;
        }}
        .contract-meta {{
            text-align: left;
            font-size: 13px;
            color: #475569;
        }}
        .contract-meta span {{
            font-weight: 700;
            color: #0F172A;
        }}
        .title-banner {{
            background: #F8FAFC;
            padding: 14px 18px;
            border-radius: 14px;
            border: 1px solid #E2E8F0;
            border-right: 4px solid #2563EB;
            margin-bottom: 22px;
        }}
        .title-banner h2 {{
            margin: 0;
            font-size: 17px;
            color: #0F172A;
        }}
        .parties-box {{
            display: grid;
            grid-template-columns: 1fr 1fr;
            gap: 16px;
            margin-bottom: 22px;
        }}
        .party-card {{
            border: 1px solid #E2E8F0;
            padding: 14px 16px;
            border-radius: 14px;
            background: #F8FAFC;
        }}
        .party-card h3 {{
            margin: 0 0 8px 0;
            color: #2563EB;
            font-size: 14px;
            border-bottom: 1px solid #E2E8F0;
            padding-bottom: 6px;
        }}
        .party-card p {{
            margin: 4px 0;
            font-size: 13px;
            color: #334155;
        }}
        table {{
            width: 100%;
            border-collapse: collapse;
            margin: 16px 0;
            border-radius: 12px;
            overflow: hidden;
        }}
        th, td {{
            border: 1px solid #E2E8F0;
            padding: 10px 14px;
            text-align: right;
            font-size: 13.5px;
        }}
        th {{
            background-color: #F1F5F9;
            color: #334155;
            font-weight: 700;
        }}
        .total-box {{
            margin-top: 14px;
            padding: 14px 18px;
            background: #EFF6FF;
            border: 1px solid #BFDBFE;
            border-radius: 14px;
            text-align: left;
            font-size: 15px;
        }}
        .total-box .amount {{
            font-size: 20px;
            font-weight: 800;
            color: #1D4ED8;
        }}
        .badge {{
            display: inline-block;
            padding: 3px 9px;
            border-radius: 999px;
            font-size: 11.5px;
            font-weight: 700;
            background: #EFF6FF;
            color: #1D4ED8;
        }}
        .terms-section {{
            margin-top: 22px;
            font-size: 13px;
            color: #475569;
            line-height: 1.8;
            white-space: pre-line;
            border-top: 1px solid #E2E8F0;
            padding-top: 14px;
        }}
        .signature-section {{
            margin-top: 34px;
            display: flex;
            justify-content: space-between;
            page-break-inside: avoid;
        }}
        .sig-box {{
            width: 45%;
            border: 1px dashed #94A3B8;
            border-radius: 14px;
            padding: 18px;
            text-align: center;
        }}
        .sig-space {{
            height: 64px;
        }}
        @media print {{
            body {{ padding: 0; }}
        }}
    </style>
</head>
<body>
    <div class=""header"">
        <div class=""brand-row"">
            <div class=""brand-mark"">A</div>
            <div class=""logo-area"">
                <h1>{providerName}</h1>
                <p style=""margin: 2px 0 0 0; color: #64748B; font-size: 12px;"">{providerSlogan}</p>
            </div>
        </div>
        <div class=""contract-meta"">
            <div>رقم العقد: <span>{contractNumber}</span></div>
            <div>تاريخ التحرير: <span>{contract.StartDate:yyyy/MM/dd}</span></div>
            <div>موعد التسليم: <span>{contract.DeliveryDeadline:yyyy/MM/dd}</span></div>
        </div>
    </div>

    <div class=""title-banner"">
        <h2>{contractTitle}</h2>
    </div>

    <div class=""parties-box"">
        <div class=""party-card"">
            <h3>الطرف الأول (مقدم الخدمة)</h3>
            <p><strong>{providerName}</strong></p>
            <p>العنوان: {providerAddress}</p>
            <p>هاتف الدعم: {providerPhone}</p>
        </div>
        <div class=""party-card"">
            <h3>الطرف الثاني (العميل)</h3>
            <p><strong>{clientName}</strong> — {companyName}</p>
            <p>هاتف العميل: {phone}</p>
            <p>العنوان: {clientAddress}</p>
        </div>
    </div>

    <h3 style=""color: #0F172A; margin-bottom: 8px; font-size: 15px;"">بنود ونطاق المشروع المتفق عليه:</h3>
    <table>
        <thead>
            <tr>
                <th style=""width: 46px;"">#</th>
                <th>البند والمخرج المطلوب</th>
                <th style=""width: 130px;"">التخصص</th>
                <th style=""width: 140px; text-align: left;"">القيمة بالشيكل</th>
            </tr>
        </thead>
        <tbody>");

        int index = 1;
        foreach (var item in contract.Items)
        {
            var itemTitle = WebUtility.HtmlEncode(item.Title);
            var itemDesc = WebUtility.HtmlEncode(item.Description);
            var roleText = WebUtility.HtmlEncode(item.DisplayTargetRoleTitle);

            sb.Append($@"
            <tr>
                <td>{index++}</td>
                <td>
                    <strong>{itemTitle}</strong>
                    <div style=""color: #64748B; font-size: 12px; margin-top: 3px;"">{itemDesc}</div>
                </td>
                <td><span class=""badge"">{roleText}</span></td>
                <td style=""text-align: left; font-weight: bold;"">{CurrencyHelper.FormatIls(item.Price)}</td>
            </tr>");
        }

        decimal displayPaid = effectivePaidOverride ?? contract.TotalPaid;
        decimal displayRemaining = remainingBalanceOverride ?? contract.RemainingBalance;

        sb.Append($@"
        </tbody>
    </table>

    <div class=""total-box"">
        <div>إجمالي قيمة العقد: <span class=""amount"">{CurrencyHelper.FormatIls(contract.TotalAmount)}</span></div>
        <div style=""font-size: 13.5px; color: #475569; margin-top: 4px;"">
            المدفوع: {CurrencyHelper.FormatIls(displayPaid)} | المتبقي للاستحقاق: <strong style=""color: #B45309;"">{CurrencyHelper.FormatIls(displayRemaining)}</strong>
        </div>
    </div>

    <div class=""terms-section"">
        <h4 style=""margin: 0 0 6px 0; color: #0F172A;"">الشروط والأحكام المتفق عليها:</h4>
        {terms}
    </div>

    <div class=""signature-section"">
        <div class=""sig-box"">
            <strong>توقيع وختم الطرف الأول</strong>
            <div class=""sig-space""></div>
            <span style=""font-size: 12px; color: #64748B;"">{providerName}</span>
        </div>
        <div class=""sig-box"">
            <strong>توقيع الطرف الثاني (العميل)</strong>
            <div class=""sig-space""></div>
            <span style=""font-size: 12px; color: #64748B;"">{clientName}</span>
        </div>
    </div>
</body>
</html>");

        return sb.ToString();
    }
}
