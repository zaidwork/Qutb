using System.Globalization;
using System.Reflection;
using System.Text;
using AgencyManager.Core.Common;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using AgencyManager.Core.Services;
using iTextSharp.text;
using iTextSharp.text.pdf;

namespace AgencyManager.Infrastructure.Services;

/// <summary>
/// محرك توليد مستندات PDF الرسمية الفاخرة (RTL عربي + عبري) باستخدام iTextSharp:
/// - ممهور بشعار المنصة الرسمي وشعار البرنامج وعلامة مائية مؤسسية وترقيم صفحات تلقائي
/// - عقود مشاريع قياسية وقانونية باللغات الثلاث (العربية / العبرية / ثنائي اللغة عربي + عبري)
/// - فواتير ضريبية وكشوف حسابات وعروض أسعار وتقارير شهرية موحدة الهوية
/// </summary>
public class PdfReportService
{
    private const string PlatformLogoResourceName = "AgencyManager.Infrastructure.Assets.vivid-pulse-full.png";
    private const string AppLogoResourceName = "AgencyManager.Infrastructure.Assets.vivid-pulse-mark.png";

    private static readonly Lazy<byte[]?> EmbeddedPlatformLogo = new(() => LoadEmbeddedAsset(PlatformLogoResourceName));
    private static readonly Lazy<byte[]?> EmbeddedAppLogo = new(() => LoadEmbeddedAsset(AppLogoResourceName));

    private static readonly BaseColor NavyDark = new(19, 45, 99);       // #132D63
    private static readonly BaseColor NavyPrimary = new(29, 78, 158);   // #1D4E9E
    private static readonly BaseColor GoldAccent = new(244, 169, 24);   // #F4A918
    private static readonly BaseColor GoldDark = new(180, 110, 4);      // #B46E04
    private static readonly BaseColor GoldSoft = new(255, 251, 235);    // #FFFBEB
    private static readonly BaseColor SlateInk = new(15, 23, 42);       // #0F172A
    private static readonly BaseColor MutedInk = new(100, 116, 139);    // #64748B
    private static readonly BaseColor SurfaceSoft = new(248, 250, 252); // #F8FAFC
    private static readonly BaseColor SurfaceTint = new(239, 246, 255); // #EFF6FF
    private static readonly BaseColor BorderLight = new(218, 226, 238); // #DAE2EE
    private static readonly BaseColor EmeraldInk = new(5, 150, 105);    // #059669

    static PdfReportService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static (decimal NetAmount, decimal VatAmount) CalculateVatBreakdown(decimal grossAmount, decimal vatRatePercent)
    {
        if (vatRatePercent <= 0) return (Math.Round(grossAmount, 2, MidpointRounding.AwayFromZero), 0m);
        var net = Math.Round(grossAmount / (1m + (vatRatePercent / 100m)), 2, MidpointRounding.AwayFromZero);
        var vat = Math.Round(grossAmount - net, 2, MidpointRounding.AwayFromZero);
        return (net, vat);
    }

    public byte[] GeneratePaymentInvoicePdf(AgencyDocumentInfo agency, PaymentRecord payment, string? invoiceNumber = null)
    {
        ArgumentNullException.ThrowIfNull(payment);
        agency ??= new AgencyDocumentInfo();

        var invNo = string.IsNullOrWhiteSpace(invoiceNumber)
            ? $"{agency.InvoicePrefix}{payment.PaymentDate:yyyyMMdd}-{payment.Id.ToString("N")[..4].ToUpperInvariant()}"
            : invoiceNumber;

        var vat = CalculateVatBreakdown(payment.Amount, agency.VatRatePercent);

        return RenderDocument(agency, DocumentLanguage.Arabic, (doc, writer, fonts) =>
        {
            AddExecutiveHeader(doc, agency, "فاتورة ضريبية / سند قبض رسمي", invNo, DocumentLanguage.Arabic, fonts);

            var metaTable = CreateRtlTable(2, keepTogether: true);
            AddKvCell(metaTable, "اسم العميل:", payment.Client?.FullName ?? "-", fonts);
            AddKvCell(metaTable, "الشركة / الجهة:", string.IsNullOrWhiteSpace(payment.Client?.CompanyName) ? "-" : payment.Client.CompanyName, fonts);
            AddKvCell(metaTable, "تاريخ الإصدار:", payment.PaymentDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture), fonts);
            AddKvCell(metaTable, "طريقة الدفع:", payment.Method.ToArabic(), fonts);
            AddKvCell(metaTable, "الرقم المرجعي:", string.IsNullOrWhiteSpace(payment.ReferenceNumber) ? "-" : payment.ReferenceNumber, fonts);
            AddKvCell(metaTable, "المشروع المرتبط:", payment.Contract?.Title ?? "دفعة عامة", fonts);
            doc.Add(metaTable);

            AddSpacer(doc, 10f);

            var itemsTable = CreateRtlTable(3, [46f, 26f, 28f], keepTogether: true, headerRows: 1);
            AddHeaderCell(itemsTable, "البيان", fonts);
            AddHeaderCell(itemsTable, "النسبة / التفصيل", fonts);
            AddHeaderCell(itemsTable, "المبلغ", fonts);

            AddBodyCell(itemsTable, string.IsNullOrWhiteSpace(payment.Notes) ? "دفعة مالية مستلمة عن خدمات رقمية" : payment.Notes, fonts, striped: false);
            AddBodyCell(itemsTable, "صافي المبلغ قبل الضريبة", fonts, striped: false);
            AddBodyCell(itemsTable, CurrencyHelper.FormatIls(vat.NetAmount, includeDecimals: true), fonts, Element.ALIGN_LEFT, striped: false);

            AddBodyCell(itemsTable, $"ضريبة القيمة المضافة ({agency.VatRatePercent:0.##}%)", fonts, striped: true);
            AddBodyCell(itemsTable, $"شاملة حسب {agency.VatRatePercent:0.##}%", fonts, striped: true);
            AddBodyCell(itemsTable, CurrencyHelper.FormatIls(vat.VatAmount, includeDecimals: true), fonts, Element.ALIGN_LEFT, striped: true);

            AddHeaderCell(itemsTable, "الإجمالي المستلم (شامل الضريبة)", fonts, NavyDark);
            AddHeaderCell(itemsTable, "مؤكد ومقيد", fonts, NavyDark);
            AddHeaderCell(itemsTable, CurrencyHelper.FormatIls(payment.Amount, includeDecimals: true), fonts, NavyPrimary);
            doc.Add(itemsTable);
        });
    }

    public byte[] GenerateContractPdf(
        AgencyDocumentInfo agency,
        Contract contract,
        DocumentLanguage language = DocumentLanguage.Arabic)
    {
        ArgumentNullException.ThrowIfNull(contract);
        agency ??= new AgencyDocumentInfo();

        var agencyName = string.IsNullOrWhiteSpace(agency.AgencyName) ? "Vivid Pulse" : agency.AgencyName;
        var programName = string.IsNullOrWhiteSpace(agency.ProgramName) ? "Qutb Enterprise OS" : agency.ProgramName;
        var vat = CalculateVatBreakdown(contract.TotalAmount, agency.VatRatePercent);
        var confirmedPaid = (contract.Payments ?? []).Where(p => p.IsConfirmed && p.Amount > 0m).Sum(p => p.Amount);
        var remainingEst = Math.Max(0m, contract.TotalAmount - confirmedPaid);

        return RenderDocument(agency, language, (doc, writer, fonts) =>
        {
            var docTitle = language switch
            {
                DocumentLanguage.Hebrew => "הסכם רשמי למתן שירותים דיגיטליים",
                DocumentLanguage.BilingualArHe => "عقد خدمات رقمية رسمي | הסכם שירותים דיגיטליים",
                _ => "عقد رسمي لتنفيذ مشروع خدمات رقمية"
            };

            AddExecutiveHeader(doc, agency, docTitle, contract.ContractNumber, language, fonts);
            AddContractHeroBanner(doc, contract, language, fonts);

            // بطاقة الطرفين الرسمية
            EnsureVerticalSpace(doc, writer, 130f);
            AddSectionTitle(doc, BiText(language,
                "أولاً: أطراف التعاقد والبيانات الرسمية",
                "א. הצדדים להסכם ופרטי התקשרות",
                "أولاً: أطراف التعاقد  |  א. הצדדים להסכם"), fonts);

            var partiesTable = CreateRtlTable(2, [50f, 50f], keepTogether: true);
            AddPartyCardCell(
                partiesTable,
                BiText(language, "الطرف الأول (مقدم الخدمة)", "צד א׳ (נותן השירות)", "الطرف الأول  |  צד א׳"),
                [
                    (BiText(language, "الجهة / الوكالة:", "שם החברה:", "الجهة / שם:"), agencyName),
                    (BiText(language, "الرقم الضريبي:", "ח.פ / ע.מ:", "ضريبي / ע.מ:"), string.IsNullOrWhiteSpace(agency.AgencyTaxNumber) ? "-" : agency.AgencyTaxNumber),
                    (BiText(language, "الهاتف:", "טלפון:", "هاتف / טלפון:"), string.IsNullOrWhiteSpace(agency.AgencyPhone) ? "-" : agency.AgencyPhone),
                    (BiText(language, "العنوان:", "כתובת:", "عنوان / כתובת:"), string.IsNullOrWhiteSpace(agency.AgencyAddress) ? "-" : agency.AgencyAddress)
                ],
                NavyPrimary,
                fonts);

            var clientCompany = string.IsNullOrWhiteSpace(contract.Client?.CompanyName) ? "-" : contract.Client.CompanyName;
            AddPartyCardCell(
                partiesTable,
                BiText(language, "الطرف الثاني (العميل)", "צד ב׳ (הלקוח)", "الطرف الثاني  |  צד ב׳"),
                [
                    (BiText(language, "الاسم الكامل:", "שם מלא:", "العميل / לקוח:"), contract.Client?.FullName ?? "-"),
                    (BiText(language, "الشركة / المؤسسة:", "חברה / עסק:", "شركة / חברה:"), clientCompany),
                    (BiText(language, "الهاتف:", "טלפון:", "هاتف / טלפון:"), string.IsNullOrWhiteSpace(contract.Client?.Phone) ? "-" : contract.Client.Phone),
                    (BiText(language, "البريد الإلكتروني:", "דוא״ל:", "بريد / דוא״ל:"), string.IsNullOrWhiteSpace(contract.Client?.Email) ? "-" : contract.Client.Email)
                ],
                GoldDark,
                fonts);
            doc.Add(partiesTable);

            AddSpacer(doc, 7f);

            // شريط الملخص المالي والزمني (4 بطاقات)
            EnsureVerticalSpace(doc, writer, 58f);
            var kpiTable = CreateRtlTable(4, [25f, 25f, 25f, 25f], keepTogether: true);
            AddKpiCard(kpiTable,
                BiText(language, "قيمة العقد الإجمالية", "תמורה כוללת (כולל מע״מ)", "قيمة العقد / תמורה"),
                CurrencyHelper.FormatIls(contract.TotalAmount),
                NavyDark,
                fonts);
            AddKpiCard(kpiTable,
                BiText(language, "تاريخ البدء", "תאריך התחלה", "البدء / התחלה"),
                contract.StartDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture),
                NavyPrimary,
                fonts);
            AddKpiCard(kpiTable,
                BiText(language, "موعد التسليم", "מועד אספקה", "التسليم / אספקה"),
                contract.DeliveryDeadline.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture),
                GoldDark,
                fonts);
            var statusLabel = language switch
            {
                DocumentLanguage.Hebrew => contract.Status.ToHebrew(),
                DocumentLanguage.BilingualArHe => $"{contract.Status.ToArabic()} / {contract.Status.ToHebrew()}",
                _ => contract.Status.ToArabic()
            };
            AddKpiCard(kpiTable,
                BiText(language, "حالة العقد", "סטטוס ההסכם", "الحالة / סטטוס"),
                statusLabel,
                EmeraldInk,
                fonts);
            doc.Add(kpiTable);

            // التمهيد ونطاق العمل
            EnsureVerticalSpace(doc, writer, 110f);
            AddSectionTitle(doc, BiText(language,
                "ثانياً: التمهيد ونطاق المشروع",
                "ב. מבוא והיקף הפרויקט",
                "ثانياً: التمهيد ونطاق العمل  |  ב. מבוא והיקף הפרויקט"), fonts);

            var scopeText = string.IsNullOrWhiteSpace(contract.ProjectScope)
                ? BiText(language,
                    "تنفيذ كافة المخرجات والخدمات الرقمية المتفق عليها وفق أعلى المعايير المهنية والفنية.",
                    "ביצוע מלוא התוצרים והשירותים הדיגיטליים המוסכמים בסטנדרט מקצועי ואיכותי גבוה.",
                    "تنفيذ كافة المخرجات وفق المعايير المعتمدة | ביצוע מלוא התוצרים בסטנדרט מקצועי גבוה.")
                : contract.ProjectScope;

            if (language == DocumentLanguage.BilingualArHe)
            {
                AddBilingualClauseRow(
                    doc,
                    $"أبرم هذا العقد بتوافق الطرفين لتنفيذ مشروع «{contract.Title}» وفق المخرجات والجداول الزمنية المحددة في هذه الوثيقة، وتعتبر جميع البيانات والبنود المذكورة جزءاً لا يتجزأ من العقد.",
                    $"הסכם זה נערך ונחתם בהסכמת שני הצדדים לביצוע פרויקט «{contract.Title}» בהתאם לתוצרים, לוחות הזמנים והתנאים המפורטים במסמך זה.",
                    fonts);
                AddSpacer(doc, 5f);
                AddHighlightedScopeBox(doc, "تفاصيل ونطاق العمل (Project Scope / היקף העבודה):", scopeText, fonts);
            }
            else if (language == DocumentLanguage.Hebrew)
            {
                AddRtlParagraphBlock(doc,
                    new Paragraph($"הסכם זה נערך ונחתם בהסכמת שני הצדדים לביצוע פרויקט «{contract.Title}» בהתאם לתוצרים, לוחות הזמנים והתמורה המפורטים להלן.", fonts.Body));
                AddHighlightedScopeBox(doc, "היקף העבודה והמפרט הטכני:", scopeText, fonts);
            }
            else
            {
                AddRtlParagraphBlock(doc,
                    new Paragraph($"أُبرم هذا العقد بتوافق وإرادة الطرفين لتنفيذ مشروع «{contract.Title}» وفق المخرجات والجداول الزمنية والقيمة المالية الموضحة أدناه، ويُعد التمهيد والبنود جزءاً لا يتجزأ منه.", fonts.Body));
                AddHighlightedScopeBox(doc, "نطاق العمل والمواصفات المعتمدة:", scopeText, fonts);
            }

            // جدول البنود والمخرجات
            var items = contract.Items?.ToList() ?? [];
            EnsureVerticalSpace(doc, writer, 105f);
            AddSectionTitle(doc, BiText(language,
                $"ثالثاً: جدول البنود والمخرجات والتكلفة ({items.Count})",
                $"ג. פירוט תוצרים, שירותים ותמחור ({items.Count})",
                $"ثالثاً: جدول البنود والمخرجات  |  ג. פירוט תוצרים ותמחור ({items.Count})"), fonts);

            var itemsTable = CreateRtlTable(5, [8f, 40f, 22f, 12f, 18f], keepTogether: false, headerRows: 1);
            AddHeaderCell(itemsTable, "#", fonts, NavyDark);
            AddHeaderCell(itemsTable, BiText(language, "البند / المخرج", "תיאור השירות / תוצר", "البند / תיאור השירות"), fonts, NavyDark);
            AddHeaderCell(itemsTable, BiText(language, "التخصص", "תחום מקצועי", "التخصص / תחום"), fonts, NavyDark);
            AddHeaderCell(itemsTable, BiText(language, "الساعات", "שעות", "الساعات / שעות"), fonts, NavyDark);
            AddHeaderCell(itemsTable, BiText(language, "القيمة", "עלות", "القيمة / עלות"), fonts, NavyDark);

            if (items.Count > 0)
            {
                int idx = 1;
                foreach (var item in items)
                {
                    bool striped = idx % 2 == 0;
                    var roleDisplay = language switch
                    {
                        DocumentLanguage.Hebrew => !string.IsNullOrWhiteSpace(item.CustomRoleKey) ? item.DisplayTargetRoleTitle : item.TargetRole.ToHebrew(),
                        DocumentLanguage.BilingualArHe => !string.IsNullOrWhiteSpace(item.CustomRoleKey)
                            ? item.DisplayTargetRoleTitle
                            : $"{item.TargetRole.ToArabic()} / {item.TargetRole.ToHebrew()}",
                        _ => item.DisplayTargetRoleTitle
                    };
                    AddBodyCell(itemsTable, idx.ToString(CultureInfo.InvariantCulture), fonts, Element.ALIGN_CENTER, striped);
                    AddBodyCell(itemsTable, item.Title, fonts, Element.ALIGN_RIGHT, striped);
                    AddBodyCell(itemsTable, roleDisplay, fonts, Element.ALIGN_RIGHT, striped);
                    AddBodyCell(itemsTable, $"{item.EstimatedHours:0.#}", fonts, Element.ALIGN_CENTER, striped);
                    AddBodyCell(itemsTable, CurrencyHelper.FormatIls(item.Price), fonts, Element.ALIGN_LEFT, striped);
                    idx++;
                }
            }
            else
            {
                AddBodyCell(itemsTable, "1", fonts, Element.ALIGN_CENTER, false);
                AddBodyCell(itemsTable, contract.Title, fonts, Element.ALIGN_RIGHT, false);
                AddBodyCell(itemsTable, BiText(language, "مشروع متكامل", "פרויקט מלא", "مشروع متكامل / פרויקט מלא"), fonts, Element.ALIGN_RIGHT, false);
                AddBodyCell(itemsTable, "-", fonts, Element.ALIGN_CENTER, false);
                AddBodyCell(itemsTable, CurrencyHelper.FormatIls(contract.TotalAmount), fonts, Element.ALIGN_LEFT, false);
            }
            doc.Add(itemsTable);

            // ملخص الضريبة والإجمالي
            AddSpacer(doc, 7f);
            EnsureVerticalSpace(doc, writer, 95f);
            var finSum = CreateRtlTable(2, [65f, 35f], keepTogether: true);
            AddKvCell(finSum,
                BiText(language, "الصافي قبل ضريبة القيمة المضافة:", "סכום נטו לפני מע״מ:", "الصافي قبل الضريبة / לפני מע״מ:"),
                CurrencyHelper.FormatIls(vat.NetAmount, includeDecimals: true),
                fonts);
            AddKvCell(finSum,
                BiText(language, $"ضريبة القيمة المضافة ({agency.VatRatePercent:0.##}%):", $"מע״מ ({agency.VatRatePercent:0.##}%):", $"الضريبة / מע״מ ({agency.VatRatePercent:0.##}%):"),
                CurrencyHelper.FormatIls(vat.VatAmount, includeDecimals: true),
                fonts);
            AddHeaderCell(finSum,
                BiText(language, "الإجمالي النهائي للعقد (شامل الضريبة):", "סה״כ לתשלום על פי ההסכם (כולל מע״מ):", "الإجمالي النهائي  |  סה״כ כולל מע״מ:"),
                fonts,
                NavyDark);
            AddHeaderCell(finSum, CurrencyHelper.FormatIls(contract.TotalAmount, includeDecimals: true), fonts, NavyPrimary);

            if (confirmedPaid > 0m)
            {
                AddKvCell(finSum, BiText(language, "المدفوع المؤكد حتى الآن:", "שולם ואושר עד כה:", "المدفوع / שולם:"),
                    CurrencyHelper.FormatIls(confirmedPaid, includeDecimals: true), fonts);
                AddKvCell(finSum, BiText(language, "الرصيد المتبقي للتحصيل:", "יתרה לתשלום:", "المتبقي / יתרה:"),
                    CurrencyHelper.FormatIls(remainingEst, includeDecimals: true), fonts);
            }
            doc.Add(finSum);

            // البنود القانونية القياسية
            EnsureVerticalSpace(doc, writer, 145f);
            AddSectionTitle(doc, BiText(language,
                "رابعاً: الشروط والأحكام القانونية والتنفيذية",
                "ד. תנאים משפטיים וביצועיים מחייבים",
                "رابعاً: الشروط والأحكام القانونية  |  ד. תנאים משפטיים מחייבים"), fonts);

            RenderContractLegalArticles(doc, writer, contract, language, fonts);

            // قسم التواقيع والأختام الرسمية (لا ينقسم أبداً بين صفحتين)
            EnsureVerticalSpace(doc, writer, 140f);
            AddContractSignaturesSection(doc, agency, agencyName, programName, contract, language, fonts);
        });
    }

    public byte[] GenerateClientStatementPdf(AgencyDocumentInfo agency, Client client)
    {
        ArgumentNullException.ThrowIfNull(client);
        agency ??= new AgencyDocumentInfo();

        return RenderDocument(agency, DocumentLanguage.Arabic, (doc, writer, fonts) =>
        {
            AddExecutiveHeader(doc, agency, "كشف حساب مالي للعميل", $"STMT-{DateTime.Now:yyyyMMdd}", DocumentLanguage.Arabic, fonts);

            var clientContracts = client.Contracts ?? [];
            var ledger = FinancialLedgerService.Compute([client], clientContracts, client.Payments ?? []);
            var clientSum = ledger.GetClient(client.Id);

            var summaryTable = CreateRtlTable(2, keepTogether: true);
            AddKvCell(summaryTable, "العميل:", client.FullName, fonts);
            AddKvCell(summaryTable, "الشركة:", string.IsNullOrWhiteSpace(client.CompanyName) ? "-" : client.CompanyName, fonts);
            AddKvCell(summaryTable, "إجمالي العقود السارية:", CurrencyHelper.FormatIls(clientSum.TotalAgreedDeals), fonts);
            AddKvCell(summaryTable, "إجمالي المدفوع المؤكد:", CurrencyHelper.FormatIls(clientSum.TotalPaid), fonts);
            AddKvCell(summaryTable, clientSum.AdvanceCredit > 0m ? "رصيد دائن / فائض:" : "الرصيد المتبقي:",
                CurrencyHelper.FormatIls(clientSum.AdvanceCredit > 0m ? clientSum.AdvanceCredit : clientSum.OutstandingDebt), fonts);
            AddKvCell(summaryTable, "رقم الهاتف:", client.Phone, fonts);
            doc.Add(summaryTable);

            EnsureVerticalSpace(doc, writer, 95f);
            AddSectionTitle(doc, $"العقود المرتبطة ({clientContracts.Count})", fonts);
            var cTable = CreateRtlTable(4, [40f, 20f, 20f, 20f], headerRows: 1);
            AddHeaderCell(cTable, "المشروع", fonts);
            AddHeaderCell(cTable, "الإجمالي", fonts);
            AddHeaderCell(cTable, "المدفوع", fonts);
            AddHeaderCell(cTable, "المتبقي", fonts);
            int ci = 0;
            foreach (var c in clientContracts)
            {
                var cEntry = ledger.GetContract(c.Id);
                var statusNote = c.Status == ContractStatus.Cancelled ? " [ملغي]" : "";
                bool striped = (++ci % 2 == 0);
                AddBodyCell(cTable, $"{c.ContractNumber} - {c.Title}{statusNote}", fonts, Element.ALIGN_RIGHT, striped);
                AddBodyCell(cTable, CurrencyHelper.FormatIls(cEntry.AgreedAmount), fonts, Element.ALIGN_LEFT, striped);
                AddBodyCell(cTable, CurrencyHelper.FormatIls(cEntry.EffectivePaid), fonts, Element.ALIGN_LEFT, striped);
                AddBodyCell(cTable, CurrencyHelper.FormatIls(cEntry.RemainingBalance), fonts, Element.ALIGN_LEFT, striped);
            }
            if (clientContracts.Count == 0)
            {
                AddBodyCell(cTable, "لا توجد عقود", fonts);
                AddBodyCell(cTable, "-", fonts);
                AddBodyCell(cTable, "-", fonts);
                AddBodyCell(cTable, "-", fonts);
            }
            doc.Add(cTable);

            var confirmedPays = (client.Payments ?? []).Where(p => p.IsConfirmed).OrderByDescending(x => x.PaymentDate).ToList();
            EnsureVerticalSpace(doc, writer, 95f);
            AddSectionTitle(doc, $"الدفعات المستلمة المؤكدة ({confirmedPays.Count})", fonts);
            var pTable = CreateRtlTable(4, [20f, 25f, 25f, 30f], headerRows: 1);
            AddHeaderCell(pTable, "التاريخ", fonts);
            AddHeaderCell(pTable, "المبلغ", fonts);
            AddHeaderCell(pTable, "الطريقة", fonts);
            AddHeaderCell(pTable, "المرجع / البيان", fonts);
            int pi = 0;
            foreach (var p in confirmedPays)
            {
                bool striped = (++pi % 2 == 0);
                AddBodyCell(pTable, p.PaymentDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture), fonts, Element.ALIGN_RIGHT, striped);
                AddBodyCell(pTable, CurrencyHelper.FormatIls(p.Amount), fonts, Element.ALIGN_LEFT, striped);
                AddBodyCell(pTable, p.Method.ToArabic(), fonts, Element.ALIGN_RIGHT, striped);
                AddBodyCell(pTable, string.IsNullOrWhiteSpace(p.Notes) ? p.ReferenceNumber : p.Notes, fonts, Element.ALIGN_RIGHT, striped);
            }
            if (confirmedPays.Count == 0)
            {
                AddBodyCell(pTable, "لا توجد دفعات", fonts);
                AddBodyCell(pTable, "-", fonts);
                AddBodyCell(pTable, "-", fonts);
                AddBodyCell(pTable, "-", fonts);
            }
            doc.Add(pTable);
        });
    }

    public byte[] GenerateMonthlyClientDigestPdf(
        AgencyDocumentInfo agency,
        Client client,
        int year,
        int month,
        IEnumerable<TaskItem> completedTasks,
        IEnumerable<PaymentRecord> monthPayments)
    {
        ArgumentNullException.ThrowIfNull(client);
        agency ??= new AgencyDocumentInfo();
        var taskList = completedTasks?.OrderByDescending(t => t.CompletedAt ?? t.Deadline).ToList() ?? [];
        var payList = monthPayments?
            .Where(p => p.IsConfirmed && p.Amount > 0m && p.PaymentDate.Year == year && p.PaymentDate.Month == month)
            .OrderByDescending(p => p.PaymentDate)
            .ToList() ?? [];
        var clientLedger = FinancialLedgerService.Compute(
            [client],
            client.Contracts ?? [],
            client.Payments ?? []).GetClient(client.Id);
        var periodLabel = $"{year:0000}/{month:00}";

        return RenderDocument(agency, DocumentLanguage.Arabic, (doc, writer, fonts) =>
        {
            AddExecutiveHeader(doc, agency, $"التقرير الشهري التنفيذي للعميل ({periodLabel})", $"DIGEST-{year:0000}{month:00}", DocumentLanguage.Arabic, fonts);

            var summaryTable = CreateRtlTable(2, keepTogether: true);
            AddKvCell(summaryTable, "العميل:", client.FullName, fonts);
            AddKvCell(summaryTable, "الشركة:", string.IsNullOrWhiteSpace(client.CompanyName) ? "-" : client.CompanyName, fonts);
            AddKvCell(summaryTable, "فترة التقرير:", periodLabel, fonts);
            AddKvCell(summaryTable, "مخرجات منجزة:", $"{taskList.Count} مهام", fonts);
            AddKvCell(summaryTable, "مدفوعات الشهر المؤكدة:", CurrencyHelper.FormatIls(payList.Sum(p => p.Amount)), fonts);
            AddKvCell(
                summaryTable,
                clientLedger.AdvanceCredit > 0m ? "رصيد دائن للعميل:" : "الرصيد التعاقدي المتبقي:",
                CurrencyHelper.FormatIls(clientLedger.AdvanceCredit > 0m ? clientLedger.AdvanceCredit : clientLedger.OutstandingDebt),
                fonts);
            doc.Add(summaryTable);

            EnsureVerticalSpace(doc, writer, 95f);
            AddSectionTitle(doc, $"المخرجات والإنجازات خلال الشهر ({taskList.Count})", fonts);
            var tTable = CreateRtlTable(3, [50f, 25f, 25f], headerRows: 1);
            AddHeaderCell(tTable, "المهمة / المخرج", fonts);
            AddHeaderCell(tTable, "الحالة والإنجاز", fonts);
            AddHeaderCell(tTable, "الساعات / الملاحظات", fonts);
            int ti = 0;
            foreach (var t in taskList)
            {
                bool striped = (++ti % 2 == 0);
                AddBodyCell(tTable, t.Title, fonts, Element.ALIGN_RIGHT, striped);
                AddBodyCell(tTable, $"{t.Status.ToArabic()} ({t.ProgressPercentage}%)", fonts, Element.ALIGN_RIGHT, striped);
                AddBodyCell(tTable, string.IsNullOrWhiteSpace(t.DeliverableLinkOrNotes) ? $"{t.ActualHoursSpent:0.#} ساعة" : t.DeliverableLinkOrNotes, fonts, Element.ALIGN_RIGHT, striped);
            }
            if (taskList.Count == 0)
            {
                AddBodyCell(tTable, "لا توجد مخرجات مسجلة لهذا الشهر", fonts);
                AddBodyCell(tTable, "-", fonts);
                AddBodyCell(tTable, "-", fonts);
            }
            doc.Add(tTable);

            EnsureVerticalSpace(doc, writer, 95f);
            AddSectionTitle(doc, $"الدفعات المستلمة خلال {periodLabel} ({payList.Count})", fonts);
            var pTable = CreateRtlTable(3, [25f, 35f, 40f], headerRows: 1);
            AddHeaderCell(pTable, "التاريخ", fonts);
            AddHeaderCell(pTable, "المبلغ", fonts);
            AddHeaderCell(pTable, "البيان / الطريقة", fonts);
            int pi = 0;
            foreach (var p in payList)
            {
                bool striped = (++pi % 2 == 0);
                AddBodyCell(pTable, p.PaymentDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture), fonts, Element.ALIGN_RIGHT, striped);
                AddBodyCell(pTable, CurrencyHelper.FormatIls(p.Amount), fonts, Element.ALIGN_LEFT, striped);
                AddBodyCell(pTable, string.IsNullOrWhiteSpace(p.Notes) ? p.Method.ToArabic() : p.Notes, fonts, Element.ALIGN_RIGHT, striped);
            }
            if (payList.Count == 0)
            {
                AddBodyCell(pTable, "لا توجد دفعات خلال هذا الشهر", fonts);
                AddBodyCell(pTable, "-", fonts);
                AddBodyCell(pTable, "-", fonts);
            }
            doc.Add(pTable);
        });
    }

    public byte[] GenerateQuoteProposalPdf(
        AgencyDocumentInfo agency,
        string clientOrCompanyName,
        string projectTitle,
        IReadOnlyList<(string Title, decimal Amount)> items,
        int validityDays = 14,
        string? notes = null)
    {
        agency ??= new AgencyDocumentInfo();
        var itemList = items?.Where(i => !string.IsNullOrWhiteSpace(i.Title)).ToList() ?? [];
        var total = itemList.Sum(i => Math.Max(0m, i.Amount));
        var vat = CalculateVatBreakdown(total, agency.VatRatePercent);
        var quoteNo = $"QTE-{DateTime.Now:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";

        return RenderDocument(agency, DocumentLanguage.Arabic, (doc, writer, fonts) =>
        {
            AddExecutiveHeader(doc, agency, "عرض سعر احترافي ومقترح مشروع", quoteNo, DocumentLanguage.Arabic, fonts);

            var meta = CreateRtlTable(2, keepTogether: true);
            AddKvCell(meta, "العميل / الجهة:", string.IsNullOrWhiteSpace(clientOrCompanyName) ? "عميل محتمل" : clientOrCompanyName, fonts);
            AddKvCell(meta, "عنوان المشروع:", string.IsNullOrWhiteSpace(projectTitle) ? "باقة خدمات رقمية" : projectTitle, fonts);
            AddKvCell(meta, "تاريخ الإصدار:", DateTime.Now.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture), fonts);
            AddKvCell(meta, "صلاحية العرض:", $"{Math.Max(1, validityDays)} يوماً من تاريخه", fonts);
            doc.Add(meta);

            AddSpacer(doc, 8f);
            EnsureVerticalSpace(doc, writer, 95f);
            AddSectionTitle(doc, "بنود العرض والتكلفة التفصيلية:", fonts);

            var t = CreateRtlTable(3, [15f, 55f, 30f], headerRows: 1);
            AddHeaderCell(t, "#", fonts);
            AddHeaderCell(t, "البند / الخدمة المقترحة", fonts);
            AddHeaderCell(t, "التكلفة", fonts);

            int idx = 1;
            foreach (var it in itemList)
            {
                bool striped = idx % 2 == 0;
                AddBodyCell(t, idx++.ToString(CultureInfo.InvariantCulture), fonts, Element.ALIGN_CENTER, striped);
                AddBodyCell(t, it.Title, fonts, Element.ALIGN_RIGHT, striped);
                AddBodyCell(t, CurrencyHelper.FormatIls(Math.Max(0m, it.Amount)), fonts, Element.ALIGN_LEFT, striped);
            }
            if (itemList.Count == 0)
            {
                AddBodyCell(t, "1", fonts, Element.ALIGN_CENTER);
                AddBodyCell(t, projectTitle, fonts);
                AddBodyCell(t, CurrencyHelper.FormatIls(total), fonts, Element.ALIGN_LEFT);
            }
            doc.Add(t);

            AddSpacer(doc, 7f);
            EnsureVerticalSpace(doc, writer, 85f);
            var sumTable = CreateRtlTable(2, [65f, 35f], keepTogether: true);
            AddKvCell(sumTable, "الصافي قبل الضريبة:", CurrencyHelper.FormatIls(vat.NetAmount, includeDecimals: true), fonts);
            AddKvCell(sumTable, $"ضريبة القيمة المضافة ({agency.VatRatePercent:0.##}%):", CurrencyHelper.FormatIls(vat.VatAmount, includeDecimals: true), fonts);
            AddHeaderCell(sumTable, "الإجمالي النهائي للعرض:", fonts, NavyDark);
            AddHeaderCell(sumTable, CurrencyHelper.FormatIls(total, includeDecimals: true), fonts, NavyPrimary);
            doc.Add(sumTable);

            if (!string.IsNullOrWhiteSpace(notes))
            {
                EnsureVerticalSpace(doc, writer, 80f);
                AddSectionTitle(doc, "نطاق العمل والملاحظات:", fonts);
                AddHighlightedScopeBox(doc, "تفاصيل إضافية:", notes.Trim(), fonts);
            }
        });
    }

    private sealed record PdfFonts(
        Font Title,
        Font Subtitle,
        Font Header,
        Font Body,
        Font BodyBold,
        Font SmallMuted,
        Font AccentBold,
        Font BannerTitle,
        Font BannerSub);

    private static byte[] RenderDocument(
        AgencyDocumentInfo agency,
        DocumentLanguage language,
        Action<Document, PdfWriter, PdfFonts> buildContent)
    {
        var fonts = CreateDocumentFonts();
        using var ms = new MemoryStream();
        using var doc = new Document(PageSize.A4, 32f, 32f, 24f, 54f);
        using var writer = PdfWriter.GetInstance(doc, ms);

        var appLogo = ResolveAppLogoBytes(agency);
        writer.PageEvent = new BrandDocumentPageEvent(agency, fonts, appLogo, language);

        doc.Open();
        buildContent(doc, writer, fonts);
        doc.Close();
        return ms.ToArray();
    }

    private static void EnsureVerticalSpace(Document doc, PdfWriter writer, float requiredPoints)
    {
        var available = writer.GetVerticalPosition(true) - doc.BottomMargin;
        if (available < requiredPoints)
        {
            doc.NewPage();
        }
    }

    private sealed class BrandDocumentPageEvent : PdfPageEventHelper
    {
        private readonly AgencyDocumentInfo _agency;
        private readonly PdfFonts _fonts;
        private readonly byte[]? _appMarkBytes;
        private readonly DocumentLanguage _language;
        private PdfTemplate? _totalTpl;
        private int _pageCount;

        public BrandDocumentPageEvent(AgencyDocumentInfo agency, PdfFonts fonts, byte[]? appMarkBytes, DocumentLanguage language)
        {
            _agency = agency;
            _fonts = fonts;
            _appMarkBytes = appMarkBytes;
            _language = language;
        }

        public override void OnOpenDocument(PdfWriter writer, Document document)
        {
            _totalTpl = writer.DirectContent.CreateTemplate(30f, 12f);
        }

        public override void OnEndPage(PdfWriter writer, Document document)
        {
            _pageCount++;
            var cb = writer.DirectContent;
            var cbUnder = writer.DirectContentUnder;
            var pageWidth = document.PageSize.Width;
            var pageHeight = document.PageSize.Height;

            // شريط علوي ثنائي اللون بهوية Vivid Pulse
            cb.SaveState();
            cb.SetColorFill(NavyDark);
            cb.Rectangle(0f, pageHeight - 6f, pageWidth, 6f);
            cb.Fill();
            cb.SetColorFill(GoldAccent);
            cb.Rectangle(pageWidth - 150f, pageHeight - 6f, 150f, 6f);
            cb.Fill();
            cb.RestoreState();

            // علامة مائية خفيفة لشعار البرنامج في الخلفية
            if (_appMarkBytes != null)
            {
                var wmImg = CreateSafeImage(_appMarkBytes);
                if (wmImg != null)
                {
                    wmImg.ScaleToFit(220f, 220f);
                    wmImg.SetAbsolutePosition(
                        (pageWidth - wmImg.ScaledWidth) / 2f,
                        (pageHeight - wmImg.ScaledHeight) / 2f);
                    cbUnder.SaveState();
                    cbUnder.SetGState(new PdfGState { FillOpacity = 0.055f, StrokeOpacity = 0.055f });
                    cbUnder.AddImage(wmImg);
                    cbUnder.RestoreState();
                }
            }

            // تذييل كل صفحة مع شعار البرنامج ورقم الصفحة الموحّد على نفس السطر
            var agencyName = string.IsNullOrWhiteSpace(_agency.AgencyName) ? "Vivid Pulse" : _agency.AgencyName;
            var programName = string.IsNullOrWhiteSpace(_agency.ProgramName) ? "Qutb Enterprise OS" : _agency.ProgramName;

            var footerTbl = new PdfPTable(3)
            {
                TotalWidth = pageWidth - document.LeftMargin - document.RightMargin,
                RunDirection = PdfWriter.RUN_DIRECTION_RTL
            };
            // SetWidths is visual left-to-right while RTL cells are added right-to-left (Cell 0 -> rightmost 46%)
            footerTbl.SetWidths([18f, 36f, 46f]);

            var rightFooter = new PdfPCell
            {
                Border = Rectangle.TOP_BORDER,
                BorderColorTop = GoldAccent,
                BorderWidthTop = 1.4f,
                PaddingTop = 6f,
                RunDirection = PdfWriter.RUN_DIRECTION_RTL,
                VerticalAlignment = Element.ALIGN_MIDDLE
            };
            var innerMarkTbl = CreateRtlTable(2, [12f, 88f]);
            var markImg = _appMarkBytes != null ? CreateSafeImage(_appMarkBytes) : null;
            if (markImg != null)
            {
                markImg.ScaleToFit(15f, 15f);
                innerMarkTbl.AddCell(new PdfPCell(markImg)
                {
                    Border = Rectangle.NO_BORDER,
                    VerticalAlignment = Element.ALIGN_MIDDLE,
                    PaddingTop = 1f
                });
            }
            else
            {
                innerMarkTbl.AddCell(new PdfPCell(new Phrase("VP", _fonts.SmallMuted)) { Border = Rectangle.NO_BORDER });
            }
            innerMarkTbl.AddCell(new PdfPCell(new Phrase($"{agencyName} • {programName}", _fonts.SmallMuted))
            {
                Border = Rectangle.NO_BORDER,
                RunDirection = PdfWriter.RUN_DIRECTION_LTR,
                HorizontalAlignment = Element.ALIGN_RIGHT,
                VerticalAlignment = Element.ALIGN_MIDDLE
            });
            rightFooter.AddElement(innerMarkTbl);

            var centerText = string.IsNullOrWhiteSpace(_agency.AgencyPhone)
                ? $"{agencyName} — مستند إلكتروني رسمي"
                : $"{_agency.AgencyPhone}  •  {_agency.AgencyAddress}";
            var centerFooter = new PdfPCell(new Phrase(centerText, _fonts.SmallMuted))
            {
                Border = Rectangle.TOP_BORDER,
                BorderColorTop = BorderLight,
                BorderWidthTop = 0.8f,
                PaddingTop = 7f,
                HorizontalAlignment = Element.ALIGN_CENTER,
                VerticalAlignment = Element.ALIGN_MIDDLE,
                RunDirection = PdfWriter.RUN_DIRECTION_RTL
            };

            var pageLabel = _language switch
            {
                DocumentLanguage.Hebrew => "עמוד",
                DocumentLanguage.BilingualArHe => "صفحة / עמ׳",
                _ => "صفحة"
            };
            var leftFooter = new PdfPCell(new Phrase($"{pageLabel} {writer.PageNumber} /    ", _fonts.SmallMuted))
            {
                Border = Rectangle.TOP_BORDER,
                BorderColorTop = BorderLight,
                BorderWidthTop = 0.8f,
                PaddingTop = 7f,
                PaddingLeft = 18f,
                HorizontalAlignment = Element.ALIGN_LEFT,
                VerticalAlignment = Element.ALIGN_MIDDLE,
                RunDirection = PdfWriter.RUN_DIRECTION_RTL
            };

            footerTbl.AddCell(rightFooter);
            footerTbl.AddCell(centerFooter);
            footerTbl.AddCell(leftFooter);
            var footerTopY = document.BottomMargin - 10f;
            footerTbl.WriteSelectedRows(0, -1, document.LeftMargin, footerTopY, cb);

            if (_totalTpl != null)
            {
                cb.AddTemplate(_totalTpl, 1f, 0f, 0f, 1f, document.LeftMargin + 2f, footerTopY - 19f);
            }
        }

        public override void OnCloseDocument(PdfWriter writer, Document document)
        {
            if (_totalTpl == null) return;
            ColumnText.ShowTextAligned(
                _totalTpl,
                Element.ALIGN_LEFT,
                new Phrase($"{Math.Max(1, _pageCount)}", _fonts.SmallMuted),
                0f,
                2f,
                0f);
        }
    }

    private static PdfFonts CreateDocumentFonts()
    {
        var (regularPath, boldPath) = FindUnicodeFontPair();
        BaseFont bfReg = regularPath != null
            ? BaseFont.CreateFont(regularPath, BaseFont.IDENTITY_H, BaseFont.EMBEDDED)
            : BaseFont.CreateFont(BaseFont.HELVETICA, BaseFont.CP1252, BaseFont.NOT_EMBEDDED);

        BaseFont bfBold = bfReg;
        if (boldPath != null)
        {
            try
            {
                bfBold = BaseFont.CreateFont(boldPath, BaseFont.IDENTITY_H, BaseFont.EMBEDDED);
            }
            catch
            {
                bfBold = bfReg;
            }
        }

        int boldStyle = ReferenceEquals(bfBold, bfReg) ? Font.BOLD : Font.NORMAL;

        return new PdfFonts(
            new Font(bfBold, 15.5f, boldStyle, NavyDark),
            new Font(bfReg, 9.5f, Font.NORMAL, MutedInk),
            new Font(bfBold, 9.8f, boldStyle, BaseColor.WHITE),
            new Font(bfReg, 9.6f, Font.NORMAL, SlateInk),
            new Font(bfBold, 9.8f, boldStyle, SlateInk),
            new Font(bfReg, 8.2f, Font.NORMAL, MutedInk),
            new Font(bfBold, 11.2f, boldStyle, NavyPrimary),
            new Font(bfBold, 14f, boldStyle, BaseColor.WHITE),
            new Font(bfReg, 9.2f, Font.NORMAL, GoldAccent));
    }

    private static (string? Regular, string? Bold) FindUnicodeFontPair()
    {
        var fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        string[] regularCandidates =
        [
            Path.Combine(fontsDir, "tahoma.ttf"),
            Path.Combine(fontsDir, "arial.ttf"),
            @"C:\Windows\Fonts\tahoma.ttf",
            @"C:\Windows\Fonts\arial.ttf",
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
            "/usr/share/fonts/truetype/noto/NotoNaskhArabic-Regular.ttf",
            "/usr/share/fonts/truetype/freefont/FreeSans.ttf"
        ];
        string[] boldCandidates =
        [
            Path.Combine(fontsDir, "tahomabd.ttf"),
            Path.Combine(fontsDir, "arialbd.ttf"),
            @"C:\Windows\Fonts\tahomabd.ttf",
            @"C:\Windows\Fonts\arialbd.ttf",
            "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf",
            "/usr/share/fonts/truetype/freefont/FreeSansBold.ttf"
        ];
        return (regularCandidates.FirstOrDefault(File.Exists), boldCandidates.FirstOrDefault(File.Exists));
    }

    private static byte[]? LoadEmbeddedAsset(string resourceName)
    {
        try
        {
            var asm = typeof(PdfReportService).Assembly;
            using var stream = asm.GetManifestResourceStream(resourceName);
            if (stream == null) return null;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? ResolvePlatformLogoBytes(AgencyDocumentInfo agency) =>
        agency.PlatformLogoBytes is { Length: > 0 } ? agency.PlatformLogoBytes : EmbeddedPlatformLogo.Value;

    private static byte[]? ResolveAppLogoBytes(AgencyDocumentInfo agency) =>
        agency.AppLogoBytes is { Length: > 0 } ? agency.AppLogoBytes : EmbeddedAppLogo.Value;

    private static Image? CreateSafeImage(byte[]? bytes)
    {
        if (bytes == null || bytes.Length == 0) return null;
        try
        {
            return Image.GetInstance(bytes);
        }
        catch
        {
            return null;
        }
    }

    public static byte[]? GetEmbeddedPlatformLogoBytes() => EmbeddedPlatformLogo.Value;
    public static byte[]? GetEmbeddedAppLogoBytes() => EmbeddedAppLogo.Value;

    private static PdfPTable CreateRtlTable(int columns, float[]? widths = null, bool keepTogether = false, int headerRows = 0)
    {
        var table = new PdfPTable(columns)
        {
            WidthPercentage = 100f,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL,
            SplitRows = false,
            SplitLate = true,
            KeepTogether = keepTogether,
            HeaderRows = headerRows
        };
        if (widths != null && widths.Length == columns)
        {
            // iTextSharp SetWidths maps left-to-right while RUN_DIRECTION_RTL places Cell 0 in the rightmost column.
            // Reversing aligns widths[i] directly with the i-th added RTL cell (no more inverted skinny columns!).
            table.SetWidths(widths.Reverse().ToArray());
        }
        return table;
    }

    private static void AddExecutiveHeader(
        Document doc,
        AgencyDocumentInfo agency,
        string docTitle,
        string refCode,
        DocumentLanguage language,
        PdfFonts fonts)
    {
        var agencyName = string.IsNullOrWhiteSpace(agency.AgencyName) ? "Vivid Pulse" : agency.AgencyName;
        var slogan = string.IsNullOrWhiteSpace(agency.AgencySlogan) ? "Brand. Strategy. Digital." : agency.AgencySlogan;
        var programName = string.IsNullOrWhiteSpace(agency.ProgramName) ? "Qutb Enterprise OS" : agency.ProgramName;

        var headTable = CreateRtlTable(2, [58f, 42f], keepTogether: true);

        // الخلية اليمنى: شعار Vivid Pulse الرسمي بحجم واضح وعالي الدقة + بيانات التواصل الرسمية
        var rightCell = new PdfPCell
        {
            Border = Rectangle.BOTTOM_BORDER,
            BorderColorBottom = GoldAccent,
            BorderWidthBottom = 2f,
            BackgroundColor = BaseColor.WHITE,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL,
            VerticalAlignment = Element.ALIGN_MIDDLE,
            PaddingTop = 2f,
            PaddingBottom = 8f,
            PaddingLeft = 10f,
            PaddingRight = 4f
        };

        var platformImg = CreateSafeImage(ResolvePlatformLogoBytes(agency));
        if (platformImg != null)
        {
            platformImg.ScaleToFit(135f, 66f);
            platformImg.Alignment = Element.ALIGN_RIGHT;
            rightCell.AddElement(platformImg);
            rightCell.AddElement(new Paragraph($"{agencyName}  —  {slogan}", fonts.BodyBold) { SpacingBefore = 3f });
        }
        else
        {
            rightCell.AddElement(new Paragraph($"{agencyName}  —  {slogan}", fonts.Title));
        }

        if (!string.IsNullOrWhiteSpace(agency.AgencyTaxNumber) || !string.IsNullOrWhiteSpace(agency.AgencyPhone))
        {
            var taxLbl = language == DocumentLanguage.Hebrew ? "ח.פ / ע.מ:" : "الرقم الضريبي:";
            var phoneLbl = language == DocumentLanguage.Hebrew ? "טלפון:" : "هاتف:";
            rightCell.AddElement(new Paragraph(
                $"{taxLbl} {agency.AgencyTaxNumber}  •  {phoneLbl} {agency.AgencyPhone}",
                fonts.SmallMuted) { SpacingBefore = 2f });
        }
        if (!string.IsNullOrWhiteSpace(agency.AgencyAddress))
        {
            rightCell.AddElement(new Paragraph(agency.AgencyAddress, fonts.SmallMuted));
        }

        // الخلية اليسرى: بطاقة التوثيق الرسمية مع شعار العلامة الواضح
        var leftCell = new PdfPCell
        {
            Border = Rectangle.BOX,
            BorderColor = BorderLight,
            BorderColorTop = GoldAccent,
            BorderWidthTop = 2.8f,
            BackgroundColor = SurfaceSoft,
            Padding = 9f,
            VerticalAlignment = Element.ALIGN_MIDDLE,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        };

        var badgeHead = CreateRtlTable(2, [18f, 82f]);
        var appImg = CreateSafeImage(ResolveAppLogoBytes(agency));
        if (appImg != null)
        {
            appImg.ScaleToFit(24f, 24f);
            badgeHead.AddCell(new PdfPCell(appImg)
            {
                Border = Rectangle.NO_BORDER,
                VerticalAlignment = Element.ALIGN_MIDDLE,
                PaddingLeft = 4f
            });
        }
        else
        {
            badgeHead.AddCell(new PdfPCell(new Phrase("VP", fonts.AccentBold)) { Border = Rectangle.NO_BORDER });
        }
        badgeHead.AddCell(new PdfPCell(new Phrase(programName, new Font(fonts.BodyBold.BaseFont, 8.8f, fonts.BodyBold.Style, SlateInk)))
        {
            Border = Rectangle.NO_BORDER,
            RunDirection = PdfWriter.RUN_DIRECTION_LTR,
            HorizontalAlignment = Element.ALIGN_RIGHT,
            VerticalAlignment = Element.ALIGN_MIDDLE
        });
        leftCell.AddElement(badgeHead);

        leftCell.AddElement(new Paragraph(docTitle, fonts.AccentBold) { SpacingBefore = 4f, SpacingAfter = 3f });
        var refLbl = language == DocumentLanguage.Hebrew ? "מספר אסמכתא:" : "رقم المرجع:";
        var dateLbl = language == DocumentLanguage.Hebrew ? "תאריך הפקה:" : "تاريخ الإصدار:";
        var langLbl = language switch
        {
            DocumentLanguage.Hebrew => "שפה: עברית (HE)",
            DocumentLanguage.BilingualArHe => "اللغة / שפה: عربي + עברית",
            _ => "اللغة: العربية (AR)"
        };

        leftCell.AddElement(new Paragraph($"{refLbl} {refCode}", fonts.Body));
        leftCell.AddElement(new Paragraph($"{dateLbl} {DateTime.Now:yyyy/MM/dd HH:mm}", fonts.SmallMuted));
        leftCell.AddElement(new Paragraph(langLbl, fonts.SmallMuted));

        headTable.AddCell(rightCell);
        headTable.AddCell(leftCell);
        doc.Add(headTable);
        AddSpacer(doc, 7f);
    }

    private static void AddContractHeroBanner(Document doc, Contract contract, DocumentLanguage language, PdfFonts fonts)
    {
        var banner = CreateRtlTable(1);
        var mainTitle = language switch
        {
            DocumentLanguage.Hebrew => $"הסכם התקשרות ומתן שירותים — {contract.Title}",
            DocumentLanguage.BilingualArHe => $"عقد تقديم خدمات واتفاقية عمل: {contract.Title}  |  הסכם למתן שירותים",
            _ => $"اتفاقية وعقد تنفيذ مشروع: {contract.Title}"
        };
        var subLine = language switch
        {
            DocumentLanguage.Hebrew => $"מס׳ חוזה: {contract.ContractNumber}  •  תקף ומחייב משפטית בין הצדדים",
            DocumentLanguage.BilingualArHe => $"رقم العقد / מס׳ חוזה: {contract.ContractNumber}  •  وثيقة تعاقدية قياسية معتمدة / מסמך התקשרות רשמי",
            _ => $"رقم العقد المرجعي: {contract.ContractNumber}  •  وثيقة تعاقدية قياسية ملزمة للطرفين"
        };

        var cell = new PdfPCell
        {
            BackgroundColor = NavyDark,
            Border = Rectangle.BOTTOM_BORDER,
            BorderColorBottom = GoldAccent,
            BorderWidthBottom = 3f,
            PaddingTop = 10f,
            PaddingBottom = 10f,
            PaddingLeft = 14f,
            PaddingRight = 14f,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        };
        cell.AddElement(new Paragraph(mainTitle, fonts.BannerTitle));
        cell.AddElement(new Paragraph(subLine, fonts.BannerSub) { SpacingBefore = 3f });
        banner.AddCell(cell);
        doc.Add(banner);
        AddSpacer(doc, 8f);
    }

    private static void AddPartyCardCell(
        PdfPTable table,
        string headerTitle,
        IReadOnlyList<(string Label, string Value)> rows,
        BaseColor accentBorder,
        PdfFonts fonts)
    {
        var cell = new PdfPCell
        {
            Border = Rectangle.BOX,
            BorderColor = BorderLight,
            BorderColorTop = accentBorder,
            BorderWidthTop = 2.4f,
            BackgroundColor = SurfaceSoft,
            Padding = 9f,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        };
        cell.AddElement(new Paragraph(headerTitle, new Font(fonts.BodyBold.BaseFont, 10.5f, fonts.BodyBold.Style, accentBorder))
        {
            SpacingAfter = 5f
        });
        foreach (var (lbl, val) in rows)
        {
            var lineTbl = CreateRtlTable(2, [36f, 64f]);
            lineTbl.AddCell(new PdfPCell(new Phrase(lbl, fonts.SmallMuted))
            {
                Border = Rectangle.NO_BORDER,
                PaddingBottom = 2f,
                RunDirection = PdfWriter.RUN_DIRECTION_RTL
            });
            lineTbl.AddCell(new PdfPCell(new Phrase(string.IsNullOrWhiteSpace(val) ? "-" : val, fonts.Body))
            {
                Border = Rectangle.NO_BORDER,
                PaddingBottom = 2f,
                RunDirection = PdfWriter.RUN_DIRECTION_RTL
            });
            cell.AddElement(lineTbl);
        }
        table.AddCell(cell);
    }

    private static void AddKpiCard(PdfPTable table, string label, string value, BaseColor accent, PdfFonts fonts)
    {
        var cell = new PdfPCell
        {
            Border = Rectangle.BOX,
            BorderColor = BorderLight,
            BorderColorTop = accent,
            BorderWidthTop = 2.2f,
            BackgroundColor = SurfaceTint,
            PaddingTop = 7f,
            PaddingBottom = 7f,
            PaddingLeft = 6f,
            PaddingRight = 6f,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        };
        cell.AddElement(new Paragraph(label, fonts.SmallMuted) { Alignment = Element.ALIGN_CENTER });
        cell.AddElement(new Paragraph(value, new Font(fonts.BodyBold.BaseFont, 10.5f, fonts.BodyBold.Style, NavyDark))
        {
            Alignment = Element.ALIGN_CENTER,
            SpacingBefore = 3f
        });
        table.AddCell(cell);
    }

    private static void AddBilingualClauseRow(Document doc, string arabicText, string hebrewText, PdfFonts fonts)
    {
        var tbl = CreateRtlTable(2, [50f, 50f], keepTogether: true);
        tbl.AddCell(new PdfPCell(new Phrase(arabicText, fonts.Body))
        {
            Border = Rectangle.BOX,
            BorderColor = BorderLight,
            BackgroundColor = BaseColor.WHITE,
            Padding = 8f,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        });
        tbl.AddCell(new PdfPCell(new Phrase(hebrewText, fonts.Body))
        {
            Border = Rectangle.BOX,
            BorderColor = BorderLight,
            BackgroundColor = SurfaceSoft,
            Padding = 8f,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        });
        doc.Add(tbl);
    }

    private static void AddHighlightedScopeBox(Document doc, string heading, string content, PdfFonts fonts)
    {
        var tbl = CreateRtlTable(1, keepTogether: true);
        var cell = new PdfPCell
        {
            BackgroundColor = GoldSoft,
            Border = Rectangle.BOX,
            BorderColor = new BaseColor(253, 230, 138),
            BorderColorRight = GoldAccent,
            BorderWidthRight = 3f,
            Padding = 9f,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        };
        cell.AddElement(new Paragraph(heading, fonts.BodyBold) { SpacingAfter = 3f });
        cell.AddElement(new Paragraph(content, fonts.Body));
        tbl.AddCell(cell);
        doc.Add(tbl);
    }

    private static void RenderContractLegalArticles(Document doc, PdfWriter writer, Contract contract, DocumentLanguage language, PdfFonts fonts)
    {
        var specialTerms = contract.TermsAndConditions?.Trim();

        (string Ar, string He)[] articles =
        [
            (
                "1. نطاق التنفيذ والتعديلات: يلتزم الطرف الأول بتسليم كافة البنود والمخرجات المحددة في هذا العقد بالجودة المهنية المعتمدة، ويشمل ذلك جولات المراجعة المتفق عليها لكل مرحلة قبل الاعتماد النهائي.",
                "1. היקף הביצוע והתיקונים: צד א׳ מתחייב לספק את מלוא התוצרים המפורטים בהסכם זה ברמה מקצועית גבוהה, כולל סבבי התיקונים המוסכמים לכל שלב עד לאישור הסופי."
            ),
            (
                "2. الالتزامات المالية والضرائب: تُسدد الدفعات وفق المراحل أو الجدول الزمني المتفق عليه، وتصدر سندات وفواتير ضريبية رسمية عن كل دفعة مؤكدة وفق الأنظمة المعمول بها.",
                "2. תנאי תשלום וחשבוניות: התמורה תשולם בהתאם לאבני הדרך או ללוח התשלומים המוסכם, ובגינה יונפקו חשבוניות מס / קבלות כדין עבור כל תשלום מאושר."
            ),
            (
                "3. الملكية الفكرية والسرية التامة: يلتزم الطرفان بالحفاظ على سرية كافة البيانات والملفات والأسرار التجارية، وتنتقل ملكية المخرجات النهائية المتفق عليها إلى الطرف الثاني بعد استيفاء كامل القيمة المالية.",
                "3. קניין רוחני וסודיות: שני הצדדים מתחייבים לשמור בסודיות מוחלטת על כל מידע עסקי וטכני. הזכויות בתוצרים הסופיים יעברו לצד ב׳ עם השלמת מלוא התמורה."
            ),
            (
                "4. الجدول الزمني والتعاون: يتعهد الطرف الثاني بتوفير المواد والبيانات والاعتمادات اللازمة بالوقت المناسب، وأي تأخير في التغذية الراجعة يمدد موعد التسليم تلقائياً بنفس المدة.",
                "4. לוחות זמנים ושיתוף פעולה: צד ב׳ מתחייב להעביר חומרים, גישות ואישורים במועד; כל עיכוב במסירת חומרים מצד הלקוח יאריך את מועד האספקה בהתאמה."
            )
        ];

        if (language == DocumentLanguage.BilingualArHe)
        {
            foreach (var (ar, he) in articles)
            {
                EnsureVerticalSpace(doc, writer, 58f);
                AddBilingualClauseRow(doc, ar, he, fonts);
            }
            if (!string.IsNullOrWhiteSpace(specialTerms))
            {
                AddSpacer(doc, 5f);
                EnsureVerticalSpace(doc, writer, 65f);
                AddHighlightedScopeBox(doc, "5. شروط وأحكام خاصة / תנאים מיוחדים:", specialTerms, fonts);
            }
        }
        else
        {
            var box = CreateRtlTable(1, keepTogether: true);
            var cell = new PdfPCell
            {
                Border = Rectangle.BOX,
                BorderColor = BorderLight,
                BackgroundColor = BaseColor.WHITE,
                Padding = 9f,
                RunDirection = PdfWriter.RUN_DIRECTION_RTL
            };
            foreach (var (ar, he) in articles)
            {
                var line = language == DocumentLanguage.Hebrew ? he : ar;
                cell.AddElement(new Paragraph(line, fonts.Body) { SpacingAfter = 4f });
            }
            if (!string.IsNullOrWhiteSpace(specialTerms))
            {
                var prefix = language == DocumentLanguage.Hebrew ? "5. תנאים והוראות מיוחדים: " : "5. شروط وأحكام خاصة إضافية: ";
                cell.AddElement(new Paragraph(prefix + specialTerms, fonts.BodyBold) { SpacingBefore = 3f });
            }
            box.AddCell(cell);
            doc.Add(box);
        }
    }

    private static void AddContractSignaturesSection(
        Document doc,
        AgencyDocumentInfo agency,
        string agencyName,
        string programName,
        Contract contract,
        DocumentLanguage language,
        PdfFonts fonts)
    {
        AddSpacer(doc, 9f);
        var sigTable = CreateRtlTable(2, [50f, 50f], keepTogether: true);

        var clientName = string.IsNullOrWhiteSpace(contract.Client?.FullName)
            ? BiText(language, "العميل المعتمد", "הלקוח המורשה", "العميل / הלקוח")
            : contract.Client!.FullName;

        // مربع توقيع الطرف الأول
        var p1Cell = new PdfPCell
        {
            Border = Rectangle.BOX,
            BorderColor = BorderLight,
            BorderColorTop = NavyPrimary,
            BorderWidthTop = 2.6f,
            BackgroundColor = SurfaceSoft,
            Padding = 10f,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        };
        p1Cell.AddElement(new Paragraph(
            BiText(language, "توقيع وختم الطرف الأول (مقدم الخدمة)", "חתימה וחותמת צד א׳ (נותן השירות)", "توقيع الطرف الأول  |  חתימת צד א׳"),
            fonts.AccentBold));
        p1Cell.AddElement(new Paragraph(agencyName, fonts.BodyBold) { SpacingBefore = 4f });

        var sealRow = CreateRtlTable(2, [24f, 76f]);
        var appImg = CreateSafeImage(ResolveAppLogoBytes(agency));
        if (appImg != null)
        {
            appImg.ScaleToFit(28f, 28f);
            sealRow.AddCell(new PdfPCell(appImg) { Border = Rectangle.NO_BORDER, PaddingTop = 4f });
        }
        else
        {
            sealRow.AddCell(new PdfPCell(new Phrase("VP", fonts.AccentBold)) { Border = Rectangle.NO_BORDER });
        }
        sealRow.AddCell(new PdfPCell(new Phrase($"{programName}\n{BiText(language, "الاسم والصفة: ___________________", "שם ותפקיד: ___________________", "الاسم / שם: ___________________")}\n{BiText(language, "التوقيع والتاريخ: ____ / ____ / 202_", "חתימה ותאריך: ____ / ____ / 202_", "التوقيع / חתימה: ____ / ____ / 202_")}", fonts.SmallMuted))
        {
            Border = Rectangle.NO_BORDER,
            PaddingTop = 4f,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        });
        p1Cell.AddElement(sealRow);

        // مربع توقيع الطرف الثاني (يعرض الختم الإلكتروني الموثق تلقائياً إذا وقّع العميل من البوابة)
        var p2Cell = new PdfPCell
        {
            Border = Rectangle.BOX,
            BorderColor = contract.IsClientSigned ? EmeraldInk : BorderLight,
            BorderColorTop = contract.IsClientSigned ? EmeraldInk : GoldDark,
            BorderWidthTop = 2.6f,
            BackgroundColor = contract.IsClientSigned ? new BaseColor(236, 253, 245) : SurfaceSoft,
            Padding = 10f,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        };
        p2Cell.AddElement(new Paragraph(
            BiText(language, "توقيع وختم الطرف الثاني (العميل)", "חתימה וחותמת צד ב׳ (הלקוח)", "توقيع الطرف الثاني  |  חתימת צד ב׳"),
            new Font(fonts.AccentBold.BaseFont, 11f, fonts.AccentBold.Style, contract.IsClientSigned ? EmeraldInk : GoldDark)));
        p2Cell.AddElement(new Paragraph(clientName, fonts.BodyBold) { SpacingBefore = 4f });

        if (contract.IsClientSigned)
        {
            var signedLocal = contract.ClientSignedAtUtc!.Value.ToLocalTime().ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture);
            var sigProof = BiText(language,
                $"✓ تم التوقيع والاعتماد إلكترونياً عبر بوابة العميل\nالموقّع: {contract.ClientSignedName}\nالتاريخ والوقت: {signedLocal}\nرمز التوثيق: {contract.ClientSignatureCode}",
                $"✓ נחתם ואושר דיגיטלית בפורטל הלקוח\nהחותם: {contract.ClientSignedName}\nתאריך ושעה: {signedLocal}\nקוד אימות: {contract.ClientSignatureCode}",
                $"✓ موقّع إلكترونياً / חתום דיגיטלית\nالموقّع / החותם: {contract.ClientSignedName}\nالتاريخ / תאריך: {signedLocal}\nكود التوثيق: {contract.ClientSignatureCode}");
            p2Cell.AddElement(new Paragraph(sigProof, new Font(fonts.BodyBold.BaseFont, 8.8f, fonts.BodyBold.Style, EmeraldInk)) { SpacingBefore = 5f });
        }
        else
        {
            p2Cell.AddElement(new Paragraph(
                BiText(language,
                    "الاسم والصفة: ___________________\nرقم الهوية / الشركة: ______________\nالتوقيع والتاريخ: ____ / ____ / 202_",
                    "שם החותם ותפקיד: _______________\nת.ז / ח.פ: ______________________\nחתימה ותאריך: ____ / ____ / 202_",
                    "الاسم / שם: ___________________\nالهوية / ח.פ: __________________\nالتوقيع / חתימה: ____ / ____ / 202_"),
                fonts.SmallMuted)
            {
                SpacingBefore = 6f
            });
        }

        sigTable.AddCell(p1Cell);
        sigTable.AddCell(p2Cell);
        doc.Add(sigTable);
    }

    private static string BiText(DocumentLanguage language, string ar, string he, string bilingual) => language switch
    {
        DocumentLanguage.Hebrew => he,
        DocumentLanguage.BilingualArHe => bilingual,
        _ => ar
    };

    private static void AddSectionTitle(Document doc, string title, PdfFonts fonts)
    {
        AddSpacer(doc, 7f);
        var tbl = CreateRtlTable(1, keepTogether: true);
        var cell = new PdfPCell(new Phrase(title, fonts.AccentBold))
        {
            Border = Rectangle.BOTTOM_BORDER,
            BorderColor = NavyPrimary,
            BorderWidthBottom = 1.6f,
            PaddingBottom = 4f,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        };
        tbl.AddCell(cell);
        doc.Add(tbl);
        AddSpacer(doc, 4f);
    }

    private static void AddRtlParagraphBlock(Document doc, Paragraph p)
    {
        var tbl = CreateRtlTable(1, keepTogether: true);
        var cell = new PdfPCell(p)
        {
            Border = Rectangle.NO_BORDER,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL,
            PaddingTop = 3f,
            PaddingBottom = 3f
        };
        tbl.AddCell(cell);
        doc.Add(tbl);
    }

    private static void AddKvCell(PdfPTable table, string key, string value, PdfFonts fonts)
    {
        var cell = new PdfPCell
        {
            BorderColor = BorderLight,
            BackgroundColor = SurfaceSoft,
            Padding = 6.5f,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        };
        cell.AddElement(new Paragraph(key, fonts.SmallMuted));
        cell.AddElement(new Paragraph(value ?? "-", fonts.BodyBold));
        table.AddCell(cell);
    }

    private static void AddHeaderCell(PdfPTable table, string text, PdfFonts fonts, BaseColor? bg = null)
    {
        var cell = new PdfPCell(new Phrase(text, fonts.Header))
        {
            BackgroundColor = bg ?? NavyDark,
            BorderColor = new BaseColor(203, 213, 225),
            Padding = 7f,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        };
        table.AddCell(cell);
    }

    private static void AddBodyCell(PdfPTable table, string text, PdfFonts fonts, int align = Element.ALIGN_RIGHT, bool striped = false)
    {
        var cell = new PdfPCell(new Phrase(text ?? "-", fonts.Body))
        {
            BorderColor = BorderLight,
            BackgroundColor = striped ? SurfaceSoft : BaseColor.WHITE,
            Padding = 6.5f,
            HorizontalAlignment = align,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        };
        table.AddCell(cell);
    }

    private static void AddSpacer(Document doc, float height)
    {
        var spacerTbl = new PdfPTable(1) { WidthPercentage = 100f };
        spacerTbl.AddCell(new PdfPCell
        {
            Border = Rectangle.NO_BORDER,
            FixedHeight = Math.Max(2f, height),
            Padding = 0f
        });
        doc.Add(spacerTbl);
    }
}
