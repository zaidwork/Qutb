using System.Net;
using AgencyManager.Core.Common;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using AgencyManager.Core.Services;

namespace AgencyManager.Infrastructure.Services;

public static class WhatsAppService
{
    private static string SanitizePhone(string phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return string.Empty;
        var digits = new string(phone.Where(char.IsDigit).ToArray());
        if (digits.StartsWith("00")) digits = digits[2..];

        // تحويل أرقام فلسطين والمحلية لصيغة دولية مقبولة لواتساب
        if (digits.StartsWith("05"))
        {
            digits = "970" + digits.Substring(1);
        }
        else if (digits.StartsWith("5") && digits.Length == 9)
        {
            digits = "970" + digits;
        }

        return digits;
    }

    public static string CreateWhatsAppUrl(string phone, string message)
    {
        var cleanPhone = SanitizePhone(phone);
        var encodedMsg = WebUtility.UrlEncode(message);
        return string.IsNullOrEmpty(cleanPhone)
            ? $"https://api.whatsapp.com/send?text={encodedMsg}"
            : $"https://api.whatsapp.com/send?phone={cleanPhone}&text={encodedMsg}";
    }

    private static decimal ComputeClientDebtSafe(Client? client)
    {
        if (client == null) return 0m;
        var contracts = client.Contracts?.ToList() ?? [];
        var payments = client.Payments?.Where(p => p.IsConfirmed).ToList() ?? [];
        if (contracts.Count == 0 && payments.Count == 0) return Math.Max(0m, client.OutstandingDebt);
        return FinancialLedgerService.Compute([client], contracts, payments).GetClient(client.Id).OutstandingDebt;
    }

    public static string GeneratePaymentReceiptMessage(Client client, PaymentRecord payment)
    {
        var clientName = string.IsNullOrEmpty(client.FullName) ? "العميل المحترم" : client.FullName;
        return $@"مرحباً {clientName}
تحية طيبة من إدارة الوكالة

تم بنجاح قيد وتأكيد استلام دفعتكم الكريمة:
- المبلغ المستلم: {CurrencyHelper.FormatIls(payment.Amount)}
- طريقة الدفع: {payment.Method.ToArabic()}
- التاريخ: {payment.PaymentDate:yyyy/MM/dd}
- الرقم المرجعي: {(string.IsNullOrEmpty(payment.ReferenceNumber) ? "سند نقدي" : payment.ReferenceNumber)}

الرصيد المتبقي على الحساب: {CurrencyHelper.FormatIls(ComputeClientDebtSafe(client))}

شاكرين تعاونكم وثقتكم بنا.";
    }

    public static string GenerateContractApprovedMessage(Client client, Contract contract)
    {
        var clientName = string.IsNullOrEmpty(client.FullName) ? "العميل المحترم" : client.FullName;
        return $@"أهلاً وسهلاً بحضرتك {clientName}
يسعدنا إعلامك ببدء تنفيذ مشروعكم الرسمي:
- المشروع: {contract.Title}
- رقم العقد: {contract.ContractNumber}
- موعد التسليم المتوقع: {contract.DeliveryDeadline:yyyy/MM/dd}

نتطلع لإنجاز مشروع مميز معكم.";
    }

    public static string GenerateCheckDueReminderMessage(Client client, BankCheck check)
    {
        var clientName = string.IsNullOrEmpty(client?.FullName) ? "العميل المحترم" : client.FullName;
        return $@"مرحباً {clientName}
تحية طيبة من إدارة الوكالة

نود تذكيركم باقتراب موعد استحقاق الشيك المصرفي رقم ({check.CheckNumber}) المسحوب على {check.BankName}:
- قيمة الشيك: {CurrencyHelper.FormatIls(check.Amount)}
- تاريخ الاستحقاق: {check.DueDate:yyyy/MM/dd}

يرجى التفضل بتأكيد تغطية الرصيد في الموعد المحدد، مع خالص الشكر.";
    }

    public static string GenerateCheckBouncedAlertMessage(Client client, BankCheck check)
    {
        var clientName = string.IsNullOrEmpty(client?.FullName) ? "العميل المحترم" : client.FullName;
        return $@"مرحباً {clientName}
نحيطكم علماً بأن الشيك رقم ({check.CheckNumber}) على بنك ({check.BankName}) بقيمة {CurrencyHelper.FormatIls(check.Amount)} وتاريخ استحقاق {check.DueDate:yyyy/MM/dd} قد عاد كـ (شيك مرتجع).

نرجو التواصل معنا لتسوية الدفعة في أقرب وقت ممكن. شكراً لتعاونكم.";
    }

    public static string GenerateOverdueDebtReminderMessage(Client client)
    {
        var clientName = string.IsNullOrEmpty(client?.FullName) ? "العميل المحترم" : client.FullName;
        return $@"مرحباً {clientName}
تحية طيبة من إدارة الوكالة

نود تذكيركم بالرصيد المتبقي المستحق على حسابكم بقيمة {CurrencyHelper.FormatIls(ComputeClientDebtSafe(client))}.
يسعدنا التنسيق معكم لإتمام السداد أو تزويدكم بكشف الحساب المحدّث. شاكرين تعاونكم.";
    }

    public static string GenerateContractSummaryWithTrackingMessage(
        string? agencyName,
        Client? client,
        Contract contract,
        string? trackingUrl = null,
        decimal? remainingOverride = null)
    {
        ArgumentNullException.ThrowIfNull(contract);
        var provider = string.IsNullOrWhiteSpace(agencyName) ? "Vivid Pulse" : agencyName.Trim();
        var clientName = string.IsNullOrWhiteSpace(client?.FullName) ? "العميل المحترم" : client.FullName.Trim();
        var remaining = remainingOverride ?? contract.RemainingBalance;
        var signStatus = contract.IsClientSigned
            ? $"موقّع إلكترونياً ({contract.ClientSignatureCode})"
            : "بانتظار الاعتماد/التوقيع من بوابة العميل";

        var lines = new List<string>
        {
            $"مرحباً {clientName}",
            $"تحية طيبة من {provider}",
            "",
            $"ملخص عقدكم الرسمي رقم ({contract.ContractNumber}):",
            $"- المشروع: {contract.Title}",
            $"- القيمة الإجمالية: {CurrencyHelper.FormatIls(contract.TotalAmount)}",
            $"- الرصيد المتبقي: {CurrencyHelper.FormatIls(remaining)}",
            $"- موعد التسليم المتوقع: {contract.DeliveryDeadline:yyyy/MM/dd}",
            $"- حالة التوقيع: {signStatus}"
        };

        if (!string.IsNullOrWhiteSpace(trackingUrl) &&
            Uri.TryCreate(trackingUrl.Trim(), UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            lines.Add("");
            lines.Add($"رابط متابعة مراحل التنفيذ لحظياً: {uri.AbsoluteUri}");
        }

        lines.Add("");
        lines.Add("نسعد بخدمتكم دائماً.");
        return string.Join("\n", lines);
    }

    public static string GenerateQuoteProposalMessage(
        string? agencyName,
        string? clientName,
        string projectTitle,
        decimal totalAmount,
        int validityDays = 14)
    {
        var provider = string.IsNullOrWhiteSpace(agencyName) ? "Vivid Pulse" : agencyName.Trim();
        var customer = string.IsNullOrWhiteSpace(clientName) ? "العميل المحترم" : clientName.Trim();
        var title = string.IsNullOrWhiteSpace(projectTitle) ? "المشروع المقترح" : projectTitle.Trim();
        var safeDays = Math.Clamp(validityDays, 1, 180);

        return $@"مرحباً {customer}
تحية طيبة من {provider}

يسرنا مشاركتكم عرض السعر المبدئي لمشروعكم:
- المشروع: {title}
- التكلفة التقديرية: {CurrencyHelper.FormatIls(Math.Max(0m, totalAmount))}
- صلاحية العرض: {safeDays} يوماً من تاريخ اليوم

بإمكاننا تزويدكم بنسخة PDF التفصيلية أو تعديل أي بند حسب أولوياتكم. بانتظار موافقتكم الكريمة للبدء.";
    }
}
