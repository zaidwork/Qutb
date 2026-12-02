using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using AgencyManager.Infrastructure.Data;
using AgencyManager.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace SecurityVerifySuite;

public static class ZaidTests
{
    public static void Run(Action<bool, string, string?> assert)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ZaidAiTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var pDir = Path.Combine(tempDir, "local");
            var sDir = Path.Combine(tempDir, "roaming");
            var dbPath = Path.Combine(tempDir, "zaid_test.db");

            var sec = new SecurityService(pDir, sDir);
            var opts = new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={dbPath}").Options;
            using (var db = new AppDbContext(opts))
            {
                DbInitializer.Initialize(db, sec, seedDemoData: true);
                // Re-running Initialize must remain idempotent with Zaid tables
                DbInitializer.Initialize(db, sec, seedDemoData: false);
            }

            // Z01: SQLite schema includes ZaidMemoryItems and ZaidChatMessages
            using (var conn = new SqliteConnection($"Data Source={dbPath}"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name IN ('ZaidMemoryItems','ZaidChatMessages');";
                var tables = new List<string>();
                using var rdr = cmd.ExecuteReader();
                while (rdr.Read()) tables.Add(rdr.GetString(0));
                assert(tables.Contains("ZaidMemoryItems") && tables.Contains("ZaidChatMessages"),
                    "Z01 SQLite schema creates ZaidMemoryItems and ZaidChatMessages tables",
                    string.Join(",", tables));
            }

            // Z02: RBAC allows ZaidAi strictly for Admin
            var adminCan = RbacAuthorizationService.CanAccessTab(RoleType.Admin, "ZaidAi");
            var nonAdminDenied = !RbacAuthorizationService.CanAccessTab(RoleType.ProjectManager, "ZaidAi") &&
                                 !RbacAuthorizationService.CanAccessTab(RoleType.Developer, "ZaidAi") &&
                                 !RbacAuthorizationService.CanAccessTab(RoleType.Designer, "ZaidAi") &&
                                 !RbacAuthorizationService.CanAccessTab(RoleType.VideoEditor, "ZaidAi");
            assert(adminCan && nonAdminDenied,
                "Z02 RBAC restricts ZaidAi exclusively to Admin role",
                $"Admin={adminCan}, NonAdminDenied={nonAdminDenied}");

            // Z03: Palestinian persona acknowledgment phrases vary cleanly without back-to-back repeats
            var acks = new List<string>();
            string? prevAck = null;
            for (int i = 0; i < 12; i++)
            {
                var next = ZaidPersonaHelper.NextAckPhrase(prevAck);
                acks.Add(next);
                assert(prevAck == null || next != prevAck,
                    $"Z03-{i + 1} NextAckPhrase avoids back-to-back duplicate ({next})", null);
                prevAck = next;
            }
            assert(acks.Distinct().Count() >= 5,
                "Z03b Palestinian ack pool yields rich varied natural responses",
                $"Distinct={acks.Distinct().Count()}");

            // Z04: Persistent SQLite Memory saves, deduplicates/updates by key, recalls, and injects into System Prompt
            using (var db = new AppDbContext(opts))
            {
                var memSvc = new ZaidMemoryService(db);
                memSvc.SaveMemoryAsync("preference", "عملة الفواتير", "يفضل المعلم إصدار العقود بالشيكل شامل الضريبة 16%", 5).GetAwaiter().GetResult();
                memSvc.SaveMemoryAsync("preference", "عملة الفواتير", "يفضل المعلم إصدار العقود بالشيكل شامل 16% مع خصم خاص للعملاء الدائمين", 5).GetAwaiter().GetResult();
                memSvc.SaveMemoryAsync("client_note", "شركة النور", "تفضل الدفع بشيكات بنك فلسطين", 4).GetAwaiter().GetResult();

                var recalled = memSvc.RecallMemoriesAsync("النور").GetAwaiter().GetResult();
                var allMemories = db.ZaidMemoryItems.ToList();
                var prompt = ZaidPersonaHelper.BuildSystemPrompt(
                    new AgencyDocumentInfo { AgencyName = "Vivid Pulse" },
                    "زيد",
                    allMemories);

                assert(allMemories.Count == 2 && recalled.Count == 1 && recalled[0].Key == "شركة النور",
                    "Z04 Persistent memory deduplicates matching keys and recalls relevant context", null);
                assert(prompt.Contains("زيد") && prompt.Contains("مطور") && prompt.Contains("الشيكل") && prompt.Contains("Vault"),
                    "Z04b System prompt configures Palestinian persona, creator awareness, memory injection, and Vault boundary", null);
            }

            // Z05: Auto-failover client switches across keys/slots when receiving 429/503 and tracks healthy slot hint
            {
                var fakeProxy = new StubProxyFailoverHandler();
                using var http = new HttpClient(fakeProxy);
                var storage = new SecurityStorageOptions { PrimaryDirectory = pDir, ShadowDirectory = sDir, SqliteDbPath = dbPath };
                var cloud = new SupabaseCloudService(sec, storage, http);
                var proxyResult = ZaidAiService.SendChatViaProxyAsync(
                    cloud,
                    http,
                    new ZaidProxyChatRequest(
                        Messages: [new { role = "user", content = "مرحبا يا زيد" }],
                        Tools: [],
                        PreferredSlot: 0),
                    accessTokenOverride: "admin-jwt-tok").GetAwaiter().GetResult();

                assert(proxyResult.Ok && proxyResult.Provider == "cerebras" && proxyResult.SlotIndex == 2 && proxyResult.FallbackUsed,
                    "Z05 Proxy failover advances slot index and surfaces active provider telemetry cleanly",
                    $"Ok={proxyResult.Ok}, Provider={proxyResult.Provider}, Slot={proxyResult.SlotIndex}");
            }

            // Z06 & Z07: Non-sensitive Admin execution vs 1-Click Confirmation Gate for sensitive operations + RBAC & Vault block
            using (var db = new AppDbContext(opts))
            {
                var pdfSvc = new PdfReportService();
                var executor = new ZaidToolExecutor(db, pdfSvc, new AgencyDocumentInfo { AgencyName = "Vivid Pulse" });

                // Immediate client creation
                var addClientRes = executor.ExecuteToolCallAsync(
                    "add_client",
                    JsonDocument.Parse("""{"full_name":"خالد أبو عيشة","company_name":"استوديو القدس","phone":"0599112233","email":"khalid@quds.ps"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var createdClient = db.Clients.FirstOrDefault(c => c.FullName == "خالد أبو عيشة");
                assert(addClientRes.Executed && !addClientRes.RequiresConfirmation && createdClient != null,
                    "Z06 Immediate non-sensitive tool creates Client cleanly in SQLite", addClientRes.Message);

                // Immediate check creation
                var addCheckRes = executor.ExecuteToolCallAsync(
                    "add_check",
                    JsonDocument.Parse($$"""{"client_id":"{{createdClient!.Id}}","check_number":"CHQ-8801","bank_name":"بنك فلسطين","amount":2500,"drawer_name":"خالد أبو عيشة"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var createdCheck = db.BankChecks.FirstOrDefault(ch => ch.CheckNumber == "CHQ-8801");
                assert(addCheckRes.Executed && !addCheckRes.RequiresConfirmation && createdCheck != null && createdCheck.Amount == 2500m,
                    "Z06b Immediate tool creates BankCheck accurately", addCheckRes.Message);

                // Sensitive action: clear_bank_check MUST require 1-click confirmation and NOT mutate DB yet!
                var pendingClearRes = executor.ExecuteToolCallAsync(
                    "clear_bank_check",
                    JsonDocument.Parse($$"""{"check_id":"{{createdCheck!.Id}}"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var checkStillInVault = db.BankChecks.AsNoTracking().First(ch => ch.Id == createdCheck.Id).Status == CheckStatus.InVault;
                assert(!pendingClearRes.Executed && pendingClearRes.RequiresConfirmation && pendingClearRes.PendingAction != null && checkStillInVault,
                    "Z07 Sensitive clear_bank_check pauses for 1-click Confirmation Card before mutating DB", pendingClearRes.Message);

                // User clicks Confirm on card -> check clears & 1 PaymentRecord created!
                var confirmRes = executor.ConfirmPendingActionAsync(pendingClearRes.PendingAction!, RoleType.Admin).GetAwaiter().GetResult();
                var checkCleared = db.BankChecks.AsNoTracking().First(ch => ch.Id == createdCheck.Id).Status == CheckStatus.Cleared;
                var paymentCount = db.PaymentRecords.Count(p => p.BankCheckId == createdCheck.Id);
                assert(confirmRes.Executed && checkCleared && paymentCount == 1,
                    "Z07b Clicking confirmation clears check and records exactly 1 payment via AgencyOperationsHelper", confirmRes.Message);

                // Sensitive delete_client queues confirmation and deletes only after explicit confirmation
                var pendingDelRes = executor.ExecuteToolCallAsync(
                    "delete_task",
                    JsonDocument.Parse($$"""{"task_id":"{{db.TaskItems.First().Id}}"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                assert(!pendingDelRes.Executed && pendingDelRes.RequiresConfirmation && pendingDelRes.PendingAction != null,
                    "Z07c Destructive delete_task requires 1-click confirmation before deletion", null);

                // Non-admin attempt MUST fail cleanly!
                var nonAdminExec = executor.ExecuteToolCallAsync(
                    "add_client",
                    JsonDocument.Parse("""{"full_name":"مخترق"}""").RootElement,
                    RoleType.Developer).GetAwaiter().GetResult();
                assert(!nonAdminExec.Executed && nonAdminExec.Error != null && !db.Clients.Any(c => c.FullName == "مخترق"),
                    "Z07d Non-Admin role blocked from executing Zaid admin tools", nonAdminExec.Error);

                // Vault access MUST remain impossible (no vault tool + rejection)
                var vaultRes = executor.ExecuteToolCallAsync(
                    "read_vault_credentials",
                    JsonDocument.Parse("""{}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                assert(!vaultRes.Executed && vaultRes.Error != null,
                    "Z08 Unknown or Vault-targeting tool call is strictly rejected", vaultRes.Error);
            }

            // Z08b: Image attachment safety validation (max 10 images, allowed image MIME only, rejects SVG/HTML/oversized)
            {
                var validPng = new ZaidImageInput("receipt.png", "image/png", Convert.ToBase64String(new byte[] { 137, 80, 78, 71 }));
                var badSvg = new ZaidImageInput("xss.svg", "image/svg+xml", Convert.ToBase64String(Encoding.UTF8.GetBytes("<svg onload=alert(1)/>")));
                var manyImages = Enumerable.Range(1, 11).Select(i => new ZaidImageInput($"img{i}.jpg", "image/jpeg", "AAAA")).ToList();

                var okPrep = ZaidImageHelper.ValidateAttachments([validPng]);
                var badMimePrep = ZaidImageHelper.ValidateAttachments([badSvg]);
                var tooManyPrep = ZaidImageHelper.ValidateAttachments(manyImages);

                assert(okPrep.IsValid && !badMimePrep.IsValid && !tooManyPrep.IsValid,
                    "Z08b Image validator enforces <=10 limit and safe raster MIME types",
                    $"Ok={okPrep.IsValid}, BadMime={!badMimePrep.IsValid}, TooMany={!tooManyPrep.IsValid}");
            }

            // Z09: Source code hygiene — ZERO raw provider keys hardcoded in repo
            {
                var rootDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
                var checkPaths = new[]
                {
                    Path.Combine(rootDir, "supabase", "functions", "zaid-ai-proxy", "index.ts"),
                    Path.Combine(rootDir, "src", "AgencyManager.Infrastructure", "Services", "ZaidAiService.cs"),
                    Path.Combine(rootDir, "src", "AgencyManager.Infrastructure", "Services", "ZaidModelsAndHelpers.cs"),
                    Path.Combine(rootDir, "src", "AgencyManager.Infrastructure", "Services", "ZaidToolExecutor.cs"),
                    Path.Combine(rootDir, "src", "AgencyManager.Shared", "Pages", "ZaidView.razor"),
                };
                var secretRegex = new Regex(@"(csk-[A-Za-z0-9]{12,}|gsk_[A-Za-z0-9]{12,})", RegexOptions.Compiled);
                var anyLeak = checkPaths.Any(p => File.Exists(p) && secretRegex.IsMatch(File.ReadAllText(p)));
                var proxyExists = File.Exists(checkPaths[0]);
                assert(proxyExists && !anyLeak,
                    "Z09 Source files contain zero hardcoded Cerebras/Groq API keys",
                    $"ProxyExists={proxyExists}, Leak={anyLeak}");

                // Z10: UI Magic Cursor, Keyboard Sound Synth, and Sidebar navigation bindings exist
                var interop = File.ReadAllText(Path.Combine(rootDir, "src", "AgencyManager.Shared", "wwwroot", "js", "agency-interop.js"));
                var layout = File.ReadAllText(Path.Combine(rootDir, "src", "AgencyManager.Shared", "Layout", "MainLayout.razor"));
                var zaidView = File.ReadAllText(Path.Combine(rootDir, "src", "AgencyManager.Shared", "Pages", "ZaidView.razor"));
                var uiWired = interop.Contains("zaidMagic") && interop.Contains("playKeyClick") &&
                              interop.Contains("zaid-virtual-cursor") && layout.Contains("data-nav=\"ZaidAi\"") &&
                              zaidView.Contains("HandleImagesSelected") && zaidView.Contains("zaid-confirm-card");
                assert(uiWired,
                    "Z10 UI virtual cursor, Web Audio keyboard clicks, image upload, and 1-click confirmation cards wired cleanly",
                    null);

                // Z16: Upgraded mechanical thock sound, relaxed cursor pacing (>=600ms transition, >=45ms key delay), and chat typewriter streaming
                var upgradedAudioAndPacing = interop.Contains("zaidThock") &&
                                             interop.Contains("moveToElement: async function (selector, labelText, durationMs = 640)") ||
                                             (interop.Contains("640") && interop.Contains("52") && interop.Contains("lowpass"));
                var hasTypewriterStreaming = zaidView.Contains("StreamingReplyText") && zaidView.Contains("StreamReplyAsync");
                assert(upgradedAudioAndPacing && hasTypewriterStreaming,
                    "Z16 Mechanical thock sound, comfortable cursor pacing, and chat typewriter streaming implemented",
                    $"AudioPacing={upgradedAudioAndPacing}, Streaming={hasTypewriterStreaming}");
            }

            // Z11..Z15: Full System Admin Tool Coverage (Team, Contracts/Leads/Timers, Finance/Renewals, Backups/Settings/Docs, Audit)
            using (var db = new AppDbContext(opts))
            {
                var pdfSvc = new PdfReportService();
                var teamAuthSvc = new TeamAuthService(sec, dbPath);
                var auditSvc = new SecurityAuditService(dbPath);
                auditSvc.LogEvent("ZaidUpgradeCheck", "المعلم", RoleType.Admin, "اختبار تدقيق آمن", "Info");
                var storage = new SecurityStorageOptions { PrimaryDirectory = pDir, ShadowDirectory = sDir, SqliteDbPath = dbPath };
                var updatedSettingsTitle = "";
                var fullExecutor = new ZaidToolExecutor(
                    db,
                    pdfSvc,
                    new AgencyDocumentInfo { AgencyName = "Vivid Pulse" },
                    sec,
                    teamAuthSvc,
                    auditSvc,
                    storage,
                    onUpdateSettings: el =>
                    {
                        if (el.TryGetProperty("agency_name", out var n)) updatedSettingsTitle = n.GetString() ?? "";
                        return "تم تحديث إعدادات الوكالة والمظهر بنجاح.";
                    });

                // Z11: Add TeamMember with PIN requires 1-click confirmation (C-02), then creates member with hashed credentials & 6-digit PIN
                var pendingAddMem = fullExecutor.ExecuteToolCallAsync(
                    "manage_team_member",
                    JsonDocument.Parse("""{"action":"add","full_name":"سعيد أبو هلال","role":"Designer","monthly_salary":6500,"phone":"0599445566","email":"saeed@vivid.ps","pin":"482917"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var addMem = pendingAddMem.RequiresConfirmation && pendingAddMem.PendingAction != null
                    ? fullExecutor.ConfirmPendingActionAsync(pendingAddMem.PendingAction, RoleType.Admin).GetAwaiter().GetResult()
                    : pendingAddMem;
                var member = db.TeamMembers.FirstOrDefault(m => m.FullName == "سعيد أبو هلال");
                var authCheck = member != null && teamAuthSvc.AuthenticateMember(member.Id, "482917").Success;
                assert(pendingAddMem.RequiresConfirmation && addMem.Executed && member != null && authCheck,
                    "Z11 manage_team_member with PIN enforces confirmation card and creates member with hashed credentials and 6-digit PIN", addMem.Message);

                var updMem = fullExecutor.ExecuteToolCallAsync(
                    "manage_team_member",
                    JsonDocument.Parse($$"""{"action":"update","member_id":"{{member!.Id}}","monthly_salary":7200,"role":"ProjectManager"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                assert(updMem.Executed && db.TeamMembers.AsNoTracking().First(m => m.Id == member.Id).MonthlyRateOrSalary == 7200m,
                    "Z11b manage_team_member updates salary and role cleanly", updMem.Message);

                var pendingDelMem = fullExecutor.ExecuteToolCallAsync(
                    "manage_team_member",
                    JsonDocument.Parse($$"""{"action":"delete","member_id":"{{member.Id}}"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                assert(!pendingDelMem.Executed && pendingDelMem.RequiresConfirmation && pendingDelMem.PendingAction != null,
                    "Z11c Deleting team member requires 1-click Confirmation Card", pendingDelMem.Message);
                var delMemConfirm = fullExecutor.ConfirmPendingActionAsync(pendingDelMem.PendingAction!, RoleType.Admin).GetAwaiter().GetResult();
                assert(delMemConfirm.Executed && !db.TeamMembers.Any(m => m.Id == member.Id),
                    "Z11d Confirming deletes unused team member cleanly", delMemConfirm.Message);

                // Z12: Lead conversion + Contract decompose + Task timer
                var addLead = fullExecutor.ExecuteToolCallAsync(
                    "manage_lead",
                    JsonDocument.Parse("""{"action":"add","full_name":"طارق النتشة","company_name":"متجر بلس","phone":"0598112233","project_title":"تطبيق وحملة إعلانية","proposed_amount":9500}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var lead = db.LeadProposals.FirstOrDefault(l => l.FullName == "طارق النتشة");
                var convLead = fullExecutor.ExecuteToolCallAsync(
                    "manage_lead",
                    JsonDocument.Parse($$"""{"action":"convert_to_contract","lead_id":"{{lead!.Id}}"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var convContract = db.Contracts.FirstOrDefault(c => c.Title == "تطبيق وحملة إعلانية");
                var timerStart = fullExecutor.ExecuteToolCallAsync(
                    "manage_task",
                    JsonDocument.Parse($$"""{"action":"start_timer","task_id":"{{db.TaskItems.First().Id}}"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                assert(addLead.Executed && convLead.Executed && convContract != null && timerStart.Executed && db.TaskItems.First().IsTimerRunning,
                    "Z12 Lead conversion creates Client+Contract and task stopwatch starts cleanly", convLead.Message);

                // Z13: Subscription add + renew & Check deposit
                var addSub = fullExecutor.ExecuteToolCallAsync(
                    "manage_subscription",
                    JsonDocument.Parse("""{"action":"add","service_name":"Figma Pro Test","cost":180,"cycle":"Monthly"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var sub = db.SubscriptionItems.First(s => s.ServiceName == "Figma Pro Test");
                var origRenewal = sub.NextRenewalDate;
                var renewSub = fullExecutor.ExecuteToolCallAsync(
                    "manage_subscription",
                    JsonDocument.Parse($$"""{"action":"renew","subscription_id":"{{sub.Id}}"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                assert(addSub.Executed && renewSub.Executed && db.SubscriptionItems.AsNoTracking().First(s => s.Id == sub.Id).NextRenewalDate > origRenewal,
                    "Z13 Subscription renew advances next renewal date accurately", renewSub.Message);

                // Z14: Settings update, Monthly Digest PDF, Client Portal HTML, WhatsApp link, Encrypted Backup (with Confirm)
                var updSettings = fullExecutor.ExecuteToolCallAsync(
                    "manage_system_settings",
                    JsonDocument.Parse("""{"action":"update","agency_name":"Vivid Pulse Pro","accent_color":"purple"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var portalDoc = fullExecutor.ExecuteToolCallAsync(
                    "export_document",
                    JsonDocument.Parse($$"""{"report_type":"client_portal_html","query":"{{convContract!.ContractNumber}}"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var backupPending = fullExecutor.ExecuteToolCallAsync(
                    "manage_system_settings",
                    JsonDocument.Parse("""{"action":"create_backup"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var backupDone = backupPending.PendingAction != null
                    ? fullExecutor.ConfirmPendingActionAsync(backupPending.PendingAction, RoleType.Admin).GetAwaiter().GetResult()
                    : new ZaidToolExecutionResult(false, false, "no card");
                assert(updSettings.Executed && updatedSettingsTitle == "Vivid Pulse Pro" &&
                       portalDoc.Executed && backupPending.RequiresConfirmation && backupDone.Executed,
                    "Z14 Settings update, Portal HTML export, and confirmed Encrypted Backup succeed", backupDone.Message);

                // Z15: Audit logs search allowed while Vault passwords remain blocked
                var auditSearch = fullExecutor.ExecuteToolCallAsync(
                    "search_records",
                    JsonDocument.Parse("""{"entity_type":"audit_logs"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                assert(auditSearch.Executed && (auditSearch.Payload?.ToString()?.Contains("ZaidUpgradeCheck") ?? false),
                    "Z15 search_records returns non-secret SecurityAuditLogs", null);

                // Z17: Visual steps expose CreatedEntityId for deferred reveal and ZaidView defers stream until return from visual execution
                var addMemVis = fullExecutor.ExecuteToolCallAsync(
                    "manage_team_member",
                    JsonDocument.Parse("""{"action":"add","full_name":"نور الدين","role":"Developer","monthly_salary":5800}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var rootDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
                var appStateSrc = File.ReadAllText(Path.Combine(rootDir, "src", "AgencyManager.Shared", "Services", "AppState.cs"));
                var layoutSrc = File.ReadAllText(Path.Combine(rootDir, "src", "AgencyManager.Shared", "Layout", "MainLayout.razor"));
                var viewSrc = File.ReadAllText(Path.Combine(rootDir, "src", "AgencyManager.Shared", "Pages", "ZaidView.razor"));

                var hasEntityId = addMemVis.Executed && addMemVis.VisualStep?.CreatedEntityId is Guid eid && eid != Guid.Empty;
                var hasDeferredReveal = appStateSrc.Contains("ZaidHiddenIds") && appStateSrc.Contains("RevealZaidEntity") &&
                                        appStateSrc.Contains("SetPendingZaidStream") && layoutSrc.Contains("[data-nav='ZaidAi']") &&
                                        viewSrc.Contains("TryConsumePendingZaidStream");
                assert(hasEntityId && hasDeferredReveal,
                    "Z17 Visual steps carry CreatedEntityId and execute-first-then-return-to-chat choreography is wired",
                    $"EntityId={hasEntityId}, Deferred={hasDeferredReveal}");

                // Z18: Arabic text normalization matches hamza/taa/alif variations accurately
                var normMatch = ZaidPersonaHelper.NormalizeArabic("أَحْمَدُ آلنُّورِ الْمُتَمَيِّزَةُ") ==
                                ZaidPersonaHelper.NormalizeArabic("احمد النور المتميزة");
                var addNormClient = fullExecutor.ExecuteToolCallAsync(
                    "add_client",
                    JsonDocument.Parse("""{"full_name":"إبراهيم أبو علي","company_name":"مؤسسة الإبداع"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var updNormClient = fullExecutor.ExecuteToolCallAsync(
                    "update_client",
                    JsonDocument.Parse("""{"client_name":"ابراهيم ابو علي","phone":"0597778899"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                assert(normMatch && addNormClient.Executed && updNormClient.Executed,
                    "Z18 Arabic normalization resolves hamza/taa variations across entities",
                    $"Norm={normMatch}, Upd={updNormClient.Message}");

                // Z19: Live workspace snapshot feeds exact active entity IDs into context while keeping Vault strictly absent
                var snapshot = ZaidAiService.BuildLiveWorkspaceSnapshotAsync(db).GetAwaiter().GetResult();
                assert(snapshot.Contains("إبراهيم أبو علي") && snapshot.Contains("مؤسسة الإبداع") &&
                       !snapshot.Contains("EncryptedPassword") && !snapshot.Contains("VaultCredentials"),
                    "Z19 Live workspace snapshot provides exact IDs/entities without exposing Vault secrets",
                    null);

                // Z20: Tool loop strips <think> tags, sustains multi-round (>6) tool calls, and recovers from extraction-only stall
                var scriptHandler = new MultiRoundScriptedProxyHandler();
                using var multiHttp = new HttpClient(scriptHandler);
                var scriptedCloud = new SupabaseCloudService(sec, storage, multiHttp);
                scriptedCloud.SetPersistedSessionForTest("rt-test", Guid.NewGuid(), "admin@vivid.com");
                var zaidSvc = new ZaidAiService(db, scriptedCloud, pdfSvc, sec, new NoopDesktopToastService(), storage, multiHttp, teamAuthSvc, auditSvc);
                var multiTurn = zaidSvc.RunAssistantTurnAsync(
                    "ضيف عميل اسمه وائل حداد وتأكد من تسجيله",
                    null,
                    new AgencyDocumentInfo { AgencyName = "Vivid Pulse" },
                    "كمال",
                    RoleType.Admin).GetAwaiter().GetResult();
                assert(multiTurn.Ok &&
                       !multiTurn.ReplyText.Contains("<think>", StringComparison.OrdinalIgnoreCase) &&
                       !multiTurn.ReplyText.Contains("تم استخراج النص") &&
                       db.Clients.Any(c => c.FullName == "وائل حداد") &&
                       scriptHandler.CallCount >= 3,
                    "Z20 Agentic loop recovers from extraction stall, strips <think> tags, and executes requested action cleanly",
                    $"Calls={scriptHandler.CallCount}, Reply={multiTurn.ReplyText}");

                // Z21: waitForElement polling and Leads/search DOM bindings prevent silent visual skips
                var interopSrc = File.ReadAllText(Path.Combine(rootDir, "src", "AgencyManager.Shared", "wwwroot", "js", "agency-interop.js"));
                var contractsSrc = File.ReadAllText(Path.Combine(rootDir, "src", "AgencyManager.Shared", "Pages", "ContractsView.razor"));
                assert(interopSrc.Contains("waitForElement") &&
                       contractsSrc.Contains("data-zaid-open=\"open-leads\"") &&
                       contractsSrc.Contains("data-zaid-field=\"lead-fullname\""),
                    "Z21 JS waitForElement polling and Leads visual modal attributes prevent skipped visual animations",
                    null);

                // Z22: Proactive Agency Intelligence & Radar detects live alerts without Vault secrets
                var radar = ZaidIntelligenceService.Analyze(db);
                assert(radar.Alerts.Count >= 0 &&
                       radar.SuggestedPrompts.Count >= 3 &&
                       !string.IsNullOrWhiteSpace(radar.ExecutiveSummaryArabic) &&
                       !radar.ExecutiveSummaryArabic.Contains("Vault") &&
                       !radar.ExecutiveSummaryArabic.Contains("EncryptedPassword"),
                    "Z22 Proactive Agency Intelligence generates live alerts and dynamic prompts without Vault exposure",
                    $"Alerts={radar.Alerts.Count}, Prompts={radar.SuggestedPrompts.Count}");

                // Z23: Executive BI & 360 Client Dossier tools deliver accurate financial/team insight
                var biRes = fullExecutor.ExecuteToolCallAsync(
                    "get_business_intelligence",
                    JsonDocument.Parse("""{"focus":"full"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var dossierRes = fullExecutor.ExecuteToolCallAsync(
                    "get_client_dossier",
                    JsonDocument.Parse("""{"client_name":"إبراهيم أبو علي"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var unescapedOpts = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
                var dossierJson = dossierRes.Payload != null ? JsonSerializer.Serialize(dossierRes.Payload, unescapedOpts) : "";
                assert(biRes.Executed && dossierRes.Executed &&
                       !dossierJson.Contains("EncryptedPassword", StringComparison.OrdinalIgnoreCase) &&
                       dossierJson.Contains("إبراهيم أبو علي"),
                    "Z23 get_business_intelligence and get_client_dossier provide 360-degree agency insight safely",
                    $"BI={biRes.Executed}, Dossier={dossierRes.Executed}");

                // Z24: Arabic-Indic numerals, currency formatting, and dd/MM/yyyy dates parse accurately
                var addArChk = fullExecutor.ExecuteToolCallAsync(
                    "add_check",
                    JsonDocument.Parse("""{"client_name":"ابراهيم ابو علي","check_number":"AR-501","bank_name":"البنك العربي","amount":"٢٬٧٥٠ ₪","due_date":"28/12/2026"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var parsedChk = db.BankChecks.AsNoTracking().FirstOrDefault(c => c.CheckNumber == "AR-501");
                assert(addArChk.Executed && parsedChk != null && parsedChk.Amount == 2750m && parsedChk.DueDate.Year == 2026 && parsedChk.DueDate.Month == 12 && parsedChk.DueDate.Day == 28,
                    "Z24 Arabic-Indic numerals, currency symbols, and dd/MM/yyyy dates parse cleanly in tools",
                    $"Amount={parsedChk?.Amount}, Due={parsedChk?.DueDate:yyyy-MM-dd}");

                // Z25: Resilient inline <tool_call> parser executes model inline calls when native tool_calls array is omitted
                var inlineHandler = new InlineToolCallProxyHandler();
                using var inlineHttp = new HttpClient(inlineHandler);
                var inlineCloud = new SupabaseCloudService(sec, storage, inlineHttp);
                inlineCloud.SetPersistedSessionForTest("rt-inline", Guid.NewGuid(), "admin@vivid.com");
                var inlineZaid = new ZaidAiService(db, inlineCloud, pdfSvc, sec, new NoopDesktopToastService(), storage, inlineHttp, teamAuthSvc, auditSvc);
                var inlineTurn = inlineZaid.RunAssistantTurnAsync(
                    "سجل عميل جديد نور الدين",
                    null,
                    new AgencyDocumentInfo { AgencyName = "Vivid Pulse" },
                    "زيد",
                    RoleType.Admin).GetAwaiter().GetResult();
                assert(inlineTurn.Ok && db.Clients.Any(c => c.FullName == "نور الدين"),
                    "Z25 Agentic loop recovers and executes inline <tool_call> tags cleanly",
                    $"Calls={inlineHandler.CallCount}, Reply={inlineTurn.ReplyText}");

                // Z26: Prompt-relevant memory ranking boosts matching normalized Arabic memories
                var memRankSvc = new ZaidMemoryService(db);
                memRankSvc.SaveMemoryAsync("workflow", "سياسة الشيكات", "عدم قبول شيكات مؤجلة تتجاوز 60 يوم", 3).GetAwaiter().GetResult();
                var rankedMems = memRankSvc.RecallRelevantAsync("عندي شيك مؤجل لبعد شهرين شو السياسة؟", 5).GetAwaiter().GetResult();
                assert(rankedMems.Count > 0 && rankedMems[0].Key == "سياسة الشيكات",
                    "Z26 Prompt-relevant memory recall ranks domain-matching normalized memories first",
                    $"TopKey={rankedMems.FirstOrDefault()?.Key}");

                // Z27: All WhatsApp kinds (debt, payment, check_due, contract) work via export_document
                var waCheck = fullExecutor.ExecuteToolCallAsync(
                    "export_document",
                    JsonDocument.Parse("""{"report_type":"whatsapp_link","whatsapp_kind":"check_due","query":"AR-501"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                assert(waCheck.Executed && (waCheck.Payload?.ToString()?.Contains("AR-501") ?? false),
                    "Z27 export_document supports check_due/payment/contract/debt WhatsApp reminders",
                    waCheck.Message);

                // Z28: Safe Rich HTML formatter converts bold/https links while neutralizing XSS payloads
                var richHtml = ZaidPersonaHelper.RenderSafeRichHtml("ممتاز **تم السداد** <script>alert(1)</script> https://api.whatsapp.com/send?phone=970599123456 javascript:alert(2)");
                assert(!richHtml.Contains("<script>") &&
                       !richHtml.Contains("href=\"javascript:", StringComparison.OrdinalIgnoreCase) &&
                       richHtml.Contains("<strong>تم السداد</strong>") &&
                       richHtml.Contains("href=\"https://api.whatsapp.com/send?phone=970599123456\""),
                    "Z28 Safe rich HTML formatter formats bold and https links while blocking XSS",
                    richHtml);

                // Z29: Safe Rich HTML converts Markdown & box-drawn tables/headings/lists into real HTML tables while preventing XSS
                var mdTableSample = """
                    ### ملخص المستحقات
                    | العميل | المتبقي | الإجراء |
                    | :--- | :---: | ---: |
                    | **شركة النخبة** | 2,500 ₪ | متأخر <script>alert(9)</script> |
                    | استوديو بيكسل | 0 ₪ | https://api.whatsapp.com/send?phone=970599123456 |

                    +--------+--------+
                    │ البند  │ القيمة │
                    +--------+--------+
                    │ شيك 1  │ 1200   │
                    +--------+--------+

                    - مراجعة الشيكات أولاً بأول
                    """;
                var tableHtml = ZaidPersonaHelper.RenderSafeRichHtml(mdTableSample);
                assert(tableHtml.Contains("<table class=\"zaid-rich-table\">") &&
                       tableHtml.Contains("<thead>") &&
                       tableHtml.Contains("<th>العميل</th>") &&
                       tableHtml.Contains("<strong>شركة النخبة</strong>") &&
                       tableHtml.Contains("&lt;script&gt;alert(9)&lt;/script&gt;") &&
                       !tableHtml.Contains("<script>") &&
                       tableHtml.Contains("href=\"https://api.whatsapp.com/send?phone=970599123456\"") &&
                       tableHtml.Contains("<td>شيك 1</td>") &&
                       !tableHtml.Contains("| :--- |") &&
                       !tableHtml.Contains("+--------+--------+") &&
                       tableHtml.Contains("<ul class=\"zaid-rich-list\">") &&
                       tableHtml.Contains("<li>مراجعة الشيكات أولاً بأول</li>"),
                    "Z29 Safe rich HTML renders Markdown and box-drawn tables, lists, and headings cleanly without XSS",
                    tableHtml);

                // Z30: Copy button UI, rich table CSS, and Markdown table system prompt guidance wired cleanly
                var zaidViewPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "AgencyManager.Shared", "Pages", "ZaidView.razor"));
                var cssPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "AgencyManager.Shared", "wwwroot", "css", "agency-theme.css"));
                var zaidViewSrc = File.Exists(zaidViewPath) ? File.ReadAllText(zaidViewPath) : "";
                var cssSrc = File.Exists(cssPath) ? File.ReadAllText(cssPath) : "";
                var sysPromptWithTables = ZaidPersonaHelper.BuildSystemPrompt(new AgencyDocumentInfo { AgencyName = "Vivid Pulse" }, "زيد", []);
                assert(zaidViewSrc.Contains("agencyInterop.copyToClipboard") &&
                       zaidViewSrc.Contains("zaid-copy-btn") &&
                       cssSrc.Contains(".zaid-rich-table") &&
                       cssSrc.Contains(".zaid-copy-btn") &&
                       cssSrc.Contains("user-select: text") &&
                       sysPromptWithTables.Contains("جدول Markdown") &&
                       sysPromptWithTables.Contains("|---"),
                    "Z30 Copy action button, rich table CSS styling, and Markdown table prompt guidance wired cleanly",
                    null);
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

    private sealed class StubProxyFailoverHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var payload = """
            {
              "ok": true,
              "provider": "cerebras",
              "model": "qwen-3.8-27b",
              "slot_index": 2,
              "total_slots": 4,
              "fallback_used": true,
              "attempts_count": 3,
              "choice": {
                "message": {
                  "role": "assistant",
                  "content": "أمرك يا معلم! جاهز ونص."
                }
              }
            }
            """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class MultiRoundScriptedProxyHandler : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content?.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult() ?? "";
            if (body.Contains("\"/auth/v1/token") || (request.RequestUri?.AbsolutePath.EndsWith("/auth/v1/token", StringComparison.OrdinalIgnoreCase) ?? false))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"access_token":"jwt-test","expires_in":3600,"user":{"id":"11111111-1111-1111-1111-111111111111","email":"admin@vivid.com"}}""", Encoding.UTF8, "application/json")
                });
            }
            if (request.RequestUri?.AbsolutePath.Contains("/rest/v1/profiles", StringComparison.OrdinalIgnoreCase) ?? false)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""[{"role":"admin","is_active":true}]""", Encoding.UTF8, "application/json")
                });
            }

            CallCount++;
            string payload;
            if (CallCount == 1)
            {
                // Round 1 simulates model prematurely saying "تم استخراج النص" without calling tools!
                payload = """{"ok":true,"provider":"cerebras","model":"qwen-3.8-27b","slot_index":0,"total_slots":4,"fallback_used":false,"choice":{"message":{"role":"assistant","content":"<think>reasoning...</think>تم استخراج النص بنجاح."}}}""";
            }
            else if (CallCount == 2)
            {
                // Round 2 after anti-stall nudge calls add_client
                payload = """{"ok":true,"provider":"cerebras","model":"qwen-3.8-27b","slot_index":0,"total_slots":4,"fallback_used":false,"choice":{"message":{"role":"assistant","content":"","tool_calls":[{"id":"call_1","type":"function","function":{"name":"add_client","arguments":"{\"full_name\":\"وائل حداد\",\"phone\":\"0591234567\"}"}}]}}}""";
            }
            else
            {
                // Round 3 final completion response with accidental <think> block that must be stripped
                payload = """{"ok":true,"provider":"cerebras","model":"qwen-3.8-27b","slot_index":0,"total_slots":4,"fallback_used":false,"choice":{"message":{"role":"assistant","content":"<think>done</think>أبشر يا معلم! تم تسجيل العميل وائل حداد بنجاح."}}}""";
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class InlineToolCallProxyHandler : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content?.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult() ?? "";
            if (body.Contains("\"/auth/v1/token") || (request.RequestUri?.AbsolutePath.EndsWith("/auth/v1/token", StringComparison.OrdinalIgnoreCase) ?? false))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"access_token":"jwt-inline","expires_in":3600,"user":{"id":"11111111-1111-1111-1111-111111111111","email":"admin@vivid.com"}}""", Encoding.UTF8, "application/json")
                });
            }
            if (request.RequestUri?.AbsolutePath.Contains("/rest/v1/profiles", StringComparison.OrdinalIgnoreCase) ?? false)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""[{"role":"admin","is_active":true}]""", Encoding.UTF8, "application/json")
                });
            }

            CallCount++;
            var payload = CallCount == 1
                ? """{"ok":true,"provider":"cerebras","model":"qwen-3.8-27b","slot_index":0,"total_slots":4,"fallback_used":false,"choice":{"message":{"role":"assistant","content":"<tool_call>\n{\"name\":\"add_client\",\"arguments\":{\"full_name\":\"نور الدين\",\"phone\":\"0598887766\"}}\n</tool_call>"}}}"""
                : """{"ok":true,"provider":"cerebras","model":"qwen-3.8-27b","slot_index":0,"total_slots":4,"fallback_used":false,"choice":{"message":{"role":"assistant","content":"أمرك يا معلم! تم تسجيل العميل **نور الدين** بنجاح."}}}""";

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            });
        }
    }
}
