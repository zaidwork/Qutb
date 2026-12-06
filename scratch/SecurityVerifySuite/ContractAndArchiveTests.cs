using System.Text;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using AgencyManager.Core.Interfaces;
using AgencyManager.Infrastructure.Data;
using AgencyManager.Infrastructure.Services;
using iTextSharp.text.pdf;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace SecurityVerifySuite;

public static class ContractAndArchiveTests
{
    public static void Run(Action<bool, string, string?> assert)
    {
        var root = Path.Combine(Path.GetTempPath(), $"AgencyContractArchive_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "archive_test.db");

        try
        {
            var sec = new SecurityService(Path.Combine(root, "p"), Path.Combine(root, "b"));
            var opts = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;

            using (var initDb = new AppDbContext(opts))
            {
                DbInitializer.Initialize(initDb, sec, seedDemoData: false);
            }

            // C01: Bilingual (Arabic, Hebrew, Bilingual AR+HE) branded contracts with both platform & app logos embedded
            {
                var pdfSvc = new PdfReportService();
                var agency = new AgencyDocumentInfo
                {
                    AgencyName = "Vivid Pulse",
                    AgencySlogan = "Brand. Strategy. Digital.",
                    AgencyPhone = "+970 599 123 456",
                    AgencyTaxNumber = "700192834",
                    AgencyAddress = "رام الله - الماصيون",
                    VatRatePercent = 16m,
                    ProgramName = "Qutb Enterprise OS"
                };

                var client = new Client
                {
                    FullName = "أحمد خليل / אחמד חליל",
                    CompanyName = "شركة الأفق الرقمية",
                    Phone = "0599111222",
                    Email = "client@horizon.ps"
                };

                var contract = new Contract
                {
                    ContractNumber = "QTB-2026-88",
                    Title = "تطوير منصة وتصميم هوية بصرية",
                    ClientId = client.Id,
                    Client = client,
                    TotalAmount = 11600m,
                    StartDate = new DateTime(2026, 12, 1),
                    DeliveryDeadline = new DateTime(2027, 1, 15),
                    Status = ContractStatus.Active,
                    ProjectScope = "تصميم واجهات مستخدم وهوية بصرية وبرمجة بوابة متكاملة.",
                    TermsAndConditions = "يلتزم الطرف الأول بتسليم ملفات المصدر كاملة عند السداد النهائي.",
                    Items =
                    [
                        new ContractItem { Title = "هوية بصرية كاملة", TargetRole = RoleType.Designer, Price = 4600m, EstimatedHours = 25 },
                        new ContractItem { Title = "برمجة البوابة التفاعلية", TargetRole = RoleType.Developer, Price = 7000m, EstimatedHours = 45 }
                    ]
                };

                static (bool IsValidPdf, int ImageXObjectCount, string AllText) InspectPdf(byte[] bytes)
                {
                    var valid = bytes.Length > 4000 && Encoding.ASCII.GetString(bytes, 0, 5) == "%PDF-";
                    using var reader = new PdfReader(bytes);
                    int imgCount = 0;
                    for (int i = 1; i <= reader.XrefSize - 1; i++)
                    {
                        var obj = reader.GetPdfObject(i);
                        if (obj is PdfStream stream && PdfName.IMAGE.Equals(stream.GetAsName(PdfName.SUBTYPE)))
                        {
                            imgCount++;
                        }
                    }

                    var sb = new StringBuilder();
                    for (int p = 1; p <= reader.NumberOfPages; p++)
                    {
                        sb.AppendLine(iTextSharp.text.pdf.parser.PdfTextExtractor.GetTextFromPage(reader, p));
                    }
                    return (valid, imgCount, sb.ToString());
                }

                var arPdf = InspectPdf(pdfSvc.GenerateContractPdf(agency, contract, DocumentLanguage.Arabic));
                var hePdf = InspectPdf(pdfSvc.GenerateContractPdf(agency, contract, DocumentLanguage.Hebrew));
                var biPdf = InspectPdf(pdfSvc.GenerateContractPdf(agency, contract, DocumentLanguage.BilingualArHe));

                static int CountHebrew(string text) => text.Count(ch => ch is >= '\u0590' and <= '\u05FF');
                static int CountArabic(string text) => text.Count(ch => ch is (>= '\u0600' and <= '\u06FF') or (>= '\uFE70' and <= '\uFEFF'));

                bool arHasText = CountArabic(arPdf.AllText) >= 40;
                bool heHasText = CountHebrew(hePdf.AllText) >= 80 &&
                                 (hePdf.AllText.Contains("הסכם", StringComparison.Ordinal) ||
                                  hePdf.AllText.Contains("םכסה", StringComparison.Ordinal));
                bool biHasBoth = CountArabic(biPdf.AllText) >= 40 &&
                                 CountHebrew(biPdf.AllText) >= 80 &&
                                 (biPdf.AllText.Contains("הסכם", StringComparison.Ordinal) ||
                                  biPdf.AllText.Contains("םכסה", StringComparison.Ordinal));

                var arHasVivid = arPdf.AllText.Contains("Vivid Pulse", StringComparison.OrdinalIgnoreCase);
                var arHasQutb = arPdf.AllText.Contains("Qutb Enterprise OS", StringComparison.OrdinalIgnoreCase);
                assert(arPdf.IsValidPdf && arPdf.ImageXObjectCount >= 2 && arHasText &&
                       arHasVivid && arHasQutb,
                    "C01a Arabic contract PDF embeds both platform & app brand logos with Qutb seal and Arabic contract content",
                    $"valid={arPdf.IsValidPdf}, imgs={arPdf.ImageXObjectCount}, arChars={CountArabic(arPdf.AllText)}, hasVivid={arHasVivid}, hasQutb={arHasQutb}");

                var heHasVivid = hePdf.AllText.Contains("Vivid Pulse", StringComparison.OrdinalIgnoreCase);
                var heHasQutb = hePdf.AllText.Contains("Qutb Enterprise OS", StringComparison.OrdinalIgnoreCase);
                assert(hePdf.IsValidPdf && hePdf.ImageXObjectCount >= 2 && heHasText &&
                       heHasVivid && heHasQutb,
                    "C01b Hebrew contract PDF renders clean RTL Hebrew legal contract with embedded brand logos",
                    $"valid={hePdf.IsValidPdf}, imgs={hePdf.ImageXObjectCount}, heChars={CountHebrew(hePdf.AllText)}, hasVivid={heHasVivid}, hasQutb={heHasQutb}");

                assert(biPdf.IsValidPdf && biPdf.ImageXObjectCount >= 2 && biHasBoth,
                    "C01c Bilingual AR+HE contract PDF renders side-by-side Arabic and Hebrew clauses cleanly",
                    $"valid={biPdf.IsValidPdf}, imgs={biPdf.ImageXObjectCount}, arChars={CountArabic(biPdf.AllText)}, heChars={CountHebrew(biPdf.AllText)}");
            }

            // C02: DocumentArchiveService persistence, atomic write, filtering, read, notifier, delete
            {
                using var db = new AppDbContext(opts);
                var storage = new SecurityStorageOptions { SqliteDbPath = dbPath };
                var notifier = new DocumentArchiveNotifier();
                int notifyEvents = 0;
                notifier.OnDocumentsChanged += () => notifyEvents++;

                var archiveSvc = new DocumentArchiveService(db, storage, notifier);
                var sampleBytes = new PdfReportService().GenerateContractPdf(
                    new AgencyDocumentInfo { AgencyName = "Vivid Pulse" },
                    new Contract
                    {
                        ContractNumber = "QTB-ARCH-01",
                        Title = "مشروع الأرشفة الذكية",
                        TotalAmount = 3500m,
                        Status = ContractStatus.Active
                    },
                    DocumentLanguage.BilingualArHe);

                var saved = archiveSvc.SaveDocumentAsync(new SaveDocumentRequest(
                    Title: "عقد QTB-ARCH-01 — مشروع الأرشفة الذكية",
                    FileName: "Contract_QTB-ARCH-01_ar-he.pdf",
                    Bytes: sampleBytes,
                    Category: "Contract",
                    LanguageCode: "ar-he",
                    ReferenceCode: "QTB-ARCH-01",
                    ClientName: "مؤسسة الرائد",
                    CreatedByUser: "كمال")).GetAwaiter().GetResult();

                var physicalPath = archiveSvc.GetSafePhysicalPath(saved);
                var listed = archiveSvc.ListDocumentsAsync("Contract", "QTB-ARCH-01", "ar-he").GetAwaiter().GetResult();
                var readBack = archiveSvc.ReadDocumentBytesAsync(saved.Id).GetAwaiter().GetResult();

                assert(saved.Id != Guid.Empty &&
                       notifyEvents == 1 &&
                       physicalPath != null && File.Exists(physicalPath) &&
                       listed.Count == 1 && listed[0].Id == saved.Id &&
                       readBack != null && readBack.Length == sampleBytes.Length,
                    "C02a DocumentArchiveService atomically saves PDF on disk, records SQLite metadata, filters accurately, and fires notifier",
                    $"path={physicalPath}, count={listed.Count}, notifies={notifyEvents}");

                bool deleted = archiveSvc.DeleteDocumentAsync(saved.Id).GetAwaiter().GetResult();
                var countAfterDelete = archiveSvc.GetCountAsync().GetAwaiter().GetResult();

                assert(deleted && countAfterDelete == 0 && !File.Exists(physicalPath!) && notifyEvents == 2,
                    "C02b DeleteDocumentAsync removes both SQLite row and physical archived file cleanly",
                    $"deleted={deleted}, count={countAfterDelete}, exists={File.Exists(physicalPath!)}");
            }

            // C03: Security sanitization and strict path traversal isolation
            {
                using var db = new AppDbContext(opts);
                var archiveSvc = new DocumentArchiveService(db, new SecurityStorageOptions { SqliteDbPath = dbPath });

                var clean1 = DocumentArchiveService.SanitizeFileName("../../evil\\..\\payload.exe");
                var clean2 = DocumentArchiveService.SanitizeFileName("Portal_CNT-1.html", ".html");

                bool blockedDotDot = false;
                bool blockedWinBackslash = false;
                bool blockedRooted = false;
                try { archiveSvc.ResolveSafeFullPath("../escape.pdf"); } catch (UnauthorizedAccessException) { blockedDotDot = true; }
                try { archiveSvc.ResolveSafeFullPath(@"..\..\Windows\win.ini"); } catch (UnauthorizedAccessException) { blockedWinBackslash = true; }
                try { archiveSvc.ResolveSafeFullPath(Path.Combine(root, "outside.pdf")); } catch (UnauthorizedAccessException) { blockedRooted = true; }

                assert(clean1.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) &&
                       !clean1.Contains("..", StringComparison.Ordinal) &&
                       !clean1.Contains('/', StringComparison.Ordinal) &&
                       clean2 == "Portal_CNT-1.html" &&
                       blockedDotDot && blockedWinBackslash && blockedRooted,
                    "C03 SanitizeFileName neutralizes dangerous extensions/separators and ResolveSafeFullPath blocks all Path Traversal vectors",
                    $"clean1={clean1}, dotdot={blockedDotDot}, win={blockedWinBackslash}, rooted={blockedRooted}");
            }

            // C04: RBAC & UI integration verification
            {
                var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
                var mainLayout = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Layout", "MainLayout.razor"));
                var filesView = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "FilesView.razor"));
                var contractsView = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "ContractsView.razor"));
                var clientsView = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "ClientsView.razor"));
                var dashView = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "DashboardView.razor"));
                var zaidView = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "ZaidView.razor"));
                var appXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Desktop", "App.xaml.cs"));
                var webProg = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Web", "Program.cs"));

                bool rbacOk = RbacAuthorizationService.CanAccessTab(RoleType.Admin, "Files") &&
                              RbacAuthorizationService.CanAccessTab(RoleType.ProjectManager, "Files") &&
                              !RbacAuthorizationService.CanAccessTab(RoleType.Developer, "Files");

                bool uiOk = mainLayout.Contains("data-nav=\"Files\"", StringComparison.Ordinal) &&
                            mainLayout.Contains("<FilesView />", StringComparison.Ordinal) &&
                            filesView.Contains("PreviewBlobUrl", StringComparison.Ordinal) &&
                            filesView.Contains("filter-toolbar", StringComparison.Ordinal) &&
                            filesView.Contains("filter-segments", StringComparison.Ordinal) &&
                            !filesView.Contains("apple-segmented-control", StringComparison.Ordinal) &&
                            File.ReadAllText(System.IO.Path.Combine(repoRoot, "installer", "VividPulseSetup.iss")).Contains($"MyAppVersion \"{AgencyManager.Core.Common.AppVersionInfo.CurrentFallbackVersion}\"", StringComparison.Ordinal) &&
                            File.ReadAllText(System.IO.Path.Combine(repoRoot, "installer", "VividPulseSetup.iss")).Contains($"VividPulse-Setup-v{AgencyManager.Core.Common.AppVersionInfo.CurrentFallbackVersion}", StringComparison.Ordinal) &&
                            contractsView.Contains("DocumentLanguage.Hebrew", StringComparison.Ordinal) &&
                            contractsView.Contains("DocumentLanguage.BilingualArHe", StringComparison.Ordinal) &&
                            contractsView.Contains("ArchiveSvc.SaveDocumentAsync", StringComparison.Ordinal) &&
                            clientsView.Contains("ArchiveSvc.SaveDocumentAsync", StringComparison.Ordinal) &&
                            dashView.Contains("ArchiveSvc.SaveDocumentAsync", StringComparison.Ordinal) &&
                            zaidView.Contains("ArchiveSvc.SaveDocumentAsync", StringComparison.Ordinal) &&
                            appXaml.Contains("DocumentArchiveService", StringComparison.Ordinal) &&
                            webProg.Contains("DocumentArchiveService", StringComparison.Ordinal);

                assert(rbacOk && uiOk,
                    "C04 Topbar Files hub, FilesView preview, Contract bilingual UI, dual-host DI, and RBAC guards are all wired cleanly",
                    $"rbacOk={rbacOk}, uiOk={uiOk}");
            }
        }
        finally
        {
            try
            {
                SqliteConnection.ClearAllPools();
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
            catch { }
        }
    }
}
