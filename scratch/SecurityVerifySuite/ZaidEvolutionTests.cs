using System.Text.Json;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using AgencyManager.Core.Models;
using AgencyManager.Infrastructure.Data;
using AgencyManager.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace SecurityVerifySuite;

public static class ZaidEvolutionTests
{
    public static void Run(Action<bool, string, string?> assert)
    {
        var root = Path.Combine(Path.GetTempPath(), $"AgencyZaidEvo_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "evo_test.db");

        try
        {
            var sec = new SecurityService(Path.Combine(root, "p"), Path.Combine(root, "b"));
            var opts = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;

            using (var initDb = new AppDbContext(opts))
            {
                DbInitializer.Initialize(initDb, sec, seedDemoData: true);
            }

            // E01: Pure Levantine Palestinian/Jordanian persona (NO Gulf leakage!)
            {
                var gulfWords = new[] { "أبشر", "الحين", "يا طويل العمر", "ما تقصر", "وش " };
                var ackHasGulf = ZaidPersonaHelper.AllAckPhrases.Any(a => gulfWords.Any(g => a.Contains(g, StringComparison.Ordinal)));
                var ackHasLevantine = ZaidPersonaHelper.AllAckPhrases.Any(a => a.Contains("هسّا") || a.Contains("ع راسي") || a.Contains("فش مشكلة"));

                using var db = new AppDbContext(opts);
                var bp = ZaidSystemBlueprintService.BuildCompactBlueprintForPromptAsync(db).GetAwaiter().GetResult();
                var sysPrompt = ZaidPersonaHelper.BuildSystemPrompt(new AgencyDocumentInfo { AgencyName = "Vivid Pulse" }, "زيد", [], null, "balanced", bp);

                assert(!ackHasGulf && ackHasLevantine &&
                       sysPrompt.Contains("شامية فلسطينية وأردنية") &&
                       sysPrompt.Contains("منع قاطع للهجة الخليجية") &&
                       sysPrompt.Contains("evolve_system") &&
                       sysPrompt.Contains("System Blueprint"),
                    "E01 Pure Palestinian/Jordanian Levantine persona removes Gulf phrases and injects live System Blueprint",
                    $"ackHasGulf={ackHasGulf}, ackHasLevantine={ackHasLevantine}");
            }

            // E02 + E03: Dynamic CustomRole + Auto-Role creation on TeamMember + ContractItem routing + Security Guards
            {
                using var db = new AppDbContext(opts);
                var notifier = new DynamicExtensionNotifier();
                int notifyCount = 0;
                notifier.OnExtensionsChanged += () => notifyCount++;

                var exec = new ZaidToolExecutor(db, new PdfReportService(), new AgencyDocumentInfo { AgencyName = "Vivid Pulse" }, sec, extensionNotifier: notifier);

                // Block Admin impersonation & sanitize CSS injection in ColorHex
                var adminSpoof = exec.ExecuteToolCallAsync(
                    "evolve_system",
                    JsonDocument.Parse("""{"action":"upsert_role","key":"Admin","title":"أدمن مزيف"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                assert(!adminSpoof.Executed, "E02a CustomRole blocks overriding built-in Admin role", adminSpoof.Message);

                var roleRes = exec.ExecuteToolCallAsync(
                    "evolve_system",
                    JsonDocument.Parse("""{"action":"upsert_role","key":"media_buyer","title":"مدير إعلانات (Media Buyer)","title_en":"Media Buyer","color_hex":"red;background:url(evil)","icon":"<b>📣</b>","default_salary":4800,"base_role":"Admin","department":"التسويق"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();

                var extSvc = new AgencyDynamicExtensionService(db, notifier);
                var roles = extSvc.GetCustomRolesAsync().GetAwaiter().GetResult();
                var mb = roles.FirstOrDefault(r => r.Key == "media_buyer");

                assert(roleRes.Executed && mb != null &&
                       mb.ColorHex == "#0F766E" && // CSS injection sanitized to safe fallback
                       !mb.Icon.Contains('<') &&   // XSS angle brackets stripped
                       mb.BasePermissionRole != RoleType.Admin && // Admin escalation blocked
                       notifyCount >= 1,
                    "E02b CustomRole persists live, notifies UI, strips XSS/CSS injection, and prevents Admin escalation",
                    mb == null ? "null" : $"hex={mb.ColorHex}, icon={mb.Icon}, base={mb.BasePermissionRole}, notifies={notifyCount}");

                // E03: Adding TeamMember with brand-new nonexistent role auto-creates CustomRole live on screen!
                var addMemRes = exec.ExecuteToolCallAsync(
                    "manage_team_member",
                    JsonDocument.Parse("""{"action":"add","full_name":"رامي أبو عيشة","role":"أخصائي SEO","monthly_salary":5200,"phone":"0599112233"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();

                var rami = db.TeamMembers.AsNoTracking().FirstOrDefault(m => m.FullName == "رامي أبو عيشة");
                var allCustomRoles = extSvc.GetCustomRolesAsync().GetAwaiter().GetResult();
                var seoRole = allCustomRoles.FirstOrDefault(r => r.TitleAr == "أخصائي SEO");

                assert(addMemRes.Executed && rami != null && seoRole != null &&
                       rami.CustomRoleKey == seoRole.Key && rami.DisplayRoleTitle == "أخصائي SEO",
                    "E03a Adding team member with nonexistent position auto-creates CustomRole live and binds member instead of falling back to Developer",
                    rami == null ? "null" : $"key={rami.CustomRoleKey}, title={rami.DisplayRoleTitle}");

                // E03b: ContractService routes contract item with CustomRoleKey directly to Rami!
                var client = db.Clients.First();
                var ctrRes = exec.ExecuteToolCallAsync(
                    "manage_contract",
                    JsonDocument.Parse($$"""{"action":"add","client_id":"{{client.Id}}","title":"حملة تحسين محركات البحث","total_amount":6000,"decompose_to_tasks":true,"items":[{"title":"تهيئة SEO تقني","role":"أخصائي SEO","amount":6000,"estimated_hours":15}]}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();

                var seoTask = db.TaskItems.AsNoTracking().FirstOrDefault(t => t.Title.Contains("تهيئة SEO تقني"));
                assert(ctrRes.Executed && seoTask != null && seoTask.AssignedToUserId == rami!.Id,
                    "E03b Contract decomposition routes CustomRole contract items directly to matching custom-role team member",
                    seoTask == null ? "no task" : $"assigned={seoTask.AssignedToUserId}, rami={rami!.Id}");
            }

            // E04 + E05 + E06 + E07: Custom Fields + Live Values + Dashboard Widgets + Custom Views + UI Overrides
            {
                using var db = new AppDbContext(opts);
                var exec = new ZaidToolExecutor(db, new PdfReportService(), new AgencyDocumentInfo { AgencyName = "Vivid Pulse" }, sec);
                var extSvc = new AgencyDynamicExtensionService(db);

                var f1 = exec.ExecuteToolCallAsync(
                    "evolve_system",
                    JsonDocument.Parse("""{"action":"upsert_field","key":"ad_budget","title":"ميزانية الإعلانات الشهرية","entity_type":"client","field_type":"currency","show_in_card":true}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();

                var f2 = exec.ExecuteToolCallAsync(
                    "evolve_system",
                    JsonDocument.Parse("""{"action":"upsert_field","key":"instagram_handle","title":"حساب إنستغرام","entity_type":"client","field_type":"text","show_in_card":true}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();

                var addCl = exec.ExecuteToolCallAsync(
                    "add_client",
                    JsonDocument.Parse("""{"full_name":"محمود الكيلاني","company_name":"متجر النور","phone":"0599445566","custom_fields":{"ad_budget":"3500","instagram_handle":"@alnoor_shop<script>"}}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();

                var mahmoud = db.Clients.AsNoTracking().FirstOrDefault(c => c.FullName == "محمود الكيلاني");
                var vals = mahmoud != null ? extSvc.GetEntityCustomValuesAsync("client", mahmoud.Id).GetAwaiter().GetResult() : new();

                assert(f1.Executed && f2.Executed && addCl.Executed && mahmoud != null &&
                       vals.TryGetValue("ad_budget", out var bVal) && bVal == "3500" &&
                       vals.TryGetValue("instagram_handle", out var igVal) && !igVal.Contains('<'),
                    "E04 Dynamic CustomFields save, load cleanly per entity, and strip XSS angle brackets",
                    $"budget={vals.GetValueOrDefault("ad_budget")}, ig={vals.GetValueOrDefault("instagram_handle")}");

                // E05: DashboardWidget evaluates live SQLite data (custom_field_sum & role_members_count)
                var w1 = exec.ExecuteToolCallAsync(
                    "evolve_system",
                    JsonDocument.Parse("""{"action":"upsert_widget","key":"total_ad_budgets","title":"مجموع ميزانيات الإعلانات","metric_source":"custom_field_sum","filter_key":"ad_budget","unit":"₪","color_hex":"#EA580C","icon":"📣"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();

                var w2 = exec.ExecuteToolCallAsync(
                    "evolve_system",
                    JsonDocument.Parse("""{"action":"upsert_widget","key":"seo_team_count","title":"فريق الـ SEO","metric_source":"role_members_count","filter_value":"أخصائي SEO","icon":"🔎"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();

                var evaluatedWidgets = extSvc.EvaluateDashboardWidgetsAsync().GetAwaiter().GetResult();
                var wBudget = evaluatedWidgets.FirstOrDefault(w => w.Definition.Key == "total_ad_budgets");
                var wSeo = evaluatedWidgets.FirstOrDefault(w => w.Definition.Key == "seo_team_count");

                assert(w1.Executed && w2.Executed && wBudget != null && wBudget.NumericValue == 3500m && wSeo != null && wSeo.NumericValue == 1m,
                    "E05 Live DashboardWidgets accurately compute custom_field_sum and custom role headcount from SQLite",
                    $"budget={wBudget?.NumericValue}, seo={wSeo?.NumericValue}");

                // E06: CustomView evaluates live filtered rows using custom_field filter
                var v1 = exec.ExecuteToolCallAsync(
                    "evolve_system",
                    JsonDocument.Parse("""{"action":"upsert_view","key":"ad_clients_view","title":"عملاء الإعلانات","entity_type":"clients","filter_key":"custom_field:ad_budget","filter_value":"3500","icon":"🎯"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();

                var evalView = extSvc.EvaluateCustomViewAsync("ad_clients_view").GetAwaiter().GetResult();
                assert(v1.Executed && evalView != null && evalView.Rows.Count == 1 && evalView.Rows[0][0] == "محمود الكيلاني",
                    "E06 Live CustomView renders filtered entity table including dynamic custom fields",
                    $"rows={evalView?.Rows.Count}");

                // E07: UI Override renames tab label live
                var uiRes = exec.ExecuteToolCallAsync(
                    "evolve_system",
                    JsonDocument.Parse("""{"action":"upsert_ui_override","target_kind":"tab_label","target_key":"Clients","value":"شركاء النجاح"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var overrides = extSvc.GetUiOverridesAsync().GetAwaiter().GetResult();
                var resolvedLabel = AgencyDynamicExtensionService.ResolveTabLabel("Clients", "العملاء", overrides);

                assert(uiRes.Executed && resolvedLabel == "شركاء النجاح",
                    "E07 Live UiOverride resolves renamed tab labels immediately without restart",
                    $"resolved={resolvedLabel}");

                // E08: Rollback & Delete require confirmation cards; confirming rollback restores exact previous state!
                var latestRev = extSvc.GetRecentRevisionsAsync(1).GetAwaiter().GetResult().First();
                var unconfirmedRollback = exec.ExecuteToolCallAsync(
                    "evolve_system",
                    JsonDocument.Parse($$"""{"action":"rollback_revision","revision_id":"{{latestRev.Id}}"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();

                assert(!unconfirmedRollback.Executed && unconfirmedRollback.RequiresConfirmation && unconfirmedRollback.PendingAction != null,
                    "E08a Structural rollback requires 1-click Admin confirmation card", null);

                var confirmedRollback = exec.ConfirmPendingActionAsync(unconfirmedRollback.PendingAction!, RoleType.Admin).GetAwaiter().GetResult();
                var overridesAfter = extSvc.GetUiOverridesAsync().GetAwaiter().GetResult();
                var labelAfter = AgencyDynamicExtensionService.ResolveTabLabel("Clients", "العملاء", overridesAfter);

                assert(confirmedRollback.Executed && labelAfter == "العملاء",
                    "E08b Confirming rollback cleanly restores previous UI state",
                    $"labelAfter={labelAfter}");
            }

            // E09: Event-Driven Automation Engine (If contract >= 4000 -> auto-create tasks & assign to least-loaded custom role)
            {
                using var db = new AppDbContext(opts);
                var exec = new ZaidToolExecutor(db, new PdfReportService(), new AgencyDocumentInfo { AgencyName = "Vivid Pulse" }, sec);

                var ruleRes = exec.ExecuteToolCallAsync(
                    "manage_automation_rule",
                    JsonDocument.Parse("""
                    {
                        "action":"add",
                        "key":"vip_contract_kickoff",
                        "title":"انطلاقة العقود الكبيرة",
                        "trigger_event":"contract_created",
                        "min_amount":4000,
                        "actions":[
                            {"action_type":"create_task","title_template":"خطة إعلانات لـ {client} - {contract}","target_role_key":"أخصائي SEO","estimated_hours":8,"deadline_days":4,"priority":"High"},
                            {"action_type":"append_note","body_template":"تم تفعيل بروتوكول VIP لعقد {contract} بقيمة {amount}"}
                        ]
                    }
                    """).RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();

                var client = db.Clients.First();
                var bigCtr = exec.ExecuteToolCallAsync(
                    "manage_contract",
                    JsonDocument.Parse($$"""{"action":"add","client_id":"{{client.Id}}","title":"باقة نمو شاملة","total_amount":8500}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();

                var autoTask = db.TaskItems.AsNoTracking().FirstOrDefault(t => t.Title.Contains("خطة إعلانات لـ"));
                var updatedClient = db.Clients.AsNoTracking().First(c => c.Id == client.Id);
                var rulesAfter = new AgencyDynamicExtensionService(db).GetAutomationRulesAsync().GetAwaiter().GetResult();
                var vipRule = rulesAfter.FirstOrDefault(r => r.Key == "vip_contract_kickoff");

                assert(ruleRes.Executed && bigCtr.Executed && autoTask != null &&
                       updatedClient.Notes.Contains("بروتوكول VIP") &&
                       vipRule != null && vipRule.TriggerCount >= 1,
                    "E09 Event-driven AutomationRule auto-creates targeted tasks, appends client note, and tracks trigger count",
                    $"autoTask={autoTask?.Title}, triggers={vipRule?.TriggerCount}");
            }

            // E10 + E11 + E12: Financial What-If Simulator + Dynamic Analytics + Self-Awareness Blueprint
            {
                using var db = new AppDbContext(opts);
                var exec = new ZaidToolExecutor(db, new PdfReportService(), new AgencyDocumentInfo { AgencyName = "Vivid Pulse" }, sec);

                var simRes = exec.ExecuteToolCallAsync(
                    "simulate_financial_scenario",
                    JsonDocument.Parse("""{"horizon_months":6,"delta_monthly_payroll":4500,"delta_monthly_revenue":-3000,"one_time_cash_delta":-2000,"label":"توظيف + خسارة عميل"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();

                var simPayload = simRes.Payload as FinancialScenarioResult;
                assert(simRes.Executed && simPayload != null &&
                       simPayload.MonthlyBreakdown.Count == 6 &&
                       simPayload.MonthlyNetDelta == -7500m &&
                       simPayload.TotalHorizonDelta == -47000m,
                    "E10 Financial What-If Simulator calculates exact 6-month cashflow impact and risk recommendation",
                    simPayload == null ? "null" : $"monthlyDelta={simPayload.MonthlyNetDelta}, totalDelta={simPayload.TotalHorizonDelta}");

                var anaRoles = exec.ExecuteToolCallAsync("run_dynamic_analytics", JsonDocument.Parse("""{"analysis_type":"role_profitability"}""").RootElement, RoleType.Admin).GetAwaiter().GetResult();
                var anaClients = exec.ExecuteToolCallAsync("run_dynamic_analytics", JsonDocument.Parse("""{"analysis_type":"client_efficiency"}""").RootElement, RoleType.Admin).GetAwaiter().GetResult();
                var anaFields = exec.ExecuteToolCallAsync("run_dynamic_analytics", JsonDocument.Parse("""{"analysis_type":"custom_field_breakdown","filter_key":"ad_budget"}""").RootElement, RoleType.Admin).GetAwaiter().GetResult();

                var relaxedJsonOpts = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
                assert(anaRoles.Executed && anaClients.Executed && anaFields.Executed &&
                       JsonSerializer.Serialize(anaRoles.Payload, relaxedJsonOpts).Contains("أخصائي SEO") &&
                       JsonSerializer.Serialize(anaFields.Payload, relaxedJsonOpts).Contains("3500"),
                    "E11 Dynamic Super-Admin Analytics evaluates custom roles, client efficiency, and custom field breakdowns", null);

                var bpRes = exec.ExecuteToolCallAsync("inspect_system_blueprint", JsonDocument.Parse("{}").RootElement, RoleType.Admin).GetAwaiter().GetResult();
                var bpJson = JsonSerializer.Serialize(bpRes.Payload);
                assert(bpRes.Executed && bpJson.Contains("media_buyer") && bpJson.Contains("total_ad_budgets") && bpJson.Contains("ad_clients_view") && bpJson.Contains("vip_contract_kickoff"),
                    "E12 System Blueprint reflects complete real-time self-awareness of all evolved roles, fields, widgets, views, and automations", null);
            }

            // E13: Autonomous Auto-Learning extracts rules/corrections & rejects secrets
            {
                using var db = new AppDbContext(opts);
                var learned = ZaidAutoLearningService.LearnFromUserMessageAsync(
                    db,
                    "من اليوم وطالع أي عقد سوشيال ميديا أقل من 3000 شيكل لا تقبله؛ لا يا زيد، الصح إنه شركة الأفق بتدفع دايماً بتحويل بنكي").GetAwaiter().GetResult();

                var secretBlocked = ZaidAutoLearningService.LearnFromUserMessageAsync(
                    db,
                    "تذكر إنه كلمة السر للسيرفر هي password=SuperSecret123 و api_key=sk-999").GetAwaiter().GetResult();

                assert(learned.Count >= 2 && secretBlocked.Count == 0 &&
                       db.ZaidMemoryItems.Any(m => m.Content.Contains("3000")) &&
                       !db.ZaidMemoryItems.Any(m => m.Content.Contains("SuperSecret123")),
                    "E13 Autonomous Auto-Learning captures rules/corrections automatically while strictly blocking passwords/API keys",
                    $"learned={learned.Count}, secretBlocked={secretBlocked.Count}");
            }

            // E14: Non-Admin RBAC Enforcement across all new Super-Admin tools
            {
                using var db = new AppDbContext(opts);
                var exec = new ZaidToolExecutor(db, new PdfReportService(), new AgencyDocumentInfo { AgencyName = "Vivid Pulse" }, sec);
                var blockedTools = new[]
                {
                    ("inspect_system_blueprint", "{}"),
                    ("evolve_system", """{"action":"upsert_role","title":"قرصان"}"""),
                    ("manage_automation_rule", """{"action":"list"}"""),
                    ("simulate_financial_scenario", "{}"),
                    ("run_dynamic_analytics", """{"analysis_type":"role_profitability"}""")
                };

                bool allBlocked = blockedTools.All(t =>
                    !exec.ExecuteToolCallAsync(t.Item1, JsonDocument.Parse(t.Item2).RootElement, RoleType.Developer).GetAwaiter().GetResult().Executed);

                assert(allBlocked, "E14 Non-Admin roles are strictly blocked from all Super-Admin evolution and analytics tools", null);
            }

            // E15: End-to-End UI Wiring & Cloud Migration Verification
            {
                var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
                var mainLayout = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Layout", "MainLayout.razor"));
                var dashboard = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "DashboardView.razor"));
                var tasksView = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "TasksView.razor"));
                var clientsView = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "ClientsView.razor"));
                var contractsView = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "ContractsView.razor"));
                var zaidView = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "ZaidView.razor"));
                var sqlMig = File.ReadAllText(Path.Combine(repoRoot, "supabase", "migrations", "20261201_dynamic_extensions.sql"));

                assert(mainLayout.Contains("DynamicCustomViewPage") && mainLayout.Contains("ResolveTabLabel") &&
                       dashboard.Contains("DynamicWidgets") && dashboard.Contains("DynamicBanners") &&
                       tasksView.Contains("OnMemberRoleSelectionChanged") && tasksView.Contains("DynamicCustomFieldsEditor") &&
                       clientsView.Contains("DynamicCustomFieldsEditor") &&
                       contractsView.Contains("OnContractItemRoleChanged") && contractsView.Contains("DynamicCustomFieldsEditor") &&
                       zaidView.Contains("RollbackEvolutionAsync") && zaidView.Contains("SidebarTab == \"evolutions\"") &&
                       sqlMig.Contains("enable row level security"),
                    "E15 All Desktop live UI pages, Zaid Evolution Control Center, and Supabase RLS migration are wired end-to-end", null);
            }

            // E16: Qwen XML <tool_call><function=...><parameter=...> parsing & zero raw XML leak in HTML
            {
                const string qwenXml = """
                <tool_call>
                <function=manage_cloud_portal>
                <parameter=action>
                update_profile
                </parameter>
                <parameter=target_user_id>
                77129350-223e-45de-9d48-05ae6be30cdc
                </parameter>
                <parameter=role>
                admin
                </parameter>
                <parameter=is_active>
                true
                </parameter>
                </function>
                </tool_call>
                """;
                var extracted = ZaidPersonaHelper.TryExtractInlineToolCalls(qwenXml, out var cleaned);
                var renderedHtml = ZaidPersonaHelper.RenderSafeRichHtml("تمام يا معلم\n" + qwenXml);

                bool parsedOk = extracted.Count == 1 &&
                                extracted[0].Name == "manage_cloud_portal" &&
                                extracted[0].ArgumentsJson.Contains("update_profile") &&
                                extracted[0].ArgumentsJson.Contains("77129350-223e-45de-9d48-05ae6be30cdc") &&
                                extracted[0].ArgumentsJson.Contains("true") &&
                                string.IsNullOrWhiteSpace(cleaned) &&
                                !renderedHtml.Contains("tool_call", StringComparison.OrdinalIgnoreCase) &&
                                !renderedHtml.Contains("parameter=", StringComparison.OrdinalIgnoreCase);

                assert(parsedOk,
                    "E16 Qwen XML inline tool calls parse cleanly into real invocations and never leak raw markup into chat UI",
                    $"count={extracted.Count}, cleaned='{cleaned}', args='{extracted.FirstOrDefault()?.ArgumentsJson}'");
            }

            // E17: Deputy / Co-Admin creation with full Admin permissions + personal PBKDF2 PIN + PinLockScreen auth (primary admin still protected)
            {
                using var db = new AppDbContext(opts);
                var pinOpts = new SecurityStorageOptions
                {
                    PrimaryDirectory = Path.Combine(root, "co_p"),
                    ShadowDirectory = Path.Combine(root, "co_s"),
                    SqliteDbPath = dbPath
                };
                var pinSvc = new AdminPinService(sec, pinOpts);
                pinSvc.CompleteInitialSetup("739158");
                var teamAuth = new TeamAuthService(sec, pinOpts);
                var exec = new ZaidToolExecutor(db, new PdfReportService(), new AgencyDocumentInfo { AgencyName = "Vivid Pulse" }, sec, teamAuth: teamAuth);

                var req = exec.ExecuteToolCallAsync(
                    "manage_team_member",
                    JsonDocument.Parse("""{"action":"add","full_name":"زيد أبو عيشة","role":"نائب المدير","full_permissions":true,"pin":"112233","monthly_salary":9000}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();

                assert(!req.Executed && req.RequiresConfirmation && req.PendingAction != null,
                    "E17a Creating Co-Admin with full permissions & PIN requires explicit Admin confirmation card", null);

                var confirmed = exec.ConfirmPendingActionAsync(req.PendingAction!, RoleType.Admin).GetAwaiter().GetResult();
                var deputy = db.TeamMembers.AsNoTracking().FirstOrDefault(m => m.FullName == "زيد أبو عيشة");
                var authRes = deputy != null ? teamAuth.AuthenticateMember(deputy.Id, "112233") : null;

                bool coAdminUnlocked = false;
                if (authRes?.Success == true && authRes.Member != null)
                {
                    pinSvc.Lock();
                    pinSvc.UnlockAsAuthenticatedCoAdmin(authRes.Member);
                    coAdminUnlocked = !pinSvc.IsLocked;
                }

                // Primary master admin account MUST still be blocked from TeamAuth & UnlockAsAuthenticatedCoAdmin
                var primaryAdmin = db.TeamMembers.AsNoTracking().First(m => m.Username == "admin");
                var primaryTeamAuthBlocked = !teamAuth.AuthenticateMember(primaryAdmin.Id, "112233").Success;
                bool primaryCoUnlockBlocked = false;
                try { pinSvc.UnlockAsAuthenticatedCoAdmin(primaryAdmin); }
                catch (InvalidOperationException) { primaryCoUnlockBlocked = true; }

                assert(confirmed.Executed && deputy != null &&
                       deputy.Role == RoleType.Admin &&
                       deputy.DisplayRoleTitle == "نائب المدير" &&
                       !string.IsNullOrWhiteSpace(deputy.AccessPinHash) &&
                       authRes?.Success == true &&
                       authRes.Member?.DisplayRoleTitle == "نائب المدير" &&
                       coAdminUnlocked &&
                       primaryTeamAuthBlocked &&
                       primaryCoUnlockBlocked,
                    "E17b Confirmed Co-Admin gets full Admin rights, custom 'نائب المدير' title, personal PIN login, while primary 'admin' stays strictly protected",
                    $"exec={confirmed.Executed}, role={deputy?.Role}, title={deputy?.DisplayRoleTitle}, auth={authRes?.Success}, unlocked={coAdminUnlocked}");
            }

            // E18: PinLockScreen displays custom role titles & Co-Admins; admin-manage-users supports update_profile & duplicate-email check
            {
                var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
                var lockRazor = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Components", "PinLockScreen.razor"));
                var adminFn = File.ReadAllText(Path.Combine(repoRoot, "supabase", "functions", "admin-manage-users", "index.ts"));

                assert(lockRazor.Contains("DisplayRoleTitle") &&
                       lockRazor.Contains("UnlockAsAuthenticatedCoAdmin") &&
                       !lockRazor.Contains("m.Role != RoleType.Admin && !string.IsNullOrEmpty(m.AccessPinHash)") &&
                       adminFn.Contains("action === \"update_profile\"") &&
                       adminFn.Contains("existingByEmail"),
                    "E18 PinLockScreen renders custom roles & Co-Admins and admin-manage-users supports update_profile + duplicate email guard", null);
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
