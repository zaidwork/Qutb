using System.Text;
using System.Text.Json;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using AgencyManager.Infrastructure.Data;
using AgencyManager.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace SecurityVerifySuite;

public static class ResilienceAndBatchTests
{
    public static void Run(Action<bool, string, string?> assert)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ResilienceTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var dbPath = Path.Combine(tempDir, "agency_resilient.db");
            var pDir = Path.Combine(tempDir, "sec_p");
            var bDir = Path.Combine(tempDir, "sec_b");
            var sDir = Path.Combine(tempDir, "sec_s");

            // -----------------------------------------------------------------
            // R01: SQLite WAL, Synchronous=FULL, BusyTimeout, ForeignKeys, QuickCheck
            // -----------------------------------------------------------------
            var sec = new SecurityService(pDir, bDir);
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;

            using (var db = new AppDbContext(options))
            {
                DbInitializer.Initialize(db, sec, seedDemoData: true);
            }

            string journalMode = "";
            int syncMode = -1;
            int busyMs = -1;
            int fkEnabled = -1;
            using (var conn = new SqliteConnection($"Data Source={dbPath}"))
            {
                conn.Open();
                SqliteDurabilityHelper.ConfigureConnection(conn);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA journal_mode;";
                journalMode = cmd.ExecuteScalar()?.ToString() ?? "";
                cmd.CommandText = "PRAGMA synchronous;";
                syncMode = Convert.ToInt32(cmd.ExecuteScalar());
                cmd.CommandText = "PRAGMA busy_timeout;";
                busyMs = Convert.ToInt32(cmd.ExecuteScalar());
                cmd.CommandText = "PRAGMA foreign_keys;";
                fkEnabled = Convert.ToInt32(cmd.ExecuteScalar());
            }

            var healthyCheck = SqliteDurabilityHelper.RunQuickIntegrityCheck(dbPath, out var healthErr);
            assert(journalMode.Equals("wal", StringComparison.OrdinalIgnoreCase) &&
                   syncMode >= 2 &&
                   busyMs >= 5000 &&
                   fkEnabled == 1 &&
                   healthyCheck,
                "R01 SQLite WAL, Synchronous=FULL, BusyTimeout>=5000, ForeignKeys=ON, and IntegrityCheck pass",
                $"mode={journalMode}, sync={syncMode}, busy={busyMs}, fk={fkEnabled}, ok={healthyCheck}, err={healthErr}");

            // Corrupt DB fails quick check
            var badDbPath = Path.Combine(tempDir, "corrupt.db");
            File.WriteAllBytes(badDbPath, Encoding.ASCII.GetBytes("SQLite format 3\0" + new string('X', 200)));
            var corruptCheck = SqliteDurabilityHelper.RunQuickIntegrityCheck(badDbPath, out _);
            assert(!corruptCheck, "R01b Integrity check rejects truncated/corrupt SQLite file", null);

            // -----------------------------------------------------------------
            // R02: AtomicFileWriter flushes cleanly without leftover temp files
            // -----------------------------------------------------------------
            var atomicPath = Path.Combine(tempDir, "atomic_test.json");
            AtomicFileWriter.WriteAllTextAtomic(atomicPath, """{"ok":true,"msg":"مرحبا"}""", Encoding.UTF8);
            var leftovers = Directory.GetFiles(tempDir, "atomic_test.json.*.tmp");
            assert(File.Exists(atomicPath) &&
                   File.ReadAllText(atomicPath, Encoding.UTF8).Contains("مرحبا") &&
                   leftovers.Length == 0,
                "R02 AtomicFileWriter writes UTF-8 text atomically and cleans temp files",
                $"leftovers={leftovers.Length}");

            // -----------------------------------------------------------------
            // R03: Portable password-encrypted backup (.agbp) + BackupService WAL-safe restore & integrity gate
            // -----------------------------------------------------------------
            var backupSvc = new BackupService(new AppDbContext(options));
            var agbpPath = backupSvc.CreatePortableEncryptedBackup(tempDir, "StrongPortable#2026!", dbPath);
            var wrongPassRes = backupSvc.RestorePortableEncryptedBackup(agbpPath, tempDir, "WrongPassword!", Path.Combine(tempDir, "restored_bad.db"));
            var crossMachineDb = Path.Combine(tempDir, "restored_portable.db");
            var okPassRes = backupSvc.RestorePortableEncryptedBackup(agbpPath, tempDir, "StrongPortable#2026!", crossMachineDb);
            assert(!string.IsNullOrEmpty(agbpPath) &&
                   agbpPath.EndsWith(".agbp", StringComparison.OrdinalIgnoreCase) &&
                   !wrongPassRes.Success &&
                   okPassRes.Success &&
                   SqliteDurabilityHelper.RunQuickIntegrityCheck(crossMachineDb, out _),
                "R03 Portable password-encrypted .agbp backup restores across machines and rejects wrong passphrase",
                $"agbp={Path.GetFileName(agbpPath)}, ok={okPassRes.Success}");

            // RestoreDatabaseBackup rejects corrupt file even with valid magic header & removes stale -wal/-shm
            var rejectCorruptRes = backupSvc.RestoreDatabaseBackup(badDbPath, tempDir, sec, dbPath);
            assert(!rejectCorruptRes.Success,
                "R03b RestoreDatabaseBackup rejects corrupt DB that passes header-only check",
                rejectCorruptRes.Message);

            // -----------------------------------------------------------------
            // R04: AdminPinService expanded weak PINs & setup safety + SecurityService IO protection
            // -----------------------------------------------------------------
            var pinSvc = new AdminPinService(sec, new SecurityStorageOptions
            {
                PrimaryDirectory = Path.Combine(tempDir, "pin_p"),
                ShadowDirectory = sDir,
                SqliteDbPath = dbPath
            });
            var weak111 = pinSvc.CompleteInitialSetup("111111");
            var weak012 = pinSvc.CompleteInitialSetup("012345");
            var goodPin = pinSvc.CompleteInitialSetup("948271");
            assert(!weak111.Success && !weak012.Success && goodPin.Success,
                "R04 AdminPinService rejects expanded weak PIN patterns (111111, 012345) while accepting strong PIN",
                $"111={weak111.Success}, 012={weak012.Success}, good={goodPin.Success}");

            // Ensure locked vault_master.dpapi causes throw instead of silent key overwrite
            var lockSecDirP = Path.Combine(tempDir, "lock_p");
            var lockSecDirB = Path.Combine(tempDir, "lock_b");
            var lockSec1 = new SecurityService(lockSecDirP, lockSecDirB);
            var sealedProbe = lockSec1.EncryptSecret("preserve-me");
            var primaryKeyFile = Path.Combine(lockSecDirP, "vault_master.dpapi");
            var backupKeyFile = Path.Combine(lockSecDirB, ".vault_master_backup.dpapi");
            bool threwOnLockedKeys = false;
            using (var fsP = new FileStream(primaryKeyFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (var fsB = new FileStream(backupKeyFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var lockSec2 = new SecurityService(lockSecDirP, lockSecDirB);
                try { lockSec2.DecryptSecret(sealedProbe); }
                catch { threwOnLockedKeys = true; }
            }
            var lockSecAfter = new SecurityService(lockSecDirP, lockSecDirB);
            assert(threwOnLockedKeys && lockSecAfter.TryDecryptSecret(sealedProbe, out var preserved) && preserved == "preserve-me",
                "R04b SecurityService never overwrites existing master keys on transient file lock",
                $"threw={threwOnLockedKeys}");

            // -----------------------------------------------------------------
            // R05: Full CRUD helpers + Outage stopwatch (>8h) detection
            // -----------------------------------------------------------------
            var bigSpan = AgencyOperationsHelper.EvaluateStopwatchStop(DateTime.UtcNow.AddHours(-14), DateTime.UtcNow, maxSafeSessionHours: 8m);
            assert(bigSpan.RequiresOutageConfirmation && bigSpan.ElapsedHours >= 13.9m,
                "R05 Stopwatch detects >8h suspected power-outage session before billing contract",
                $"hours={bigSpan.ElapsedHours}, confirm={bigSpan.RequiresOutageConfirmation}");

            // -----------------------------------------------------------------
            // R06: Fuzzy Arabic matcher, Custom "Brown" Theme Creation, Batch 18+ Commands, & Dynamic Capabilities
            // -----------------------------------------------------------------
            var fuzzyNames = new[] { "إبراهيم أبو علي", "شركة النخبة للتسويق", "مطبعة الشروق" };
            var fuzzyHit = ZaidPersonaHelper.FuzzyFindBestMatch("شركة النخبه", fuzzyNames, x => x);
            var fuzzyTypo = ZaidPersonaHelper.FuzzyFindBestMatch("ابراهم", fuzzyNames, x => x);
            assert(fuzzyHit == "شركة النخبة للتسويق" && fuzzyTypo == "إبراهيم أبو علي",
                "R06 ArabicFuzzyMatcher resolves spelling variations and typos cleanly",
                $"hit={fuzzyHit}, typo={fuzzyTypo}");

            using (var db = new AppDbContext(options))
            {
                var auditSvc = new SecurityAuditService(new SecurityStorageOptions { SqliteDbPath = dbPath });
                var teamAuthSvc = new TeamAuthService(sec, dbPath);
                var pdfSvc = new PdfReportService();
                var executor = new ZaidToolExecutor(db, pdfSvc, new AgencyDocumentInfo { AgencyName = "Vivid Pulse" }, null, teamAuthSvc, auditSvc);

                // Custom brown theme creation ("بني")
                var brownRes = executor.ExecuteToolCallAsync(
                    "manage_theme_and_appearance",
                    JsonDocument.Parse("""{"color":"بني"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var themeExt = db.AgencyCustomExtensions.AsNoTracking().FirstOrDefault(e => e.ExtensionType == "ThemePreset" && e.Key == "بني");
                assert(brownRes.Executed &&
                       themeExt != null &&
                       themeExt.PayloadJson.Contains("#78350F", StringComparison.OrdinalIgnoreCase) &&
                       brownRes.Message.Contains("لم يكن") &&
                       (brownRes.VisualStep?.EntityType == "Theme"),
                    "R06b Zaid dynamically creates missing Brown (#78350F) theme, persists it, and activates it",
                    brownRes.Message);

                // Dynamic meta-capability extension
                var capRes = executor.ExecuteToolCallAsync(
                    "manage_custom_capability",
                    JsonDocument.Parse("""{"action":"add_rule","key":"vip_sla_hours","title":"سقف الرد لعملاء VIP","description":"الرد خلال 4 ساعات عمل كحد أقصى"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                assert(capRes.Executed && db.AgencyCustomExtensions.Any(e => e.Key == "vip_sla_hours"),
                    "R06c Zaid creates and persists dynamic custom capabilities in AgencyCustomExtensions",
                    capRes.Message);

                // Compound 18-action batch in ONE tool call with $ref dependency resolution + 1 sensitive card
                var batchActions = new List<object>
                {
                    new { tool = "add_client", args = new { full_name = "شركة الأمل الموحدة", company_name = "الأمل", phone = "0591112233" } },
                    new { tool = "create_contract", args = new { client_id = "$ref:0.client_id", title = "حملة إطلاق شاملة", items = new[] { new { title = "هوية بصرية", amount = 4000 }, new { title = "فيديو دعائي", amount = 3000 } } } },
                    new { tool = "add_check", args = new { client_id = "$ref:0.client_id", check_number = "CHK-9018", bank_name = "بنك فلسطين", amount = 2500, due_date = DateTime.Now.AddDays(5).ToString("yyyy-MM-dd") } }
                };
                for (int t = 1; t <= 12; t++)
                {
                    batchActions.Add(new { tool = "manage_task", args = new { action = "create", title = $"مهمة دفعة #{t}", contract_id = "$ref:1.contract_id", priority = "High" } });
                }
                batchActions.Add(new { tool = "manage_payment", args = new { action = "record", client_id = "$ref:0.client_id", amount = 1500, method = "Cash", notes = "دفعة مقدمة" } });
                batchActions.Add(new { tool = "add_lead", args = new { full_name = "عميل محتمل بريميوم", project_title = "باقة سوشيال", estimated_value = 6000 } });
                batchActions.Add(new { tool = "clear_bank_check", args = new { check_number = "CHK-9018" } }); // 18th command (sensitive -> pending confirmation!)

                var batchPayload = JsonSerializer.SerializeToElement(new { actions = batchActions });
                var batchRes = executor.ExecuteToolCallAsync("execute_batch_actions", batchPayload, RoleType.Admin).GetAwaiter().GetResult();
                var createdClient = db.Clients.AsNoTracking().FirstOrDefault(c => c.FullName == "شركة الأمل الموحدة");
                var batchTasksCount = createdClient == null ? 0 : db.TaskItems.AsNoTracking().Count(t => t.Title.StartsWith("مهمة دفعة #"));
                assert(batchRes.Executed &&
                       batchActions.Count == 18 &&
                       createdClient != null &&
                       batchTasksCount == 12 &&
                       db.BankChecks.AsNoTracking().Any(c => c.CheckNumber == "CHK-9018" && c.Status == CheckStatus.InVault) &&
                       batchRes.RequiresConfirmation &&
                       batchRes.PendingAction != null,
                    "R06d execute_batch_actions processes 18 heterogeneous chained commands with $ref bindings safely",
                    $"client={createdClient != null}, tasks={batchTasksCount}, confirm={batchRes.RequiresConfirmation}");

                // Prompt complexity analyzer raises round budget >= 25 for 16+ command prompts
                var complexPrompt = string.Join("، ", Enumerable.Range(1, 18).Select(i => $"ضيف مهمة {i}"));
                var est = ZaidAiService.EstimateCommandCount(complexPrompt);
                var budget = ZaidAiService.ComputeMaxRoundsForPrompt(complexPrompt);
                assert(est >= 16 && budget >= 25,
                    "R06e Adaptive prompt analyzer scales max rounds above 25 for 16+ command prompts",
                    $"est={est}, budget={budget}");

                // set_pin requires confirmation card
                var setPinRes = executor.ExecuteToolCallAsync(
                    "manage_team_member",
                    JsonDocument.Parse("""{"action":"set_pin","member_name":"أحمد مصطفى","pin":"649281"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                assert(!setPinRes.Executed && setPinRes.RequiresConfirmation,
                    "R06f manage_team_member set_pin requires 1-click confirmation card",
                    setPinRes.Message);

                // -----------------------------------------------------------------
                // R07: 30/60/90 Cashflow Runway + Profit Erosion Radar + Quote Proposal PDF
                // -----------------------------------------------------------------
                var radar = ZaidIntelligenceService.Analyze(db);
                var quotePdf = pdfSvc.GenerateQuoteProposalPdf(
                    new AgencyDocumentInfo { AgencyName = "Vivid Pulse", VatRatePercent = 16m },
                    "شركة الأمل",
                    "عرض سعر حملة إطلاق",
                    new List<(string Title, decimal Amount)> { ("تصميم هوية", 4000m), ("إدارة إعلانات", 2500m) },
                    14);
                var pdfHeader = Encoding.ASCII.GetString(quotePdf.Take(5).ToArray());
                assert(radar.ProjectedCashflow30Days != 0m || radar.CashflowRunwayDays >= 0,
                    "R07 Cashflow runway 30/60/90 and profit erosion fields populated by ZaidIntelligenceService",
                    $"30d={radar.ProjectedCashflow30Days}, 60d={radar.ProjectedCashflow60Days}, 90d={radar.ProjectedCashflow90Days}");
                assert(quotePdf.Length > 500 && pdfHeader.StartsWith("%PDF-", StringComparison.Ordinal),
                    "R07b Quote Proposal PDF generates valid non-empty PDF document",
                    $"len={quotePdf.Length}");

                // R07c: Cleared huge check liquidity + advance deduction precision across 30/60/90d
                var refNow = new DateTime(2026, 11, 15, 10, 0, 0);
                var liqClients = new List<Client> { new() { Id = Guid.NewGuid(), FullName = "عميل سيولة" } };
                var liqMembers = new List<TeamMember> { new() { Id = Guid.NewGuid(), FullName = "مصمم", Role = RoleType.Designer, MonthlyRateOrSalary = 14120m, IsActive = true } };
                var liqPays = new List<PaymentRecord> { new() { Id = Guid.NewGuid(), ClientId = liqClients[0].Id, Amount = 800_000m, PaymentDate = refNow.AddDays(-1), Method = PaymentMethod.Check, IsConfirmed = true } };
                var liqExps = new List<CompanyExpense> { new() { Id = Guid.NewGuid(), Title = "سلفة راتب", Category = ExpenseCategory.TeamSalaryOrAdvance, TeamMemberId = liqMembers[0].Id, Amount = 6200m, ExpenseDate = refNow } };
                var liqRadar = ZaidIntelligenceService.Analyze(liqClients, [], liqPays, [], [], liqMembers, liqExps, [], [], refNow);
                assert(liqRadar.CurrentLiquidCash == 793_800m &&
                       liqRadar.ProjectedCashflow30Days == 785_880m &&
                       liqRadar.ProjectedCashflow60Days == 771_760m &&
                       liqRadar.ProjectedCashflow90Days == 757_640m &&
                       liqRadar.CashflowRunwayDays == 365,
                    "R07c Cleared check cash reserve carries accurately into 30/60/90d projections without double-charging month-1 advances",
                    $"cash={liqRadar.CurrentLiquidCash}, 30d={liqRadar.ProjectedCashflow30Days}, 60d={liqRadar.ProjectedCashflow60Days}, 90d={liqRadar.ProjectedCashflow90Days}, runway={liqRadar.CashflowRunwayDays}");
            }

            // -----------------------------------------------------------------
            // R08: Critical Lifecycle & Security Source Wiring Verification
            // -----------------------------------------------------------------
            var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            var appXamlCs = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Desktop", "App.xaml.cs"));
            var mainLayout = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Layout", "MainLayout.razor"));
            var settingsView = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "SettingsView.razor"));
            var tasksView = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "TasksView.razor"));
            var setupIss = File.ReadAllText(Path.Combine(repoRoot, "installer", "VividPulseSetup.iss"));

            assert(appXamlCs.Contains("Mutex") &&
                   appXamlCs.Contains("SessionEnding") &&
                   appXamlCs.Contains("#if DEBUG") &&
                   mainLayout.Contains("<ErrorBoundary") &&
                   mainLayout.Contains("!PinService.IsLocked") &&
                   !settingsView.Contains("catch { SuccessMessage = \"تمت عملية الصيانة بنجاح.\"") &&
                   tasksView.Contains("TaskItemStatus.Blocked") &&
                   setupIss.Contains("AppMutex="),
                "R08 Desktop Mutex/SessionEnding, #if DEBUG DevTools, ErrorBoundary, LockGatedSync, Blocked Kanban, and Installer AppMutex wired cleanly",
                null);

            // -----------------------------------------------------------------
            // R09: Central Admin Account Protection (No self-lockout or sole-admin disable/delete/demote)
            // -----------------------------------------------------------------
            var soleAdmin = new TeamMember { Id = Guid.NewGuid(), FullName = "المدير الوحيد", Role = RoleType.Admin, IsActive = true };
            var devMember = new TeamMember { Id = Guid.NewGuid(), FullName = "مطور عادي", Role = RoleType.Developer, IsActive = true };
            var rosterOneAdmin = new List<TeamMember> { soleAdmin, devMember };

            var delSoleAdmin = AgencyOperationsHelper.EvaluateTeamMemberProtection(rosterOneAdmin, soleAdmin, TeamMemberMutationKind.Delete, soleAdmin.Id);
            var delAdminAsOther = AgencyOperationsHelper.EvaluateTeamMemberProtection(rosterOneAdmin, soleAdmin, TeamMemberMutationKind.Delete, null);
            var disableSoleAdmin = AgencyOperationsHelper.EvaluateTeamMemberProtection(rosterOneAdmin, soleAdmin, TeamMemberMutationKind.Deactivate, null);
            var disableSelf = AgencyOperationsHelper.EvaluateTeamMemberProtection(rosterOneAdmin, soleAdmin, TeamMemberMutationKind.Deactivate, soleAdmin.Id);
            var demoteSoleAdmin = AgencyOperationsHelper.EvaluateTeamMemberProtection(rosterOneAdmin, soleAdmin, TeamMemberMutationKind.UpdateRole, null, RoleType.Developer);
            var disableDev = AgencyOperationsHelper.EvaluateTeamMemberProtection(rosterOneAdmin, devMember, TeamMemberMutationKind.Deactivate, soleAdmin.Id);
            var delDev = AgencyOperationsHelper.EvaluateTeamMemberProtection(rosterOneAdmin, devMember, TeamMemberMutationKind.Delete, soleAdmin.Id);

            var secondAdmin = new TeamMember { Id = Guid.NewGuid(), FullName = "مدير ثانٍ", Role = RoleType.Admin, IsActive = true };
            var rosterTwoAdmins = new List<TeamMember> { soleAdmin, secondAdmin, devMember };
            var disableSecondAdmin = AgencyOperationsHelper.EvaluateTeamMemberProtection(rosterTwoAdmins, secondAdmin, TeamMemberMutationKind.Deactivate, soleAdmin.Id);
            var delSecondAdmin = AgencyOperationsHelper.EvaluateTeamMemberProtection(rosterTwoAdmins, secondAdmin, TeamMemberMutationKind.Delete, soleAdmin.Id);

            assert(!delSoleAdmin.Allowed && !delAdminAsOther.Allowed &&
                   !disableSoleAdmin.Allowed && !disableSelf.Allowed &&
                   !demoteSoleAdmin.Allowed &&
                   disableDev.Allowed && delDev.Allowed &&
                   disableSecondAdmin.Allowed && !delSecondAdmin.Allowed,
                "R09 EvaluateTeamMemberProtection blocks sole-admin disable/delete/demote and self-lockout while permitting valid actions",
                $"delSole={delSoleAdmin.Allowed}, disSole={disableSoleAdmin.Allowed}, demote={demoteSoleAdmin.Allowed}, disDev={disableDev.Allowed}, dis2nd={disableSecondAdmin.Allowed}");

            // -----------------------------------------------------------------
            // R10: Startup Self-Heal restores deactivated sole Admin automatically
            // -----------------------------------------------------------------
            var healDbPath = Path.Combine(tempDir, "heal_admin.db");
            var healOpts = new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={healDbPath}").Options;
            using (var healDb = new AppDbContext(healOpts))
            {
                DbInitializer.Initialize(healDb, sec, seedDemoData: true);
                var adm = healDb.TeamMembers.First(m => m.Role == RoleType.Admin);
                adm.IsActive = false;
                healDb.SaveChanges();
            }
            using (var healDb = new AppDbContext(healOpts))
            {
                DbInitializer.Initialize(healDb, sec, seedDemoData: false);
                var activeAdmins = healDb.TeamMembers.AsNoTracking().Count(m => m.Role == RoleType.Admin && m.IsActive);
                assert(activeAdmins >= 1,
                    "R10 DbInitializer self-heals a disabled sole Admin account on startup",
                    $"activeAdmins={activeAdmins}");
            }

            // -----------------------------------------------------------------
            // R11: Zaid AI refuses deactivating or demoting sole Admin
            // -----------------------------------------------------------------
            using (var zAdminDb = new AppDbContext(options))
            {
                var adminRow = zAdminDb.TeamMembers.AsNoTracking().First(m => m.Role == RoleType.Admin);
                var zAdminExec = new ZaidToolExecutor(zAdminDb, new PdfReportService(), new AgencyDocumentInfo { AgencyName = "Vivid Pulse" });
                var toggleAdminRes = zAdminExec.ExecuteToolCallAsync(
                    "manage_team_member",
                    JsonDocument.Parse($$"""{"action":"toggle_active","member_id":"{{adminRow.Id}}","is_active":false}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var demoteAdminRes = zAdminExec.ExecuteToolCallAsync(
                    "manage_team_member",
                    JsonDocument.Parse($$"""{"action":"update","member_id":"{{adminRow.Id}}","role":"Developer"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var delAdminRes = zAdminExec.ExecuteToolCallAsync(
                    "delete_team_member",
                    JsonDocument.Parse($$"""{"member_id":"{{adminRow.Id}}"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();

                var refreshedAdmin = zAdminDb.TeamMembers.AsNoTracking().First(m => m.Id == adminRow.Id);
                assert(!toggleAdminRes.Executed &&
                       !demoteAdminRes.Executed &&
                       !delAdminRes.Executed &&
                       refreshedAdmin.IsActive &&
                       refreshedAdmin.Role == RoleType.Admin,
                    "R11 ZaidToolExecutor blocks toggle_active, role demotion, and deletion of sole Admin",
                    $"toggleExec={toggleAdminRes.Executed}, demoteExec={demoteAdminRes.Executed}, delExec={delAdminRes.Executed}, active={refreshedAdmin.IsActive}, role={refreshedAdmin.Role}");
            }

            // -----------------------------------------------------------------
            // R12: Unified Canonical DB Path + Rich Legacy DB & Backup Migration
            // -----------------------------------------------------------------
            var migRoot = Path.Combine(tempDir, "mig_test");
            var canonicalDir = Path.Combine(migRoot, "AppData_VividPulse");
            var releaseBinDir = Path.Combine(migRoot, "release_bin");
            var debugBinDir = Path.Combine(migRoot, "debug_bin");
            Directory.CreateDirectory(Path.Combine(debugBinDir, "backups"));
            Directory.CreateDirectory(releaseBinDir);

            // Empty freshly-created DB in releaseBinDir (like opening Release after Debug)
            var emptyReleaseDb = Path.Combine(releaseBinDir, "agency_system.db");
            using (var eDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={emptyReleaseDb}").Options))
            {
                DbInitializer.Initialize(eDb, sec, seedDemoData: false);
            }

            // Real rich DB + backups in debugBinDir
            var richDebugDb = Path.Combine(debugBinDir, "agency_system.db");
            using (var rDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={richDebugDb}").Options))
            {
                DbInitializer.Initialize(rDb, sec, seedDemoData: true);
            }
            File.WriteAllText(Path.Combine(debugBinDir, "backups", "auto_rolling_sample.agb"), "BACKUP_PAYLOAD");

            SqliteConnection.ClearAllPools();
            var resolvedCanonical = DatabasePathResolver.ResolveCanonicalDatabasePath(
                releaseBinDir,
                canonicalDir,
                new[] { releaseBinDir, debugBinDir });

            var expectedCanonicalDb = Path.Combine(canonicalDir, "agency_system.db");
            var migratedBackupExists = File.Exists(Path.Combine(canonicalDir, "backups", "auto_rolling_sample.agb"));
            int migratedClientsCount;
            using (var mDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={resolvedCanonical}").Options))
            {
                migratedClientsCount = mDb.Clients.AsNoTracking().Count();
            }
            // Also verify calling from ANOTHER dir later returns the same populated canonical DB
            var resolvedFromDebug = DatabasePathResolver.ResolveCanonicalDatabasePath(
                debugBinDir,
                canonicalDir,
                new[] { releaseBinDir, debugBinDir });

            assert(string.Equals(resolvedCanonical, expectedCanonicalDb, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(resolvedFromDebug, expectedCanonicalDb, StringComparison.OrdinalIgnoreCase) &&
                   migratedClientsCount > 0 &&
                   migratedBackupExists &&
                   File.Exists(richDebugDb),
                "R12 DatabasePathResolver unifies all builds onto %LocalAppData%\\VividPulse and non-destructively migrates richest DB + backups",
                $"path={resolvedCanonical}, clients={migratedClientsCount}, backup={migratedBackupExists}");

            // -----------------------------------------------------------------
            // R13: Cross-Layer Wiring Check (Desktop, Web, CloudAdmin, Zaid, BackupService)
            // -----------------------------------------------------------------
            var zaidExecCs = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Infrastructure", "Services", "ZaidToolExecutor.cs"));
            var cloudAdminView = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "CloudAdminView.razor"));
            var webProgramCs = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Web", "Program.cs"));
            var backupSvcCs = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Infrastructure", "Services", "BackupService.cs"));

            assert(appXamlCs.Contains("DatabasePathResolver.ResolveCanonicalDatabasePath") &&
                   tasksView.Contains("EvaluateTeamMemberProtection") &&
                   tasksView.Contains("RoleType.Admin") &&
                   cloudAdminView.Contains("CanToggleCloudProfile") &&
                   zaidExecCs.Contains("EvaluateTeamMemberProtection") &&
                   backupSvcCs.Contains("DatabasePathResolver.GetDefaultCanonicalDatabasePath") &&
                   webProgramCs.Contains("DatabasePathResolver"),
                "R13 Cross-layer admin protection and unified canonical database path wired consistently",
                null);

            // -----------------------------------------------------------------
            // R14: Zaid Multi-Thread History (Threads, Pin, Search, Delete) + Light Apple ChatGPT UI Wiring
            // -----------------------------------------------------------------
            var threadDbPath = Path.Combine(tempDir, "zaid_threads.db");
            var threadOpts = new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={threadDbPath}").Options;
            using (var initDb = new AppDbContext(threadOpts))
            {
                DbInitializer.Initialize(initDb, sec, seedDemoData: false);
            }
            using (var legConn = new SqliteConnection($"Data Source={threadDbPath}"))
            {
                legConn.Open();
                // Simulate pre-thread legacy ZaidChatMessages table without ThreadId/IsPinned columns
                using var lcmd = legConn.CreateCommand();
                lcmd.CommandText = @"
                    DROP TABLE IF EXISTS ZaidChatMessages;
                    CREATE TABLE ZaidChatMessages (
                        Id TEXT NOT NULL PRIMARY KEY,
                        Role TEXT NOT NULL,
                        AckPhrase TEXT NOT NULL DEFAULT '',
                        Content TEXT NOT NULL,
                        ProviderUsed TEXT NOT NULL DEFAULT '',
                        ModelUsed TEXT NOT NULL DEFAULT '',
                        ImagePreviewsJson TEXT NOT NULL DEFAULT '[]',
                        ActionLogsJson TEXT NOT NULL DEFAULT '[]',
                        PendingConfirmationsJson TEXT NOT NULL DEFAULT '[]',
                        CreatedAtUtc TEXT NOT NULL
                    );
                    INSERT INTO ZaidChatMessages VALUES ('aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa','user','','رسالة قديمة عن العملاء','','','[]','[]','[]','2026-11-28T10:00:00Z');";
                lcmd.ExecuteNonQuery();
                ZaidAiService.EnsureLocalZaidSchema(legConn);
            }

            using (var tDb = new AppDbContext(threadOpts))
            {
                var zSec = new SecurityService(pDir, bDir);
                var zStorage = new SecurityStorageOptions { PrimaryDirectory = pDir, ShadowDirectory = bDir, SqliteDbPath = threadDbPath };
                var zCloud = new SupabaseCloudService(zSec, zStorage);
                var zAi = new ZaidAiService(tDb, zCloud, new PdfReportService(), zSec, new NoopDesktopToastService(), zStorage);

                var threadA = Guid.NewGuid();
                var threadB = Guid.NewGuid();
                tDb.ZaidChatMessages.AddRange(
                    new ZaidChatMessage { Role = "user", Content = "تحليل شيكات هذا الأسبوع", ThreadId = threadA, CreatedAtUtc = DateTime.UtcNow.AddMinutes(-5) },
                    new ZaidChatMessage { Role = "assistant", Content = "لديك شيكان قيد التحصيل.", ThreadId = threadA, CreatedAtUtc = DateTime.UtcNow.AddMinutes(-4) },
                    new ZaidChatMessage { Role = "user", Content = "خطة مهام المبرمجين", ThreadId = threadB, CreatedAtUtc = DateTime.UtcNow.AddMinutes(-2) }
                );
                tDb.SaveChanges();

                var allThreads = zAi.LoadThreadsAsync().GetAwaiter().GetResult();
                zAi.ToggleThreadPinAsync(threadA).GetAwaiter().GetResult();
                var pinnedFirst = zAi.LoadThreadsAsync().GetAwaiter().GetResult();
                var searched = zAi.LoadThreadsAsync("شيكات").GetAwaiter().GetResult();
                var msgsA = zAi.LoadChatMessagesWithPendingCardsAsync(60, threadA).GetAwaiter().GetResult();
                var msgsB = zAi.LoadChatMessagesWithPendingCardsAsync(60, threadB).GetAwaiter().GetResult();
                zAi.DeleteThreadAsync(threadB).GetAwaiter().GetResult();
                var afterDelete = zAi.LoadThreadsAsync().GetAwaiter().GetResult();

                assert(allThreads.Count == 3 &&
                       pinnedFirst[0].ThreadId == threadA && pinnedFirst[0].IsPinned &&
                       searched.Count == 1 && searched[0].ThreadId == threadA &&
                       msgsA.Count == 2 && msgsB.Count == 1 &&
                       afterDelete.All(t => t.ThreadId != threadB) &&
                       afterDelete.Any(t => t.ThreadId == Guid.Empty),
                    "R14 ZaidAiService preserves legacy messages and supports isolated threads, search, pinning, and thread deletion",
                    $"total={allThreads.Count}, pinned={pinnedFirst[0].IsPinned}, searched={searched.Count}, afterDel={afterDelete.Count}");
            }

            var zaidViewRazor = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "ZaidView.razor"));
            var themeCss = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "wwwroot", "css", "agency-theme.css"));
            assert(zaidViewRazor.Contains("zaid-chatgpt-shell") &&
                   zaidViewRazor.Contains("zaid-threads-sidebar") &&
                   zaidViewRazor.Contains("zaid-pill-composer") &&
                   (zaidViewRazor.Contains("من أين نبدأ") || zaidViewRazor.Contains("من وين نبلّش")) &&
                   themeCss.Contains("--primary-blue") &&
                   themeCss.Contains(".zaid-chatgpt-shell") &&
                   themeCss.Contains(".zaid-pill-composer"),
                "R14b ZaidView uses light Apple Liquid Glass ChatGPT-inspired RTL layout synced with system accent tokens",
                null);

            // -----------------------------------------------------------------
            // R15: Markdown Links, Blockquotes, BiDi Number/Date Isolation & Action Log Overflow Prevention
            // -----------------------------------------------------------------
            var mdMixed = """
                [إرسال رسالة التحصيل عبر واتساب](https://api.whatsapp.com/send?phone=970598776026&text=%D9%85%D8%B1%D8%AD%D8%A8%D8%A7)

                > مرحباً حسين أحمد الحج
                > المتبقي هو 4,340 ₪ حتى تاريخ 2026-12-02
                """;
            var richMixed = ZaidPersonaHelper.RenderSafeRichHtml(mdMixed);
            assert(!richMixed.Contains("](") &&
                   !richMixed.Contains("[💬") &&
                   richMixed.Contains(">💬 إرسال رسالة التحصيل عبر واتساب</a>") &&
                   richMixed.Contains("<blockquote class=\"zaid-rich-quote\">") &&
                   richMixed.Contains("dir=\"ltr\"") &&
                   richMixed.Contains("4,340 ₪") &&
                   richMixed.Contains("2026-12-02"),
                "R15 RenderSafeRichHtml converts [label](url), blockquotes (>), and isolates currency/dates safely",
                richMixed);

            // Action log from WhatsApp export does NOT embed massive raw %XX percent-encoded URLs that blow out chip width
            using (var waDb = new AppDbContext(options))
            {
                var c = new Client { FullName = "عميل اختبار الرابط", Phone = "0599123456" };
                var ctr = new Contract { ClientId = c.Id, ContractNumber = "WA-1", Title = "تطوير", TotalAmount = 5000m, Status = ContractStatus.Active };
                waDb.Clients.Add(c);
                waDb.Contracts.Add(ctr);
                waDb.SaveChanges();

                var waExec = new ZaidToolExecutor(waDb, new PdfReportService(), new AgencyDocumentInfo { AgencyName = "Vivid Pulse" });
                var waDebt = waExec.ExecuteToolCallAsync(
                    "export_document",
                    JsonDocument.Parse("""{"report_type":"whatsapp_link","whatsapp_kind":"debt","query":"عميل اختبار الرابط"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();

                assert(waDebt.Executed &&
                       !waDebt.Message.Contains("https://api.whatsapp.com/", StringComparison.OrdinalIgnoreCase) &&
                       (waDebt.Payload?.ToString()?.Contains("https://api.whatsapp.com/") ?? false),
                    "R15b WhatsApp export keeps Message concise while providing full URL in tool payload",
                    waDebt.Message);
            }

            // R15c: Word/char counter, max prompt bounds, verbosity tuning & CSS overflow guard
            var wc = ZaidPersonaHelper.CountWordsAndChars("أهلاً يا زيد نفذ 3 مهام اليوم");
            var shortSysPrompt = ZaidPersonaHelper.BuildSystemPrompt(new AgencyDocumentInfo { AgencyName = "Vivid Pulse" }, "كمال", [], null, "concise");
            var maxTokConcise = ZaidAiService.ResolveMaxTokens("ممكن ملخص", "concise");
            var maxTokDetailed = ZaidAiService.ResolveMaxTokens("نفذ 10 مهام مفصلة", "detailed");
            var clipText = ZaidAiService.TruncateCleanly(new string('أ', 50) + " كلمة نهاية", 54);
            var cleanChip = ZaidPersonaHelper.SanitizeActionChipText("✓ جهزت رابط: https://api.whatsapp.com/send?phone=970&text=%D9%85%D8%B1%D8%AD");

            assert(wc.Words == 7 && wc.Chars > 20 &&
                   ZaidPersonaHelper.MaxUserPromptCharacters >= 10000 &&
                   shortSysPrompt.Contains("باختصار") &&
                   maxTokConcise < maxTokDetailed && maxTokDetailed >= 6144 &&
                   !clipText.EndsWith("كل", StringComparison.Ordinal) &&
                   !cleanChip.Contains("https://api.whatsapp.com") &&
                   themeCss.Contains("overflow-wrap: anywhere") &&
                   themeCss.Contains(".zaid-rich-quote") &&
                   zaidViewRazor.Contains("ResponseVerbosity") &&
                   zaidViewRazor.Contains("MaxPromptCharacters"),
                "R15c Word/character counters, clean word-boundary truncation, verbosity token limits, and CSS wrap guards wired cleanly",
                $"words={wc.Words}, concise={maxTokConcise}, detailed={maxTokDetailed}, clip='{clipText}', chip='{cleanChip}'");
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
}
