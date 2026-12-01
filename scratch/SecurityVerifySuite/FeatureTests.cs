using AgencyManager.Core.Services;
using System.Net;
using System.Text;
using System.Text.Json;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using AgencyManager.Infrastructure.Data;
using AgencyManager.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace SecurityVerifySuite;

public static class FeatureTests
{
    public static void Run(Action<bool, string, string?> assert)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"AgencyFeatureTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var pDir = Path.Combine(tempDir, "local");
            var sDir = Path.Combine(tempDir, "roaming");
            var dbPath = Path.Combine(tempDir, "features.db");
            var appRoot = Path.Combine(tempDir, "app");
            Directory.CreateDirectory(appRoot);

            var sec = new SecurityService(pDir, sDir);
            var opts = new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={dbPath}").Options;
            using (var db = new AppDbContext(opts))
            {
                DbInitializer.Initialize(db, sec, seedDemoData: true);
            }

            // -----------------------------------------------------------------
            // Feature 1: Security Audit Log & Encrypted Backup / Restore
            // -----------------------------------------------------------------
            var auditSvc = new SecurityAuditService(dbPath);
            auditSvc.LogEvent("LoginSuccess", "كمال", RoleType.Admin, "دخول ناجح للنظام", "Info");
            auditSvc.LogEvent("LoginFailed", "مجهول", null, "محاولة خاطئة PIN: should-stay-safe", "Warning");
            var logs = auditSvc.GetRecentLogs(10);
            assert(logs.Count == 2 && logs[0].EventType == "LoginFailed", "F1-01 Audit log stores and returns newest events first", null);

            using (var db = new AppDbContext(opts))
            {
                var backupSvc = new BackupService(db);
                var encBackupPath = backupSvc.CreateEncryptedBackup(appRoot, sec, dbPath);
                assert(File.Exists(encBackupPath) && encBackupPath.EndsWith(".agb", StringComparison.OrdinalIgnoreCase),
                    "F1-02 CreateEncryptedBackup outputs sealed .agb file", encBackupPath);

                // Raw .agb bytes must NOT be readable SQLite plaintext header
                var bytes = File.ReadAllBytes(encBackupPath);
                var header = Encoding.ASCII.GetString(bytes, 0, Math.Min(15, bytes.Length));
                assert(!header.StartsWith("SQLite format 3", StringComparison.Ordinal),
                    "F1-03 Encrypted backup obfuscates SQLite plaintext header", header);

                // Tampering with .agb file must reject restore!
                var tamperedPath = Path.Combine(tempDir, "tampered.agb");
                var tamperedContent = Encoding.UTF8.GetString(bytes);
                tamperedContent = tamperedContent.Substring(0, tamperedContent.Length - 6) + "XXXXXX";
                File.WriteAllText(tamperedPath, tamperedContent);
                var badRestore = backupSvc.RestoreDatabaseBackup(tamperedPath, appRoot, sec, dbPath);
                assert(!badRestore.Success, "F1-04 Corrupted/tampered encrypted backup rejected before touching active DB", badRestore.Message);

                // Add a sentinel client after backup, then restore backup -> sentinel removed cleanly!
                var sentinelClient = new Client { FullName = "عميل مؤقت بعد النسخة", Phone = "0590000000" };
                db.Clients.Add(sentinelClient);
                db.SaveChanges();
                assert(db.Clients.Any(c => c.Id == sentinelClient.Id), "F1-05 Sentinel client inserted before restore", null);

                var goodRestore = backupSvc.RestoreDatabaseBackup(encBackupPath, appRoot, sec, dbPath);
                assert(goodRestore.Success, "F1-06 RestoreDatabaseBackup succeeds for intact .agb", goodRestore.Message);
                assert(backupSvc.GetBackups(appRoot).Any(b => b.FileName.StartsWith("pre_restore_", StringComparison.Ordinal)),
                    "F1-07 Safety pre-restore snapshot created prior to overwrite", null);
            }

            using (var dbVerify = new AppDbContext(opts))
            {
                var existsAfterRestore = dbVerify.Clients.Any(c => c.FullName == "عميل مؤقت بعد النسخة");
                assert(!existsAfterRestore, "F1-08 Database content accurately rolled back to backup snapshot", null);
            }

            // -----------------------------------------------------------------
            // Feature 3: PdfReportService (RTL Invoice, Contract, Statement PDFs)
            // -----------------------------------------------------------------
            using (var db = new AppDbContext(opts))
            {
                var client = db.Clients.Include(c => c.Contracts).Include(c => c.Payments).First();
                var contract = db.Contracts.Include(c => c.Client).Include(c => c.Items).First();
                var payment = db.PaymentRecords.Include(p => p.Client).Include(p => p.Contract).First();

                var docInfo = new AgencyDocumentInfo
                {
                    AgencyName = "وكالة الرؤية الإبداعية",
                    AgencyTaxNumber = "700192834",
                    AgencyPhone = "+970 599 000 000",
                    AgencyAddress = "رام الله - فلسطين",
                    InvoicePrefix = "AG-2026-",
                    VatRatePercent = 16m,
                    CurrencySymbol = "₪"
                };

                var pdfSvc = new PdfReportService();
                var invoiceBytes = pdfSvc.GeneratePaymentInvoicePdf(docInfo, payment, "AG-2026-0001");
                assert(invoiceBytes.Length > 800 && Encoding.ASCII.GetString(invoiceBytes, 0, 5) == "%PDF-",
                    "F3-01 GeneratePaymentInvoicePdf outputs valid PDF document", $"Len={invoiceBytes.Length}");

                var contractBytes = pdfSvc.GenerateContractPdf(docInfo, contract);
                assert(contractBytes.Length > 800 && Encoding.ASCII.GetString(contractBytes, 0, 5) == "%PDF-",
                    "F3-02 GenerateContractPdf outputs valid PDF document", $"Len={contractBytes.Length}");

                var statementBytes = pdfSvc.GenerateClientStatementPdf(docInfo, client);
                assert(statementBytes.Length > 800 && Encoding.ASCII.GetString(statementBytes, 0, 5) == "%PDF-",
                    "F3-03 GenerateClientStatementPdf outputs valid PDF document", $"Len={statementBytes.Length}");

                var vatCalc = PdfReportService.CalculateVatBreakdown(1160m, 16m);
                assert(vatCalc.NetAmount == 1000m && vatCalc.VatAmount == 160m,
                    "F3-04 Inclusive VAT breakdown computes 1000 + 160 = 1160 accurately", $"{vatCalc.NetAmount}+{vatCalc.VatAmount}");
            }

            // -----------------------------------------------------------------
            // Feature 4: RBAC Rules & Team Member Auth (Fast User Switching)
            // -----------------------------------------------------------------
            assert(RbacAuthorizationService.CanAccessTab(RoleType.Admin, "Vault"), "F4-01 Admin can access Vault", null);
            assert(RbacAuthorizationService.CanAccessTab(RoleType.Admin, "CloudAdmin"), "F4-01b Admin can access CloudAdmin", null);
            assert(!RbacAuthorizationService.CanAccessTab(RoleType.ProjectManager, "CloudAdmin"), "F4-01c ProjectManager DENIED CloudAdmin", null);
            assert(!RbacAuthorizationService.CanAccessTab(RoleType.Developer, "CloudAdmin"), "F4-01d Developer DENIED CloudAdmin", null);

            // Cloud DTO privacy & encrypted config tests
            var testTeamMember = new TeamMember { FullName = "Dev", PasswordHash = "SECRET_HASH", AccessPinHash = "SECRET_PIN", Role = RoleType.Developer };
            var safeJson = System.Text.Json.JsonSerializer.Serialize(SupabaseCloudService.ToSafeCloudTeamMemberDto(testTeamMember));
            assert(!safeJson.Contains("SECRET_HASH") && !safeJson.Contains("SECRET_PIN") && !safeJson.Contains("access_pin_hash"),
                "F4-17 SupabaseCloudService excludes PasswordHash & AccessPinHash from cloud payload", null);

            var cloudSvc = new SupabaseCloudService(sec, new SecurityStorageOptions { PrimaryDirectory = pDir, ShadowDirectory = sDir });
            cloudSvc.SaveConfig(new CloudPortalConfig { SupabaseUrl = "https://example.supabase.co", WebPortalBaseUrl = "https://portal.test" });
            var reloadedCloud = new SupabaseCloudService(sec, new SecurityStorageOptions { PrimaryDirectory = pDir, ShadowDirectory = sDir });
            assert(reloadedCloud.Config.WebPortalBaseUrl == "https://portal.test", "F4-18 CloudPortalConfig sealed & reloaded with DPAPI/AEAD", null);

            // TDD: Zero-duplicate advance expense & bi-directional expense/subscription merge
            using (var syncDb = new AppDbContext(opts))
            {
                var dev = syncDb.TeamMembers.First(m => m.Role == RoleType.Developer);
                var advReqId = Guid.NewGuid();
                var cloudExpId = Guid.NewGuid();
                var cloudExp = new CloudExpenseDto
                {
                    Id = cloudExpId,
                    Title = $"سلفة فريق معتمدة: {dev.FullName}",
                    Category = (int)ExpenseCategory.TeamSalaryOrAdvance,
                    Amount = 1200m,
                    ExpenseDate = DateTime.UtcNow,
                    TeamMemberId = dev.Id,
                    Notes = "سلفة طارئة",
                    AdvanceRequestId = advReqId,
                    UpdatedAt = DateTime.UtcNow,
                    CreatedAt = DateTime.UtcNow
                };

                var firstUpsert = SupabaseCloudService.UpsertLocalAdvanceExpense(syncDb, cloudExp);
                syncDb.SaveChanges();
                var duplicateUpsert = SupabaseCloudService.UpsertLocalAdvanceExpense(syncDb, new CloudExpenseDto
                {
                    Id = Guid.NewGuid(), // even if a different GUID attempted for same AdvanceRequestId
                    Title = cloudExp.Title,
                    Category = cloudExp.Category,
                    Amount = cloudExp.Amount,
                    ExpenseDate = cloudExp.ExpenseDate,
                    TeamMemberId = dev.Id,
                    Notes = cloudExp.Notes,
                    AdvanceRequestId = advReqId,
                    UpdatedAt = DateTime.UtcNow,
                    CreatedAt = DateTime.UtcNow
                });
                syncDb.SaveChanges();

                var matchingCount = syncDb.CompanyExpenses.Count(e => e.AdvanceRequestId == advReqId);
                assert(firstUpsert && !duplicateUpsert && matchingCount == 1,
                    "F4-19 Advance expense deduplicated strictly by AdvanceRequestId (zero double entry)",
                    $"Count={matchingCount}");

                // F4-20: Bi-directional pull + skip-unchanged diffing for CompanyExpense
                var webExpId = Guid.NewGuid();
                var cloudWebExpense = new CloudExpenseDto
                {
                    Id = webExpId,
                    Title = "شراء شهادة SSL سيرفر",
                    Category = (int)ExpenseCategory.SoftwareSubscription,
                    Amount = 350m,
                    ExpenseDate = DateTime.UtcNow,
                    TeamMemberId = null,
                    Notes = "مضاف من الجوال",
                    UpdatedAt = DateTime.UtcNow.AddMinutes(5),
                    CreatedAt = DateTime.UtcNow.AddMinutes(5)
                };

                var plan1 = SupabaseCloudService.ReconcileExpenses(syncDb, new[] { cloudExp, cloudWebExpense }, DateTime.UtcNow.AddMinutes(-10));
                syncDb.SaveChanges();
                var pulledWebExists = syncDb.CompanyExpenses.Any(e => e.Id == webExpId && e.Title == "شراء شهادة SSL سيرفر");
                // Re-running with identical state must NOT re-push pulled rows!
                var plan2 = SupabaseCloudService.ReconcileExpenses(syncDb, new[] { cloudExp, cloudWebExpense }, DateTime.UtcNow.AddMinutes(10));
                assert(pulledWebExists && plan1.PulledCount >= 1 && !plan2.ExpensesToPushIds.Contains(webExpId) && !plan2.ExpensesToPushIds.Contains(cloudExpId),
                    "F4-20 Bi-directional expense reconcile pulls Web entries and skips unchanged rows on push",
                    $"Pulled={plan1.PulledCount}, RepushCount={plan2.ExpensesToPushIds.Count}");

                // F4-21: Bi-directional subscription reconcile
                var webSubId = Guid.NewGuid();
                var webSub = new CloudSubscriptionDto
                {
                    Id = webSubId,
                    ServiceName = "Figma Org",
                    Cost = 240m,
                    Cycle = (int)BillingCycle.Monthly,
                    NextRenewalDate = DateTime.UtcNow.AddDays(15),
                    PaymentCardOrMethod = "Visa",
                    AlertDaysBefore = 3,
                    IsActive = true,
                    Notes = "مضاف من الويب",
                    UpdatedAt = DateTime.UtcNow.AddMinutes(5),
                    CreatedAt = DateTime.UtcNow.AddMinutes(5)
                };
                var subPlan = SupabaseCloudService.ReconcileSubscriptions(syncDb, new[] { webSub }, DateTime.UtcNow.AddMinutes(-10));
                syncDb.SaveChanges();
                var subPlan2 = SupabaseCloudService.ReconcileSubscriptions(syncDb, new[] { webSub }, DateTime.UtcNow.AddMinutes(10));
                assert(subPlan.PulledCount == 1 && syncDb.SubscriptionItems.Any(s => s.Id == webSubId) && !subPlan2.IdsToPush.Contains(webSubId),
                    "F4-21 Bi-directional subscription reconcile pulls Web entries cleanly without churn",
                    $"Pulled={subPlan.PulledCount}");

                // F4-22: Custom invented email normalization (without confirmation) for admin/client/team
                var normAdminFull = SupabaseCloudService.NormalizeCustomPortalEmail("  Boss@MyAgency.COM ", "admin");
                var normShortAdmin = SupabaseCloudService.NormalizeCustomPortalEmail("zaid.boss", "admin");
                var normNoTldClient = SupabaseCloudService.NormalizeCustomPortalEmail("ahmad@office", "client");
                var normInvalid = SupabaseCloudService.NormalizeCustomPortalEmail("   ", "admin");
                assert(normAdminFull == "boss@myagency.com" &&
                       normShortAdmin == "zaid.boss@admin.agencyos.local" &&
                       normNoTldClient == "ahmad@office.local" &&
                       normInvalid == string.Empty,
                    "F4-22 Custom portal email normalization handles invented formats for all roles",
                    $"{normAdminFull} | {normShortAdmin} | {normNoTldClient}");

                // F4-23: Portal URL sanitization blocks javascript:/file: schemes and builds clean LAN URLs
                var safeLan = SupabaseCloudService.SanitizePortalUrl("http://192.168.1.26:5173/");
                var unsafeJs = SupabaseCloudService.SanitizePortalUrl("javascript:alert(1)");
                var lanUrl = SupabaseCloudService.BuildLanPortalUrl("192.168.1.26", 5173);
                assert(safeLan == "http://192.168.1.26:5173" &&
                       unsafeJs == string.Empty &&
                       lanUrl == "http://192.168.1.26:5173",
                    "F4-23 Portal URL sanitizer enforces http/https only and formats LAN URLs",
                    $"{safeLan} | {unsafeJs}");

                // F4-24: Cloud refresh session persistence seals tokens via DPAPI+AEAD (no plaintext leakage on disk)
                var persistSvc = new SupabaseCloudService(sec, new SecurityStorageOptions { PrimaryDirectory = pDir, ShadowDirectory = sDir });
                persistSvc.SetPersistedSessionForTest("secret-refresh-tok-999", Guid.NewGuid(), "admin@vivid.com");
                var sealFileText = File.ReadAllText(Path.Combine(pDir, "cloud_portal_config.seal"));
                var reloadedPersist = new SupabaseCloudService(sec, new SecurityStorageOptions { PrimaryDirectory = pDir, ShadowDirectory = sDir });
                assert(!sealFileText.Contains("secret-refresh-tok-999") &&
                       reloadedPersist.HasSavedSession &&
                       reloadedPersist.Config.RefreshToken == "secret-refresh-tok-999",
                    "F4-24 Cloud session RefreshToken persisted encrypted via DPAPI+AEAD",
                    $"HasSaved={reloadedPersist.HasSavedSession}");

                // F4-25: Vivid Pulse invite text & unread incoming chat counter for desktop alerts
                var inviteText = SupabaseCloudService.BuildPortalInviteText("خالد", "http://192.168.1.26:5173", "k@vivid.com", "Pass!123", "عميل");
                var adminId = Guid.NewGuid();
                var teamId = Guid.NewGuid();
                var unreadCount = SupabaseCloudService.CountUnreadIncomingMessages(
                    new[]
                    {
                        new CloudChatMessageDto { Id = Guid.NewGuid(), SenderId = adminId, Body = "hi" },
                        new CloudChatMessageDto { Id = Guid.NewGuid(), SenderId = teamId, Body = "msg 1" },
                        new CloudChatMessageDto { Id = Guid.NewGuid(), SenderId = teamId, Body = "msg 2" }
                    },
                    adminId);
                assert(inviteText.Contains("Vivid Pulse") && unreadCount == 2,
                    "F4-25 Vivid Pulse branding on invites & incoming team message counter works",
                    $"Unread={unreadCount}");

                // F4-26: Cloud sync skips unchanged table payloads cleanly across restarts
                var diffSvc = new SupabaseCloudService(sec, new SecurityStorageOptions { PrimaryDirectory = pDir, ShadowDirectory = sDir });
                var sampleRows = new[] { new { id = "1", name = "Client A", total = 1000m } };
                var firstPush = diffSvc.HasTablePayloadChanged("clients", sampleRows, out var hash1);
                diffSvc.MarkTablePayloadPushed("clients", hash1);
                var secondPushSame = diffSvc.HasTablePayloadChanged("clients", sampleRows, out _);
                var reloadedDiffSvc = new SupabaseCloudService(sec, new SecurityStorageOptions { PrimaryDirectory = pDir, ShadowDirectory = sDir });
                var thirdPushAfterReload = reloadedDiffSvc.HasTablePayloadChanged("clients", sampleRows, out _);
                var modifiedRows = new[] { new { id = "1", name = "Client A Updated", total = 1000m } };
                var fourthPushChanged = reloadedDiffSvc.HasTablePayloadChanged("clients", modifiedRows, out _);
                assert(firstPush && !secondPushSame && !thirdPushAfterReload && fourthPushChanged,
                    "F4-26 Cloud sync skips unchanged table payloads and detects mutations across restarts",
                    $"1st={firstPush}, 2nd={secondPushSame}, Reload={thirdPushAfterReload}, Changed={fourthPushChanged}");

                // F4-27: Rotated refresh token from Supabase is persisted immediately even if profiles check fails transiently (503)
                var rotPrimary = Path.Combine(tempDir, "rot_local");
                var rotShadow = Path.Combine(tempDir, "rot_roaming");
                var rotUserId = Guid.NewGuid();
                using var rotClient = new HttpClient(new StubRefreshHandler(rotUserId));
                var rotSvc = new SupabaseCloudService(sec, new SecurityStorageOptions { PrimaryDirectory = rotPrimary, ShadowDirectory = rotShadow }, rotClient);
                rotSvc.SetPersistedSessionForTest("old-rt-1", rotUserId, "admin@vivid.com");
                // Expire access token window so TryRestoreSessionAsync exercises refresh_token flow
                rotSvc.Config.TokenExpiresAtUtc = DateTime.UtcNow.AddMinutes(-10);
                rotSvc.SaveConfig(rotSvc.Config);
                var restoredOn503 = rotSvc.TryRestoreSessionAsync().GetAwaiter().GetResult();
                var reloadedRot = new SupabaseCloudService(sec, new SecurityStorageOptions { PrimaryDirectory = rotPrimary, ShadowDirectory = rotShadow });
                assert(!restoredOn503 && reloadedRot.Config.RefreshToken == "rotated-rt-2",
                    "F4-27 Rotated refresh token is persisted immediately despite transient profiles HTTP error",
                    $"Restored={restoredOn503}, Token={reloadedRot.Config.RefreshToken}");

                // F6-01 .. F6-04: Enrichments & Operations Hub TDD
                using var opDb = new AppDbContext(opts);
                var opClient = opDb.Clients.First();
                var opMember = opDb.TeamMembers.First(m => m.Role != RoleType.Admin);
                var opContract = new Contract
                {
                    ClientId = opClient.Id,
                    ContractNumber = "RET-2026-01",
                    Title = "إدارة حملات شهرية",
                    TotalAmount = 6000m,
                    IsRetainer = true,
                    BillingDay = 5,
                    NextBillingDate = new DateTime(2026, 11, 5),
                    Status = ContractStatus.Active
                };
                opDb.Contracts.Add(opContract);

                var opCheck = new BankCheck
                {
                    ClientId = opClient.Id,
                    ContractId = opContract.Id,
                    CheckNumber = "CHK-8844",
                    BankName = "بنك فلسطين",
                    Amount = 2500m,
                    DueDate = DateTime.Today.AddDays(1),
                    Status = CheckStatus.InVault
                };
                opDb.BankChecks.Add(opCheck);
                opDb.SaveChanges();

                var p1 = AgencyOperationsHelper.ClearCheckToPayment(opDb, opCheck);
                var p2 = AgencyOperationsHelper.ClearCheckToPayment(opDb, opCheck);
                opDb.SaveChanges();
                assert(p1 != null && p2 == null &&
                       opCheck.Status == CheckStatus.Cleared &&
                       opDb.PaymentRecords.Count(p => p.BankCheckId == opCheck.Id) == 1,
                    "F6-01 ClearCheckToPayment creates idempotent confirmed payment without duplicates",
                    $"First={p1 != null}, Second={p2 != null}");

                var timerTask = new TaskItem
                {
                    Title = "تصميم الهوية البصرية",
                    AssignedToUserId = opMember.Id,
                    ContractId = opContract.Id,
                    EstimatedHours = 10m,
                    ActualHoursSpent = 1.5m,
                    Status = TaskItemStatus.InProgress
                };
                var startUtc = DateTime.UtcNow.AddMinutes(-90);
                AgencyOperationsHelper.StartTaskStopwatch(timerTask, startUtc);
                var elapsedAdded = AgencyOperationsHelper.StopTaskStopwatch(timerTask, startUtc.AddMinutes(90));
                opDb.TaskItems.Add(timerTask);
                opDb.SaveChanges();
                var workloads = AgencyOperationsHelper.ComputeMemberWorkloads(
                    opDb.TeamMembers.AsNoTracking().ToList(),
                    opDb.TaskItems.AsNoTracking().ToList());
                assert(!timerTask.IsTimerRunning && Math.Round(elapsedAdded, 2) == 1.50m &&
                       Math.Round(timerTask.ActualHoursSpent, 2) == 3.00m &&
                       workloads.Any(w => w.MemberId == opMember.Id && w.EstimatedOpenHours >= 10m),
                    "F6-02 Stopwatch accumulates hours accurately and workload aggregates open hours",
                    $"Added={elapsedAdded}, Total={timerTask.ActualHoursSpent}");

                var monthlyPdf = new PdfReportService().GenerateMonthlyClientDigestPdf(
                    new AgencyDocumentInfo { AgencyName = "Vivid Pulse", AgencySlogan = "Brand. Strategy. Digital." },
                    opClient,
                    2026,
                    11,
                    new[] { timerTask },
                    new[] { p1! });
                var feed = AgencyOperationsHelper.BuildUnifiedActivityFeed(
                    new[] { timerTask },
                    new[] { p1! },
                    new[] { opCheck },
                    Array.Empty<CloudAdvanceRequestDto>(),
                    "رسالة من فريق التصميم");
                var pdfHeader = Encoding.ASCII.GetString(monthlyPdf, 0, Math.Min(4, monthlyPdf.Length));
                assert(pdfHeader == "%PDF" && monthlyPdf.Length > 1000 && feed.Count >= 3,
                    "F6-03 Monthly client digest generates valid PDF and unified activity feed aggregates events",
                    $"Header={pdfHeader}, Len={monthlyPdf.Length}, Feed={feed.Count}");

                AgencyOperationsHelper.AdvanceRetainerBillingDate(opContract);
                var lead = new LeadProposal
                {
                    FullName = "سامر عودة",
                    CompanyName = "شركة النور",
                    Phone = "0599112233",
                    Email = "samer@noor.ps",
                    ProjectTitle = "باقة إطلاق علامة تجارية",
                    ProposedAmount = 8500m,
                    Scope = "شعار + هوية + موقع",
                    Status = "approved"
                };
                var (convClient, convContract) = AgencyOperationsHelper.ConvertLeadToClientAndContract(lead);
                assert(opContract.NextBillingDate?.Month == 12 &&
                       opContract.NextBillingDate?.Day == 5 &&
                       lead.Status == "converted" &&
                       convContract.ClientId == convClient.Id &&
                       convContract.TrackingToken.Length >= 8,
                    "F6-04 Retainer advances next month accurately and LeadProposal converts cleanly to Client+Contract",
                    $"Next={opContract.NextBillingDate:yyyy-MM-dd}, LeadStatus={lead.Status}");

                // F6-05: Clean production DbInitializer seeds ONLY Admin row with zero demo data
                var cleanDbPath = Path.Combine(tempDir, "clean_prod.db");
                var cleanOpts = new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={cleanDbPath}").Options;
                using var cleanDb = new AppDbContext(cleanOpts);
                DbInitializer.Initialize(cleanDb, sec, seedDemoData: false);
                assert(cleanDb.TeamMembers.Count() == 1 &&
                       cleanDb.TeamMembers.Single().Role == RoleType.Admin &&
                       !cleanDb.Clients.Any() &&
                       !cleanDb.Contracts.Any() &&
                       !cleanDb.TaskItems.Any() &&
                       !cleanDb.BankChecks.Any() &&
                       !cleanDb.PaymentRecords.Any() &&
                       !cleanDb.VaultCredentials.Any(),
                    "F6-05 Clean production DbInitializer seeds Admin only without demo data",
                    $"Members={cleanDb.TeamMembers.Count()}, Clients={cleanDb.Clients.Count()}");
            }
            assert(RbacAuthorizationService.CanAccessTab(RoleType.Admin, "Finance"), "F4-02 Admin can access Finance", null);
            assert(!RbacAuthorizationService.CanAccessTab(RoleType.Developer, "Vault"), "F4-03 Developer DENIED access to Vault", null);
            assert(!RbacAuthorizationService.CanAccessTab(RoleType.Developer, "Finance"), "F4-04 Developer DENIED access to Finance", null);
            assert(!RbacAuthorizationService.CanAccessTab(RoleType.Developer, "Dashboard"), "F4-04b Developer DENIED financial Dashboard", null);
            assert(!RbacAuthorizationService.CanAccessTab(RoleType.Designer, "Checks"), "F4-05 Designer DENIED access to Checks", null);
            assert(RbacAuthorizationService.CanAccessTab(RoleType.Developer, "Tasks"), "F4-06 Developer allowed Tasks", null);
            assert(RbacAuthorizationService.CanAccessTab(RoleType.ProjectManager, "Contracts"), "F4-07 ProjectManager allowed Contracts", null);
            assert(!RbacAuthorizationService.CanAccessTab(RoleType.ProjectManager, "Vault"), "F4-08 ProjectManager DENIED Vault", null);
            assert(!RbacAuthorizationService.CanAccessSettingsSection(RoleType.Developer, "security"), "F4-09 Non-Admin DENIED security settings tab", null);
            assert(RbacAuthorizationService.CanAccessSettingsSection(RoleType.Admin, "security"), "F4-10 Admin allowed security settings tab", null);

            using (var db = new AppDbContext(opts))
            {
                var teamAuth = new TeamAuthService(sec, dbPath);
                var dev = db.TeamMembers.First(m => m.Role == RoleType.Developer);

                // Non-admin cannot set team PIN!
                var nonAdminSet = teamAuth.SetMemberAccessPin(dev.Id, "741963", RoleType.Developer);
                assert(!nonAdminSet.Success, "F4-11 Non-Admin forbidden from setting member PIN", null);

                // Weak PIN blocked
                var weakSet = teamAuth.SetMemberAccessPin(dev.Id, "123456", RoleType.Admin);
                assert(!weakSet.Success, "F4-12 Team member PIN rejects weak 123456", null);

                // Admin sets custom PIN -> Developer logs in!
                var validSet = teamAuth.SetMemberAccessPin(dev.Id, "741963", RoleType.Admin);
                assert(validSet.Success, "F4-13 Admin assigns PBKDF2 PIN for team member", validSet.Message);

                var badLogin = teamAuth.AuthenticateMember(dev.Id, "000000");
                assert(!badLogin.Success, "F4-14 Wrong team PIN rejected", null);

                var okLogin = teamAuth.AuthenticateMember(dev.Id, "741963");
                assert(okLogin.Success && okLogin.Member?.Id == dev.Id, "F4-15 Valid team PIN authenticates developer cleanly", okLogin.Message);

                // Deactivated member cannot log in
                dev.IsActive = false;
                db.SaveChanges();
                var inactiveLogin = teamAuth.AuthenticateMember(dev.Id, "741963");
                assert(!inactiveLogin.Success, "F4-16 Inactive team member denied login", null);
            }

            // -----------------------------------------------------------------
            // Feature 5: Smart WhatsApp Check/Debt Alerts & Client Portal HTML Export
            // -----------------------------------------------------------------
            {
                var testClient = new Client { FullName = "م. كريم <script>alert(1)</script>", CompanyName = "شركة المستقبل", Phone = "0591234567" };
                var testCheck = new BankCheck
                {
                    CheckNumber = "CHK-9081",
                    BankName = "بنك فلسطين",
                    Amount = 4500m,
                    DueDate = DateTime.Today.AddDays(2),
                    Status = CheckStatus.InVault,
                    Client = testClient
                };

                var dueMsg = WhatsAppService.GenerateCheckDueReminderMessage(testClient, testCheck);
                assert(dueMsg.Contains("CHK-9081") && dueMsg.Contains("بنك فلسطين"),
                    "F5-01 Check due reminder contains check number and bank", null);

                var bouncedMsg = WhatsAppService.GenerateCheckBouncedAlertMessage(testClient, testCheck);
                assert(bouncedMsg.Contains("مرتجع") && bouncedMsg.Contains("CHK-9081"),
                    "F5-02 Check bounced alert contains clear Arabic notice", null);

                var contract = new Contract
                {
                    ContractNumber = "CNT-2026-777",
                    Title = "تطوير منصة <img src=x onerror=alert(1)>",
                    TotalAmount = 10000m,
                    Client = testClient,
                    GeneratedTasks = new List<TaskItem>
                    {
                        new() { Title = "المرحلة الأولى", Status = TaskItemStatus.Completed, ActualHoursSpent = 99 }
                    },
                    Payments = new List<PaymentRecord>
                    {
                        new() { Amount = 5000m, Method = PaymentMethod.BankTransfer, PaymentDate = DateTime.Today }
                    }
                };

                var exportSvc = new ClientPortalExportService();
                var html = exportSvc.GenerateStandaloneHtml(contract, new AgencyDocumentInfo { AgencyName = "Agency OS" });
                assert(!html.Contains("<script>alert(1)</script>") && !html.Contains("<img src=x onerror=alert(1)>"),
                    "F5-03 Standalone portal HTML neutralizes XSS via HTML encoding", null);
                assert(html.Contains("CNT-2026-777") && html.Contains("100%") && html.Contains("5,000"),
                    "F5-04 Standalone portal HTML includes contract number, progress, and payment summary", null);

                // F6-06: Primary portal domain is https://vivid-pulsee.netlify.app across Desktop, Portal, and Installer
                var rootDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
                var cfgDefault = new CloudPortalConfig();
                var urlFiles = new[]
                {
                    Path.Combine(rootDir, "src", "AgencyManager.Infrastructure", "Services", "SupabaseCloudService.cs"),
                    Path.Combine(rootDir, "src", "AgencyManager.Shared", "Pages", "CloudAdminView.razor"),
                    Path.Combine(rootDir, "src", "AgencyManager.Shared", "Pages", "ContractsView.razor"),
                    Path.Combine(rootDir, "installer", "VividPulseSetup.iss"),
                    Path.Combine(rootDir, "installer", "README_INSTALL.txt"),
                    Path.Combine(rootDir, "web-portal", "index.html"),
                    Path.Combine(rootDir, "scratch", "og-render.html"),
                };
                var allHaveNewUrl = cfgDefault.WebPortalBaseUrl == "https://vivid-pulsee.netlify.app" &&
                    urlFiles.All(f => File.Exists(f) &&
                        File.ReadAllText(f).Contains("https://vivid-pulsee.netlify.app", StringComparison.OrdinalIgnoreCase) &&
                        !File.ReadAllText(f).Contains("vivid-pulse.netlify.app", StringComparison.OrdinalIgnoreCase));
                assert(allHaveNewUrl,
                    "F6-06 All Desktop, Portal, OG card, and Installer sources point to https://vivid-pulsee.netlify.app",
                    $"DefaultUrl={cfgDefault.WebPortalBaseUrl}");

                // F6-07: Desktop CSS prevents invisible/transparent-until-hover action, confirm, and save buttons
                var themeCssPath = Path.Combine(rootDir, "src", "AgencyManager.Shared", "wwwroot", "css", "agency-theme.css");
                var themeCss = File.ReadAllText(themeCssPath);
                var hasBtnDangerRule = themeCss.Contains(".btn-danger {") && !themeCss.Contains(".btn-danger-ghost {\r\n    background-color: transparent;") && !themeCss.Contains(".btn-danger-ghost {\n    background-color: transparent;");
                var hasNoTransparentGhostBtn = !System.Text.RegularExpressions.Regex.IsMatch(
                    themeCss,
                    @"\.(btn-ghost|btn-danger-ghost|btn-outline)\s*\{[^}]*background-color:\s*transparent");
                var hasLightScheme = themeCss.Contains("color-scheme: light;");
                assert(hasBtnDangerRule && hasNoTransparentGhostBtn && hasLightScheme,
                    "F6-07 Desktop CSS enforces solid visible resting button styles and light color-scheme",
                    $"Danger={hasBtnDangerRule}, NoTransGhost={hasNoTransparentGhostBtn}, Light={hasLightScheme}");

                // F7-01..F7-10: Strict Financial Accounting, Cross-Table Reconciliation & Ledger Tests
                {
                    var ledgerClientA = new Client { Id = Guid.NewGuid(), FullName = "عميل أ" };
                    var ledgerClientB = new Client { Id = Guid.NewGuid(), FullName = "عميل ب" };
                    var activeC = new Contract { Id = Guid.NewGuid(), ClientId = ledgerClientA.Id, ContractNumber = "C-1", Title = "نشط", TotalAmount = 10000m, Status = ContractStatus.Active, StartDate = DateTime.Now.AddDays(-10) };
                    var cancelledC = new Contract { Id = Guid.NewGuid(), ClientId = ledgerClientA.Id, ContractNumber = "C-2", Title = "ملغي", TotalAmount = 8000m, Status = ContractStatus.Cancelled, StartDate = DateTime.Now.AddDays(-5) };
                    ledgerClientA.Contracts.Add(activeC);
                    ledgerClientA.Contracts.Add(cancelledC);
                    var payA = new PaymentRecord { Id = Guid.NewGuid(), ClientId = ledgerClientA.Id, ContractId = activeC.Id, Amount = 10000m, IsConfirmed = true };
                    ledgerClientA.Payments.Add(payA);
                    activeC.Payments.Add(payA);

                    assert(ledgerClientA.TotalAgreedDeals == 10000m && ledgerClientA.BalanceDue == 0m && cancelledC.RemainingBalance == 0m,
                        "F7-01 Cancelled contracts excluded from Client TotalAgreedDeals, BalanceDue, and Contract RemainingBalance",
                        $"Agreed={ledgerClientA.TotalAgreedDeals}, Due={ledgerClientA.BalanceDue}, CancelledRem={cancelledC.RemainingBalance}");

                    // F7-02: General (ContractId == null) payments FIFO allocation across contracts
                    var fifoC1 = new Contract { Id = Guid.NewGuid(), ClientId = ledgerClientB.Id, ContractNumber = "B-1", Title = "أول", TotalAmount = 6000m, Status = ContractStatus.Active, StartDate = DateTime.Now.AddDays(-20), CreatedAt = DateTime.Now.AddDays(-20) };
                    var fifoC2 = new Contract { Id = Guid.NewGuid(), ClientId = ledgerClientB.Id, ContractNumber = "B-2", Title = "ثان", TotalAmount = 4000m, Status = ContractStatus.Active, StartDate = DateTime.Now.AddDays(-5), CreatedAt = DateTime.Now.AddDays(-5) };
                    var genPay = new PaymentRecord { Id = Guid.NewGuid(), ClientId = ledgerClientB.Id, ContractId = null, Amount = 8500m, IsConfirmed = true, PaymentDate = DateTime.Now };
                    var fifoLedger = FinancialLedgerService.Compute(
                        new[] { ledgerClientA, ledgerClientB },
                        new[] { activeC, cancelledC, fifoC1, fifoC2 },
                        new[] { payA, genPay });

                    var f1 = fifoLedger.GetContract(fifoC1.Id);
                    var f2 = fifoLedger.GetContract(fifoC2.Id);
                    var bSum = fifoLedger.GetClient(ledgerClientB.Id);
                    assert(f1.EffectivePaid == 6000m && f1.RemainingBalance == 0m && f2.EffectivePaid == 2500m && f2.RemainingBalance == 1500m && bSum.OutstandingDebt == 1500m,
                        "F7-02 Unallocated (ContractId=null) payments reconcile FIFO across client contracts to exact remaining debt",
                        $"C1={f1.EffectivePaid}/{f1.RemainingBalance}, C2={f2.EffectivePaid}/{f2.RemainingBalance}, Debt={bSum.OutstandingDebt}");

                    // F7-03: Contract payment overflow spills cleanly into remaining client contracts
                    var ovC1 = new Contract { Id = Guid.NewGuid(), ClientId = ledgerClientB.Id, ContractNumber = "O-1", Title = "زائد", TotalAmount = 3000m, Status = ContractStatus.Active, StartDate = DateTime.Now.AddDays(-10) };
                    var ovC2 = new Contract { Id = Guid.NewGuid(), ClientId = ledgerClientB.Id, ContractNumber = "O-2", Title = "مكمل", TotalAmount = 4000m, Status = ContractStatus.Active, StartDate = DateTime.Now.AddDays(-2) };
                    var ovPay = new PaymentRecord { Id = Guid.NewGuid(), ClientId = ledgerClientB.Id, ContractId = ovC1.Id, Amount = 5000m, IsConfirmed = true };
                    var ovLedger = FinancialLedgerService.Compute(new[] { ledgerClientB }, new[] { ovC1, ovC2 }, new[] { ovPay });
                    assert(ovLedger.GetContract(ovC1.Id).RemainingBalance == 0m && ovLedger.GetContract(ovC2.Id).EffectivePaid == 2000m && ovLedger.GetContract(ovC2.Id).RemainingBalance == 2000m,
                        "F7-03 Direct overpayment on one contract overflows into next open contract of same client",
                        $"C2Paid={ovLedger.GetContract(ovC2.Id).EffectivePaid}, C2Rem={ovLedger.GetContract(ovC2.Id).RemainingBalance}");

                    // F7-04: Overpaid client credit must NEVER mask or reduce another client's debt
                    var creditClient = new Client { Id = Guid.NewGuid(), FullName = "دائن" };
                    var debtorClient = new Client { Id = Guid.NewGuid(), FullName = "مدين" };
                    var debtorCtr = new Contract { Id = Guid.NewGuid(), ClientId = debtorClient.Id, Title = "دين", TotalAmount = 10000m, Status = ContractStatus.Active };
                    var creditPay = new PaymentRecord { Id = Guid.NewGuid(), ClientId = creditClient.Id, Amount = 5000m, IsConfirmed = true };
                    var debtorPay = new PaymentRecord { Id = Guid.NewGuid(), ClientId = debtorClient.Id, ContractId = debtorCtr.Id, Amount = 4000m, IsConfirmed = true };
                    var crossAgency = FinancialLedgerService.Compute(new[] { creditClient, debtorClient }, new[] { debtorCtr }, new[] { creditPay, debtorPay });
                    assert(crossAgency.TotalOutstandingDebt == 6000m && crossAgency.TotalAdvanceCredit == 5000m && crossAgency.TotalConfirmedPaid == 9000m,
                        "F7-04 Client advance credit isolated from hiding other clients' outstanding receivables",
                        $"Debt={crossAgency.TotalOutstandingDebt}, Credit={crossAgency.TotalAdvanceCredit}");

                    // F7-05: Cross-client mismatched ContractId defense & DB repair + Bounced check reversal
                    var f7DbPath = Path.Combine(tempDir, "f7_reconcile.db");
                    var f7Opts = new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={f7DbPath}").Options;
                    using var f7Db = new AppDbContext(f7Opts);
                    DbInitializer.Initialize(f7Db, sec, seedDemoData: false);

                    var cX = new Client { FullName = "عميل س" };
                    var cY = new Client { FullName = "عميل ص" };
                    var ctrX = new Contract { ClientId = cX.Id, ContractNumber = "X-1", Title = "عقد س", TotalAmount = 5000m, Status = ContractStatus.Active };
                    var ctrY = new Contract { ClientId = cY.Id, ContractNumber = "Y-1", Title = "عقد ص", TotalAmount = 5000m, Status = ContractStatus.Active };
                    var crossPay = new PaymentRecord { ClientId = cY.Id, ContractId = ctrX.Id, Amount = 2000m, IsConfirmed = true }; // Cross-client corruption!
                    var chkToBounce = new BankCheck { ClientId = cX.Id, ContractId = ctrX.Id, CheckNumber = "BNC-9", BankName = "بنك", Amount = 3000m, Status = CheckStatus.InVault };
                    f7Db.Clients.AddRange(cX, cY);
                    f7Db.Contracts.AddRange(ctrX, ctrY);
                    f7Db.PaymentRecords.Add(crossPay);
                    f7Db.BankChecks.Add(chkToBounce);
                    f7Db.SaveChanges();

                    // Guard at read time BEFORE repair
                    var guarded = FinancialLedgerService.Compute(
                        f7Db.Clients.AsNoTracking().ToList(),
                        f7Db.Contracts.AsNoTracking().ToList(),
                        f7Db.PaymentRecords.AsNoTracking().ToList());
                    assert(guarded.GetContract(ctrX.Id).RemainingBalance == 5000m && guarded.GetContract(ctrY.Id).RemainingBalance == 3000m,
                        "F7-05a Cross-client ContractId rejected in ledger computation so ClientY payment credits ClientY only",
                        $"XRem={guarded.GetContract(ctrX.Id).RemainingBalance}, YRem={guarded.GetContract(ctrY.Id).RemainingBalance}");

                    // DB self-heal fixes mismatched link
                    var repaired = AgencyOperationsHelper.RepairFinancialIntegrity(f7Db);
                    f7Db.SaveChanges();
                    var reloadedCrossPay = f7Db.PaymentRecords.AsNoTracking().First(p => p.Id == crossPay.Id);
                    assert(repaired >= 1 && reloadedCrossPay.ContractId == null,
                        "F7-05b RepairFinancialIntegrity clears cross-client ContractId safely",
                        $"Repaired={repaired}, ContractId={reloadedCrossPay.ContractId}");

                    // F7-06: Clear then Bounce check cleanly reverses the generated PaymentRecord
                    var clearedPay = AgencyOperationsHelper.ClearCheckToPayment(f7Db, chkToBounce);
                    f7Db.SaveChanges();
                    assert(clearedPay != null && f7Db.PaymentRecords.Any(p => p.BankCheckId == chkToBounce.Id && p.IsConfirmed),
                        "F7-06a Clearing check creates confirmed linked payment", null);
                    AgencyOperationsHelper.BounceCheckWithReversal(f7Db, chkToBounce, "رصيد غير كاف");
                    f7Db.SaveChanges();
                    var reversedStillConfirmed = f7Db.PaymentRecords.Any(p => p.BankCheckId == chkToBounce.Id && p.IsConfirmed);
                    assert(chkToBounce.Status == CheckStatus.Bounced && !reversedStillConfirmed,
                        "F7-06b Bouncing previously cleared check reverses confirmed payment cleanly",
                        $"Status={chkToBounce.Status}, StillConfirmed={reversedStillConfirmed}");

                    // F7-07: Payroll ignores inactive members, previous months' advances, and non-salary expenses
                    var refDate = new DateTime(2026, 11, 20);
                    var activeMem = new TeamMember { FullName = "نشط", Role = RoleType.Developer, MonthlyRateOrSalary = 7000m, IsActive = true };
                    var inactiveMem = new TeamMember { FullName = "معطل", Role = RoleType.Designer, MonthlyRateOrSalary = 5000m, IsActive = false };
                    var payrollSummary = FinancialLedgerService.ComputePayrollSummary(
                        new[] { activeMem, inactiveMem },
                        new[]
                        {
                            new CompanyExpense { TeamMemberId = activeMem.Id, Category = ExpenseCategory.TeamSalaryOrAdvance, Amount = 1000m, ExpenseDate = new DateTime(2026, 11, 5) },
                            new CompanyExpense { TeamMemberId = activeMem.Id, Category = ExpenseCategory.TeamSalaryOrAdvance, Amount = 2000m, ExpenseDate = new DateTime(2026, 10, 15) },
                            new CompanyExpense { TeamMemberId = activeMem.Id, Category = ExpenseCategory.OfficeAndEquipment, Amount = 500m, ExpenseDate = new DateTime(2026, 11, 10) }
                        },
                        refDate.Year,
                        refDate.Month);
                    assert(payrollSummary.TotalActiveSalaries == 7000m && payrollSummary.CurrentMonthAdvances == 1000m && payrollSummary.NetRemainingPayable == 6000m,
                        "F7-07 Monthly payroll isolates current-month salary advances from equipment purchases, prior months, and inactive staff",
                        $"Salaries={payrollSummary.TotalActiveSalaries}, Adv={payrollSummary.CurrentMonthAdvances}, Net={payrollSummary.NetRemainingPayable}");

                    // F7-08: Zaid tool execution links checks & payments to client contracts accurately & reflects in Overview + Snapshot
                    var zaidFinExec = new ZaidToolExecutor(f7Db, new PdfReportService(), new AgencyDocumentInfo { AgencyName = "Vivid" });
                    var zChkRes = zaidFinExec.ExecuteToolCallAsync("add_check", JsonSerializer.SerializeToElement(new
                    {
                        client_id = cX.Id,
                        check_number = "CHK-Z-77",
                        bank_name = "بنك فلسطين",
                        amount = 3000m
                    }), RoleType.Admin).GetAwaiter().GetResult();
                    var savedZChk = f7Db.BankChecks.AsNoTracking().First(c => c.CheckNumber == "CHK-Z-77");
                    var zOvRes = zaidFinExec.ExecuteToolCallAsync("get_agency_overview", JsonSerializer.SerializeToElement(new { }), RoleType.Admin).GetAwaiter().GetResult();
                    var zDebt = ((JsonElement)zOvRes.Payload!).GetProperty("outstanding_debt_ils").GetDecimal();
                    var zSnap = ZaidAiService.BuildLiveWorkspaceSnapshotAsync(f7Db).GetAwaiter().GetResult();
                    assert(zChkRes.Executed && savedZChk.ContractId == ctrX.Id && zDebt == 8000m && zSnap.Contains("متبقي="),
                        "F7-08 ZaidToolExecutor auto-links check to client's open contract and computes exact outstanding debt in Overview & Snapshot",
                        $"LinkedCtr={savedZChk.ContractId}, ExpectedCtr={ctrX.Id}, Debt={zDebt}");

                    var pendingClr = zaidFinExec.ExecuteToolCallAsync("manage_check", JsonSerializer.SerializeToElement(new { action = "clear", check_number = "CHK-Z-77" }), RoleType.Admin).GetAwaiter().GetResult();
                    var confirmClr = zaidFinExec.ConfirmPendingActionAsync(pendingClr.PendingAction!, RoleType.Admin).GetAwaiter().GetResult();
                    var zOvAfter = zaidFinExec.ExecuteToolCallAsync("get_agency_overview", JsonSerializer.SerializeToElement(new { }), RoleType.Admin).GetAwaiter().GetResult();
                    var zDebtAfter = ((JsonElement)zOvAfter.Payload!).GetProperty("outstanding_debt_ils").GetDecimal();
                    assert(confirmClr.Executed && zDebtAfter == 5000m,
                        "F7-08b Confirming linked check clearance reduces agency outstanding debt identically (8000 -> 5000)",
                        $"DebtAfter={zDebtAfter}");

                    // F7-09: VAT breakdown uses MidpointRounding.AwayFromZero without 0.01 drift
                    var (netVat, vatAmt) = PdfReportService.CalculateVatBreakdown(116.05m, 16m);
                    assert(netVat + vatAmt == 116.05m && netVat == 100.04m && vatAmt == 16.01m,
                        "F7-09 VAT breakdown sums back to exact gross shekels using AwayFromZero rounding",
                        $"Net={netVat}, Vat={vatAmt}");

                    // F7-10: Shared UI views and Zaid services integrate FinancialLedgerService + ChangeTracker.Clear
                    var dashboardSrc = File.ReadAllText(Path.Combine(rootDir, "src", "AgencyManager.Shared", "Pages", "DashboardView.razor"));
                    var clientsSrc = File.ReadAllText(Path.Combine(rootDir, "src", "AgencyManager.Shared", "Pages", "ClientsView.razor"));
                    var contractsSrc = File.ReadAllText(Path.Combine(rootDir, "src", "AgencyManager.Shared", "Pages", "ContractsView.razor"));
                    var portalSrc = File.ReadAllText(Path.Combine(rootDir, "src", "AgencyManager.Shared", "Pages", "ClientPortalView.razor"));
                    assert(dashboardSrc.Contains("FinancialLedgerService") && dashboardSrc.Contains("ChangeTracker.Clear()") &&
                           clientsSrc.Contains("FinancialLedgerService") && clientsSrc.Contains("ChangeTracker.Clear()") &&
                           contractsSrc.Contains("FinancialLedgerService") && contractsSrc.Contains("ChangeTracker.Clear()") &&
                           portalSrc.Contains("FinancialLedgerService"),
                        "F7-10 Core UI pages use FinancialLedgerService and ChangeTracker.Clear for 100% consistent live balances",
                        null);
                }
            }
        }
        finally
        {
            try
            {
                SqliteConnection.ClearAllPools();
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
            catch { }
        }
    }

    private sealed class StubRefreshHandler(Guid userId) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (path.EndsWith("/auth/v1/token", StringComparison.OrdinalIgnoreCase))
            {
                var payload = System.Text.Json.JsonSerializer.Serialize(new
                {
                    access_token = "new-tok",
                    refresh_token = "rotated-rt-2",
                    expires_in = 3600,
                    user = new { id = userId.ToString("D"), email = "admin@vivid.com" }
                });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }
}
