using System.Globalization;
using System.Text;
using AgencyManager.Core.Common;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using AgencyManager.Core.Services;
using iTextSharp.text;
using iTextSharp.text.pdf;

namespace AgencyManager.Infrastructure.Services;

/// <summary>
/// محرك توليد مستندات PDF الرسمية باللغة العربية (RTL) باستخدام iTextSharp:
/// - فواتير ضريبية وسندات قبض ممهورة برقم الضريبة والضريبة المضافة (VAT)
/// - عقود مشاريع رسمية بالبنود والشروط
/// - كشوف حسابات مفصلة للعملاء
/// </summary>
public class PdfReportService
{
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

        return RenderDocument(doc =>
        {
            var fonts = CreateArabicFonts();
            AddAgencyHeader(doc, agency, "فاتورة ضريبية / سند قبض رسمي", invNo, fonts);

            var metaTable = CreateRtlTable(2);
            AddKvCell(metaTable, "اسم العميل:", payment.Client?.FullName ?? "-", fonts);
            AddKvCell(metaTable, "الشركة:", string.IsNullOrWhiteSpace(payment.Client?.CompanyName) ? "-" : payment.Client.CompanyName, fonts);
            AddKvCell(metaTable, "تاريخ الإصدار:", payment.PaymentDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture), fonts);
            AddKvCell(metaTable, "طريقة الدفع:", payment.Method.ToArabic(), fonts);
            AddKvCell(metaTable, "الرقم المرجعي:", string.IsNullOrWhiteSpace(payment.ReferenceNumber) ? "-" : payment.ReferenceNumber, fonts);
            AddKvCell(metaTable, "المشروع المرتبط:", payment.Contract?.Title ?? "دفعة عامة", fonts);
            doc.Add(metaTable);

            AddSpacer(doc, 14f);

            var itemsTable = CreateRtlTable(3, [45f, 25f, 30f]);
            AddHeaderCell(itemsTable, "البيان", fonts);
            AddHeaderCell(itemsTable, "النسبة / التفصيل", fonts);
            AddHeaderCell(itemsTable, "المبلغ", fonts);

            AddBodyCell(itemsTable, string.IsNullOrWhiteSpace(payment.Notes) ? "دفعة مالية مستلمة عن خدمات رقمية" : payment.Notes, fonts);
            AddBodyCell(itemsTable, "صافي المبلغ قبل الضريبة", fonts);
            AddBodyCell(itemsTable, CurrencyHelper.FormatIls(vat.NetAmount, includeDecimals: true), fonts, Element.ALIGN_LEFT);

            AddBodyCell(itemsTable, $"ضريبة القيمة المضافة ({agency.VatRatePercent:0.##}%)", fonts);
            AddBodyCell(itemsTable, $"شاملة حسب {agency.VatRatePercent:0.##}%", fonts);
            AddBodyCell(itemsTable, CurrencyHelper.FormatIls(vat.VatAmount, includeDecimals: true), fonts, Element.ALIGN_LEFT);

            AddHeaderCell(itemsTable, "الإجمالي المستلم (شامل الضريبة)", fonts, BaseColor.DARK_GRAY);
            AddHeaderCell(itemsTable, "مؤكد ومقيد", fonts, BaseColor.DARK_GRAY);
            AddHeaderCell(itemsTable, CurrencyHelper.FormatIls(payment.Amount, includeDecimals: true), fonts, new BaseColor(0, 113, 227));
            doc.Add(itemsTable);

            AddFooterNote(doc, agency, fonts);
        });
    }

    public byte[] GenerateContractPdf(AgencyDocumentInfo agency, Contract contract)
    {
        ArgumentNullException.ThrowIfNull(contract);
        agency ??= new AgencyDocumentInfo();

        return RenderDocument(doc =>
        {
            var fonts = CreateArabicFonts();
            AddAgencyHeader(doc, agency, "عقد تنفيذ مشروع خدمات رقمية", contract.ContractNumber, fonts);

            var infoTable = CreateRtlTable(2);
            AddKvCell(infoTable, "عنوان المشروع:", contract.Title, fonts);
            AddKvCell(infoTable, "الطرف الثاني (العميل):", $"{contract.Client?.FullName ?? "-"} {(string.IsNullOrWhiteSpace(contract.Client?.CompanyName) ? "" : $"({contract.Client.CompanyName})")}", fonts);
            AddKvCell(infoTable, "تاريخ البدء:", contract.StartDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture), fonts);
            AddKvCell(infoTable, "تاريخ التسليم المتوقع:", contract.DeliveryDeadline.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture), fonts);
            AddKvCell(infoTable, "قيمة العقد الإجمالية:", CurrencyHelper.FormatIls(contract.TotalAmount), fonts);
            AddKvCell(infoTable, "حالة العقد:", contract.Status.ToArabic(), fonts);
            doc.Add(infoTable);

            AddSectionTitle(doc, "نطاق العمل والبنود المتفق عليها", fonts);
            var scopePara = new Paragraph(string.IsNullOrWhiteSpace(contract.ProjectScope) ? "حسب مواصفات المشروع المعتمدة." : contract.ProjectScope, fonts.Body);
            AddRtlParagraphBlock(doc, scopePara);

            if (contract.Items != null && contract.Items.Count > 0)
            {
                AddSpacer(doc, 10f);
                var itemsTable = CreateRtlTable(3, [55f, 20f, 25f]);
                AddHeaderCell(itemsTable, "البند / المخرج", fonts);
                AddHeaderCell(itemsTable, "التخصص", fonts);
                AddHeaderCell(itemsTable, "القيمة", fonts);
                foreach (var item in contract.Items)
                {
                    AddBodyCell(itemsTable, item.Title, fonts);
                    AddBodyCell(itemsTable, item.TargetRole.ToArabic(), fonts);
                    AddBodyCell(itemsTable, CurrencyHelper.FormatIls(item.Price), fonts, Element.ALIGN_LEFT);
                }
                doc.Add(itemsTable);
            }

            AddSectionTitle(doc, "الشروط والأحكام العامة", fonts);
            AddRtlParagraphBlock(doc, new Paragraph(contract.TermsAndConditions ?? string.Empty, fonts.Body));
            AddFooterNote(doc, agency, fonts);
        });
    }

    public byte[] GenerateClientStatementPdf(AgencyDocumentInfo agency, Client client)
    {
        ArgumentNullException.ThrowIfNull(client);
        agency ??= new AgencyDocumentInfo();

        return RenderDocument(doc =>
        {
            var fonts = CreateArabicFonts();
            AddAgencyHeader(doc, agency, "كشف حساب مالي للعميل", $"STMT-{DateTime.Now:yyyyMMdd}", fonts);

            var clientContracts = client.Contracts ?? [];
            var ledger = FinancialLedgerService.Compute([client], clientContracts, client.Payments ?? []);
            var clientSum = ledger.GetClient(client.Id);

            var summaryTable = CreateRtlTable(2);
            AddKvCell(summaryTable, "العميل:", client.FullName, fonts);
            AddKvCell(summaryTable, "الشركة:", string.IsNullOrWhiteSpace(client.CompanyName) ? "-" : client.CompanyName, fonts);
            AddKvCell(summaryTable, "إجمالي العقود السارية:", CurrencyHelper.FormatIls(clientSum.TotalAgreedDeals), fonts);
            AddKvCell(summaryTable, "إجمالي المدفوع المؤكد:", CurrencyHelper.FormatIls(clientSum.TotalPaid), fonts);
            AddKvCell(summaryTable, clientSum.AdvanceCredit > 0m ? "رصيد دائن / فائض:" : "الرصيد المتبقي:",
                CurrencyHelper.FormatIls(clientSum.AdvanceCredit > 0m ? clientSum.AdvanceCredit : clientSum.OutstandingDebt), fonts);
            AddKvCell(summaryTable, "رقم الهاتف:", client.Phone, fonts);
            doc.Add(summaryTable);

            AddSectionTitle(doc, $"العقود المرتبطة ({clientContracts.Count})", fonts);
            var cTable = CreateRtlTable(4, [40f, 20f, 20f, 20f]);
            AddHeaderCell(cTable, "المشروع", fonts);
            AddHeaderCell(cTable, "الإجمالي", fonts);
            AddHeaderCell(cTable, "المدفوع", fonts);
            AddHeaderCell(cTable, "المتبقي", fonts);
            foreach (var c in clientContracts)
            {
                var cEntry = ledger.GetContract(c.Id);
                var statusNote = c.Status == ContractStatus.Cancelled ? " [ملغي]" : "";
                AddBodyCell(cTable, $"{c.ContractNumber} - {c.Title}{statusNote}", fonts);
                AddBodyCell(cTable, CurrencyHelper.FormatIls(cEntry.AgreedAmount), fonts);
                AddBodyCell(cTable, CurrencyHelper.FormatIls(cEntry.EffectivePaid), fonts);
                AddBodyCell(cTable, CurrencyHelper.FormatIls(cEntry.RemainingBalance), fonts);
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
            AddSectionTitle(doc, $"الدفعات المستلمة المؤكدة ({confirmedPays.Count})", fonts);
            var pTable = CreateRtlTable(4, [20f, 25f, 25f, 30f]);
            AddHeaderCell(pTable, "التاريخ", fonts);
            AddHeaderCell(pTable, "المبلغ", fonts);
            AddHeaderCell(pTable, "الطريقة", fonts);
            AddHeaderCell(pTable, "المرجع / البيان", fonts);
            foreach (var p in confirmedPays)
            {
                AddBodyCell(pTable, p.PaymentDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture), fonts);
                AddBodyCell(pTable, CurrencyHelper.FormatIls(p.Amount), fonts);
                AddBodyCell(pTable, p.Method.ToArabic(), fonts);
                AddBodyCell(pTable, string.IsNullOrWhiteSpace(p.Notes) ? p.ReferenceNumber : p.Notes, fonts);
            }
            if (confirmedPays.Count == 0)
            {
                AddBodyCell(pTable, "لا توجد دفعات", fonts);
                AddBodyCell(pTable, "-", fonts);
                AddBodyCell(pTable, "-", fonts);
                AddBodyCell(pTable, "-", fonts);
            }
            doc.Add(pTable);

            AddFooterNote(doc, agency, fonts);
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

        return RenderDocument(doc =>
        {
            var fonts = CreateArabicFonts();
            AddAgencyHeader(doc, agency, $"التقرير الشهري التنفيذي للعميل ({periodLabel})", $"DIGEST-{year:0000}{month:00}", fonts);

            var summaryTable = CreateRtlTable(2);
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

            AddSectionTitle(doc, $"المخرجات والإنجازات خلال الشهر ({taskList.Count})", fonts);
            var tTable = CreateRtlTable(3, [50f, 25f, 25f]);
            AddHeaderCell(tTable, "المهمة / المخرج", fonts);
            AddHeaderCell(tTable, "الحالة والإنجاز", fonts);
            AddHeaderCell(tTable, "الساعات / الملاحظات", fonts);
            foreach (var t in taskList)
            {
                AddBodyCell(tTable, t.Title, fonts);
                AddBodyCell(tTable, $"{t.Status.ToArabic()} ({t.ProgressPercentage}%)", fonts);
                AddBodyCell(tTable, string.IsNullOrWhiteSpace(t.DeliverableLinkOrNotes) ? $"{t.ActualHoursSpent:0.#} ساعة" : t.DeliverableLinkOrNotes, fonts);
            }
            if (taskList.Count == 0)
            {
                AddBodyCell(tTable, "لا توجد مخرجات مسجلة لهذا الشهر", fonts);
                AddBodyCell(tTable, "-", fonts);
                AddBodyCell(tTable, "-", fonts);
            }
            doc.Add(tTable);

            AddSectionTitle(doc, $"الدفعات المستلمة خلال {periodLabel} ({payList.Count})", fonts);
            var pTable = CreateRtlTable(3, [25f, 35f, 40f]);
            AddHeaderCell(pTable, "التاريخ", fonts);
            AddHeaderCell(pTable, "المبلغ", fonts);
            AddHeaderCell(pTable, "البيان / الطريقة", fonts);
            foreach (var p in payList)
            {
                AddBodyCell(pTable, p.PaymentDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture), fonts);
                AddBodyCell(pTable, CurrencyHelper.FormatIls(p.Amount), fonts);
                AddBodyCell(pTable, string.IsNullOrWhiteSpace(p.Notes) ? p.Method.ToArabic() : p.Notes, fonts);
            }
            if (payList.Count == 0)
            {
                AddBodyCell(pTable, "لا توجد دفعات خلال هذا الشهر", fonts);
                AddBodyCell(pTable, "-", fonts);
                AddBodyCell(pTable, "-", fonts);
            }
            doc.Add(pTable);

            AddFooterNote(doc, agency, fonts);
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

        return RenderDocument(doc =>
        {
            var fonts = CreateArabicFonts();
            AddAgencyHeader(doc, agency, "عرض سعر احترافي ومقترح مشروع", quoteNo, fonts);

            var meta = CreateRtlTable(2);
            AddKvCell(meta, "العميل / الجهة:", string.IsNullOrWhiteSpace(clientOrCompanyName) ? "عميل محتمل" : clientOrCompanyName, fonts);
            AddKvCell(meta, "عنوان المشروع:", string.IsNullOrWhiteSpace(projectTitle) ? "باقة خدمات رقمية" : projectTitle, fonts);
            AddKvCell(meta, "تاريخ الإصدار:", DateTime.Now.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture), fonts);
            AddKvCell(meta, "صلاحية العرض:", $"{Math.Max(1, validityDays)} يوماً من تاريخه", fonts);
            doc.Add(meta);

            AddSpacer(doc, 12f);
            AddSectionTitle(doc, "بنود العرض والتكلفة التفصيلية:", fonts);

            var t = CreateRtlTable(3, [15f, 55f, 30f]);
            AddHeaderCell(t, "#", fonts);
            AddHeaderCell(t, "البند / الخدمة المقترحة", fonts);
            AddHeaderCell(t, "التكلفة", fonts);

            int idx = 1;
            foreach (var it in itemList)
            {
                AddBodyCell(t, idx++.ToString(CultureInfo.InvariantCulture), fonts);
                AddBodyCell(t, it.Title, fonts);
                AddBodyCell(t, CurrencyHelper.FormatIls(Math.Max(0m, it.Amount)), fonts);
            }
            if (itemList.Count == 0)
            {
                AddBodyCell(t, "1", fonts);
                AddBodyCell(t, projectTitle, fonts);
                AddBodyCell(t, CurrencyHelper.FormatIls(total), fonts);
            }
            doc.Add(t);

            AddSpacer(doc, 10f);
            var sumTable = CreateRtlTable(2, [65f, 35f]);
            AddKvCell(sumTable, "الصافي قبل الضريبة:", CurrencyHelper.FormatIls(vat.NetAmount, includeDecimals: true), fonts);
            AddKvCell(sumTable, $"ضريبة القيمة المضافة ({agency.VatRatePercent:0.##}%):", CurrencyHelper.FormatIls(vat.VatAmount, includeDecimals: true), fonts);
            AddKvCell(sumTable, "الإجمالي النهائي للعرض:", CurrencyHelper.FormatIls(total, includeDecimals: true), fonts);
            doc.Add(sumTable);

            if (!string.IsNullOrWhiteSpace(notes))
            {
                AddSpacer(doc, 10f);
                AddSectionTitle(doc, "نطاق العمل والملاحظات:", fonts);
                var noteP = new Paragraph(notes.Trim(), fonts.Body) { Alignment = Element.ALIGN_RIGHT };
                doc.Add(noteP);
            }

            AddFooterNote(doc, agency, fonts);
        });
    }

    private static byte[] RenderDocument(Action<Document> buildContent)
    {
        using var ms = new MemoryStream();
        using var doc = new Document(PageSize.A4, 36f, 36f, 36f, 36f);
        using var writer = PdfWriter.GetInstance(doc, ms);
        doc.Open();
        buildContent(doc);
        doc.Close();
        return ms.ToArray();
    }

    private sealed record PdfFonts(Font Title, Font Subtitle, Font Header, Font Body, Font SmallMuted);

    private static PdfFonts CreateArabicFonts()
    {
        var fontPath = FindArabicTtfFontPath();
        BaseFont bf = fontPath != null
            ? BaseFont.CreateFont(fontPath, BaseFont.IDENTITY_H, BaseFont.EMBEDDED)
            : BaseFont.CreateFont(BaseFont.HELVETICA, BaseFont.CP1252, BaseFont.NOT_EMBEDDED);

        return new PdfFonts(
            new Font(bf, 16f, Font.BOLD, new BaseColor(29, 29, 31)),
            new Font(bf, 10.5f, Font.NORMAL, new BaseColor(100, 116, 139)),
            new Font(bf, 10.5f, Font.BOLD, BaseColor.WHITE),
            new Font(bf, 10f, Font.NORMAL, new BaseColor(30, 41, 59)),
            new Font(bf, 8.5f, Font.NORMAL, new BaseColor(100, 116, 139)));
    }

    private static string? FindArabicTtfFontPath()
    {
        var fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        string[] candidates =
        [
            Path.Combine(fontsDir, "tahoma.ttf"),
            Path.Combine(fontsDir, "arial.ttf"),
            @"C:\Windows\Fonts\tahoma.ttf",
            @"C:\Windows\Fonts\arial.ttf",
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
            "/usr/share/fonts/truetype/noto/NotoNaskhArabic-Regular.ttf",
            "/usr/share/fonts/truetype/freefont/FreeSans.ttf"
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private static PdfPTable CreateRtlTable(int columns, float[]? widths = null)
    {
        var table = new PdfPTable(columns)
        {
            WidthPercentage = 100f,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        };
        if (widths != null && widths.Length == columns)
        {
            table.SetWidths(widths);
        }
        return table;
    }

    private static void AddAgencyHeader(Document doc, AgencyDocumentInfo agency, string docTitle, string refCode, PdfFonts fonts)
    {
        var headTable = CreateRtlTable(2, [65f, 35f]);

        var rightCell = new PdfPCell { Border = Rectangle.NO_BORDER, RunDirection = PdfWriter.RUN_DIRECTION_RTL, PaddingBottom = 10f };
        rightCell.AddElement(new Paragraph(string.IsNullOrWhiteSpace(agency.AgencyName) ? "Vivid Pulse" : agency.AgencyName, fonts.Title));
        rightCell.AddElement(new Paragraph(docTitle, new Font(fonts.Body.BaseFont, 12f, Font.BOLD, new BaseColor(0, 113, 227))));
        if (!string.IsNullOrWhiteSpace(agency.AgencyTaxNumber))
        {
            rightCell.AddElement(new Paragraph($"الرقم الضريبي: {agency.AgencyTaxNumber}  •  هاتف: {agency.AgencyPhone}", fonts.SmallMuted));
        }

        var leftCell = new PdfPCell
        {
            Border = Rectangle.BOX,
            BorderColor = new BaseColor(226, 232, 240),
            BackgroundColor = new BaseColor(248, 250, 252),
            Padding = 8f,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        };
        leftCell.AddElement(new Paragraph($"رقم المرجع: {refCode}", fonts.Body));
        leftCell.AddElement(new Paragraph($"التاريخ: {DateTime.Now:yyyy/MM/dd HH:mm}", fonts.SmallMuted));

        headTable.AddCell(rightCell);
        headTable.AddCell(leftCell);
        doc.Add(headTable);
        AddSpacer(doc, 10f);
    }

    private static void AddSectionTitle(Document doc, string title, PdfFonts fonts)
    {
        AddSpacer(doc, 12f);
        var tbl = CreateRtlTable(1);
        var cell = new PdfPCell(new Phrase(title, new Font(fonts.Body.BaseFont, 11.5f, Font.BOLD, new BaseColor(0, 113, 227))))
        {
            Border = Rectangle.BOTTOM_BORDER,
            BorderColor = new BaseColor(0, 113, 227),
            PaddingBottom = 5f,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        };
        tbl.AddCell(cell);
        doc.Add(tbl);
        AddSpacer(doc, 6f);
    }

    private static void AddRtlParagraphBlock(Document doc, Paragraph p)
    {
        var tbl = CreateRtlTable(1);
        var cell = new PdfPCell(p)
        {
            Border = Rectangle.NO_BORDER,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL,
            PaddingTop = 4f,
            PaddingBottom = 4f
        };
        tbl.AddCell(cell);
        doc.Add(tbl);
    }

    private static void AddKvCell(PdfPTable table, string key, string value, PdfFonts fonts)
    {
        var cell = new PdfPCell
        {
            BorderColor = new BaseColor(226, 232, 240),
            BackgroundColor = new BaseColor(250, 252, 255),
            Padding = 7f,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        };
        cell.AddElement(new Paragraph(key, fonts.SmallMuted));
        cell.AddElement(new Paragraph(value ?? "-", fonts.Body));
        table.AddCell(cell);
    }

    private static void AddHeaderCell(PdfPTable table, string text, PdfFonts fonts, BaseColor? bg = null)
    {
        var cell = new PdfPCell(new Phrase(text, fonts.Header))
        {
            BackgroundColor = bg ?? new BaseColor(30, 41, 59),
            BorderColor = new BaseColor(203, 213, 225),
            Padding = 8f,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        };
        table.AddCell(cell);
    }

    private static void AddBodyCell(PdfPTable table, string text, PdfFonts fonts, int align = Element.ALIGN_RIGHT)
    {
        var cell = new PdfPCell(new Phrase(text ?? "-", fonts.Body))
        {
            BorderColor = new BaseColor(226, 232, 240),
            Padding = 7f,
            HorizontalAlignment = align,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        };
        table.AddCell(cell);
    }

    private static void AddFooterNote(Document doc, AgencyDocumentInfo agency, PdfFonts fonts)
    {
        AddSpacer(doc, 16f);
        var tbl = CreateRtlTable(1);
        var cell = new PdfPCell(new Phrase($"صادر إلكترونياً عن {agency.AgencyName} • {agency.AgencyAddress}", fonts.SmallMuted))
        {
            Border = Rectangle.TOP_BORDER,
            BorderColor = new BaseColor(226, 232, 240),
            PaddingTop = 8f,
            RunDirection = PdfWriter.RUN_DIRECTION_RTL
        };
        tbl.AddCell(cell);
        doc.Add(tbl);
    }

    private static void AddSpacer(Document doc, float height)
    {
        doc.Add(new Paragraph(" ") { SpacingBefore = height / 2f, SpacingAfter = height / 2f });
    }
}
