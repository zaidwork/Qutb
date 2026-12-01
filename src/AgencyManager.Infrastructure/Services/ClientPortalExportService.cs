using System.Net;
using System.Text;
using AgencyManager.Core.Common;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;

namespace AgencyManager.Infrastructure.Services;

public class AgencyDocumentInfo
{
    public string AgencyName { get; set; } = string.Empty;
    public string AgencySlogan { get; set; } = string.Empty;
    public string AgencyPhone { get; set; } = string.Empty;
    public string AgencyAddress { get; set; } = string.Empty;
    public string AgencyTaxNumber { get; set; } = string.Empty;
    public string InvoicePrefix { get; set; } = "AG-2026-";
    public decimal VatRatePercent { get; set; } = 16m;
    public string CurrencySymbol { get; set; } = "₪";
    public string ProgramName { get; set; } = "Qutb Enterprise OS";
    public byte[]? PlatformLogoBytes { get; set; }
    public byte[]? AppLogoBytes { get; set; }
}

/// <summary>
/// مصدّر صفحة HTML مستقلة ومتكاملة لبوابة العميل بأسلوب Apple Liquid Glass
/// مع ترميز جميع المدخلات ضد ثغرات XSS وعدم تضمين أي تكاليف داخلية أو بيانات سرية.
/// </summary>
public class ClientPortalExportService
{
    public string GenerateStandaloneHtml(
        Contract contract,
        AgencyDocumentInfo agency,
        decimal? effectivePaidOverride = null,
        decimal? remainingBalanceOverride = null)
    {
        ArgumentNullException.ThrowIfNull(contract);
        agency ??= new AgencyDocumentInfo();

        var effectiveAgreed = contract.EffectiveTotalAmount;
        var effectivePaid = effectivePaidOverride ?? contract.TotalPaid;
        var effectiveRemaining = remainingBalanceOverride ?? contract.RemainingBalance;

        static string Enc(string? v) => WebUtility.HtmlEncode(v ?? string.Empty);

        var clientName = Enc(contract.Client?.FullName);
        var companyName = Enc(contract.Client?.CompanyName);
        var agencyName = Enc(string.IsNullOrWhiteSpace(agency.AgencyName) ? "Vivid Pulse" : agency.AgencyName);
        var agencySlogan = Enc(string.IsNullOrWhiteSpace(agency.AgencySlogan) ? "Brand. Strategy. Digital." : agency.AgencySlogan);
        var title = Enc(contract.Title);
        var contractNum = Enc(contract.ContractNumber);
        var statusLabel = Enc(contract.Status.ToArabic());
        var progress = contract.ProgressPercentage;

        var tasksRows = new StringBuilder();
        var tasks = contract.GeneratedTasks?.OrderBy(t => t.Deadline).ToList() ?? [];
        foreach (var t in tasks)
        {
            var badgeClass = t.Status == TaskItemStatus.Completed ? "done" : "active";
            tasksRows.AppendLine($"""
                <div class="task-row">
                    <div>
                        <div class="task-title">{Enc(t.Title)}</div>
                        <div class="task-meta">الموعد المستهدف: {t.Deadline:yyyy/MM/dd}</div>
                    </div>
                    <span class="pill {badgeClass}">{Enc(t.Status.ToArabic())} ({t.ProgressPercentage}%)</span>
                </div>
            """);
        }

        if (tasks.Count == 0)
        {
            tasksRows.AppendLine("""<div class="empty">لا توجد مراحل عمل مسجلة بعد.</div>""");
        }

        var paymentsRows = new StringBuilder();
        var payments = contract.Payments?.Where(p => p.IsConfirmed).OrderByDescending(p => p.PaymentDate).ToList() ?? [];
        foreach (var p in payments)
        {
            paymentsRows.AppendLine($"""
                <tr>
                    <td class="mono">{p.PaymentDate:yyyy/MM/dd}</td>
                    <td class="mono paid">{Enc(CurrencyHelper.FormatIls(p.Amount))}</td>
                    <td>{Enc(p.Method.ToArabic())}</td>
                    <td class="mono">{Enc(string.IsNullOrWhiteSpace(p.ReferenceNumber) ? "-" : p.ReferenceNumber)}</td>
                </tr>
            """);
        }

        return $$"""
<!DOCTYPE html>
<html lang="ar" dir="rtl">
<head>
    <meta charset="utf-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1.0" />
    <title>تقرير تقدم المشروع - {{contractNum}}</title>
    <style>
        body {
            margin: 0;
            padding: 28px 16px;
            font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Tahoma, Arial, sans-serif;
            background: linear-gradient(135deg, #eef2ff 0%, #f8fafc 50%, #eff6ff 100%);
            color: #1d1d1f;
        }
        .container { max-width: 900px; margin: 0 auto; display: flex; flex-direction: column; gap: 18px; }
        .glass-card {
            background: rgba(255, 255, 255, 0.85);
            backdrop-filter: blur(20px);
            border: 1px solid rgba(255, 255, 255, 0.95);
            border-radius: 22px;
            padding: 24px;
            box-shadow: 0 12px 32px rgba(15, 23, 42, 0.06);
        }
        .head-top { display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 12px; }
        .badge { display: inline-block; padding: 5px 12px; border-radius: 999px; font-size: 12px; font-weight: 700; background: #e0f2fe; color: #0369a1; }
        .progress-track { height: 12px; background: #e2e8f0; border-radius: 999px; overflow: hidden; margin-top: 12px; }
        .progress-fill { height: 100%; width: {{progress}}%; background: linear-gradient(90deg, #0071e3, #34c759); border-radius: 999px; }
        .grid-3 { display: grid; grid-template-columns: repeat(auto-fit, minmax(190px, 1fr)); gap: 12px; }
        .stat { background: #f8fafc; border-radius: 16px; padding: 14px 16px; border: 1px solid #e2e8f0; }
        .stat-lbl { font-size: 12px; color: #64748b; }
        .stat-val { font-size: 19px; font-weight: 800; margin-top: 4px; }
        .task-row { display: flex; justify-content: space-between; align-items: center; padding: 12px 0; border-bottom: 1px solid #f1f5f9; }
        .task-row:last-child { border-bottom: none; }
        .task-title { font-weight: 700; font-size: 14px; }
        .task-meta { font-size: 12px; color: #64748b; }
        .pill { padding: 4px 10px; border-radius: 999px; font-size: 11.5px; font-weight: 700; }
        .pill.done { background: #dcfce7; color: #166534; }
        .pill.active { background: #eff6ff; color: #1d4ed8; }
        table { width: 100%; border-collapse: collapse; font-size: 13px; }
        th, td { text-align: right; padding: 10px 8px; border-bottom: 1px solid #f1f5f9; }
        th { color: #64748b; font-weight: 700; }
        .mono { font-family: Consolas, monospace; direction: ltr; }
        .paid { color: #059669; font-weight: 700; }
        .footer { text-align: center; font-size: 12px; color: #64748b; }
    </style>
</head>
<body>
    <div class="container">
        <div class="glass-card">
            <div class="head-top">
                <div>
                    <div class="badge">{{agencyName}} • {{contractNum}}</div>
                    <h1 style="margin: 10px 0 4px 0; font-size: 22px;">{{title}}</h1>
                    <div style="font-size: 13px; color: #475569;">العميل: <strong>{{clientName}}</strong> {{(string.IsNullOrEmpty(companyName) ? "" : $"({companyName})")}} • الحالة: <strong>{{statusLabel}}</strong></div>
                </div>
                <div style="text-align: center;">
                    <div style="font-size: 28px; font-weight: 900; color: #0071e3;">{{progress}}%</div>
                    <div style="font-size: 11.5px; color: #64748b;">نسبة الإنجاز</div>
                </div>
            </div>
            <div class="progress-track"><div class="progress-fill"></div></div>
        </div>

        <div class="grid-3">
            <div class="stat"><div class="stat-lbl">قيمة العقد</div><div class="stat-val mono">{{Enc(CurrencyHelper.FormatIls(effectiveAgreed))}}</div></div>
            <div class="stat"><div class="stat-lbl">إجمالي المدفوع</div><div class="stat-val mono paid">{{Enc(CurrencyHelper.FormatIls(effectivePaid))}}</div></div>
            <div class="stat"><div class="stat-lbl">المتبقي</div><div class="stat-val mono">{{Enc(CurrencyHelper.FormatIls(effectiveRemaining))}}</div></div>
        </div>

        <div class="glass-card">
            <h2 style="margin: 0 0 12px 0; font-size: 16px;">مراحل التنفيذ والتسليم ({{tasks.Count}})</h2>
            {{tasksRows}}
        </div>

        <div class="glass-card">
            <h2 style="margin: 0 0 12px 0; font-size: 16px;">سجل الدفعات المؤكدة ({{payments.Count}})</h2>
            <table>
                <thead><tr><th>التاريخ</th><th>المبلغ</th><th>طريقة الدفع</th><th>المرجع</th></tr></thead>
                <tbody>{{paymentsRows}}</tbody>
            </table>
        </div>

        <div class="footer">تم التوليد تلقائياً عبر {{agencyName}} ({{agencySlogan}}) بتاريخ {{DateTime.Now:yyyy/MM/dd HH:mm}}</div>
    </div>
</body>
</html>
""";
    }
}
