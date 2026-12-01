using System.Text;
using AgencyManager.Core.Common;
using AgencyManager.Core.Models;
using AgencyManager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgencyManager.Infrastructure.Services;

/// <summary>
/// محرك الوعي الذاتي وخريطة النظام الحية (Self-Awareness & System Blueprint)
/// يمنح "زيد" فهماً عميقاً ومحدّثاً لحظياً لنفسه، شاشات المنظومة، قواعد المحاسبة،
/// أدواته التنفيذية، وكل تطوير ديناميكي (مناصب، حقول، كروت، شاشات، قواعد أتمتة) تم بناؤه.
/// </summary>
public static class ZaidSystemBlueprintService
{
    public static string SystemVersion => $"Qutb / Vivid Pulse OS v{AppVersionInfo.GetCurrentVersion()} (Dynamic Evolution & GitHub Atomic Updater)";

    public static async Task<string> BuildCompactBlueprintForPromptAsync(AppDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        var extSvc = new AgencyDynamicExtensionService(db);

        var customRoles = await extSvc.GetCustomRolesAsync(includeDisabled: false);
        var customFields = await extSvc.GetCustomFieldsAsync(includeDisabled: false);
        var widgets = await extSvc.GetDashboardWidgetsAsync(includeDisabled: false);
        var views = await extSvc.GetCustomViewsAsync(includeDisabled: false);
        var automations = await extSvc.GetAutomationRulesAsync(includeDisabled: false);
        var uiOverrides = await extSvc.GetUiOverridesAsync(includeDisabled: false);

        var sb = new StringBuilder();
        sb.AppendLine("خريطة وعيك الذاتي وهيكل المنظومة الحي (System Blueprint):");
        sb.AppendLine($"- الهوية التقنية: أنت «زيد» مدمج داخل «{SystemVersion}» (تطبيق ديسكتوب .NET 10 Blazor Hybrid + SQLite WAL + بوابة ويب React 19 على Supabase).");
        sb.AppendLine("- الشاشات الأساسية الـ 11: Dashboard (نظرة عامة)، ZaidAi (محادثة زيد ومركز التطويرات)، Contracts (العقود والفرص)، Clients (العملاء)، Finance (المالية والرواتب والاشتراكات)، Checks (حافظة الشيكات)، Tasks (المهام ودليل الفريق)، Vault (خزنة الأسرار — محظورة عليك 100%)، ClientPortal (بوابة العميل)، CloudAdmin (السحابة والمراسلة والسلف)، Settings (الإعدادات).");
        sb.AppendLine("- قواعد المحاسبة الصارمة بالمنظومة: ذمم العملاء والعقود تُحسب عبر FinancialLedgerService الموحد (العقود الملغاة تُستثنى، الدفعات المؤكدة تُوزّع مباشرة على العقد أو تلقائياً FIFO على الأقدم، صرف الشيك ينشئ دفعة مؤكدة لمرة واحدة فقط، وارتجاع الشيك يعكس الدفعة تلقائياً).");
        sb.AppendLine("- قدراتك التطورية الحية (المستوى A — تظهر فوراً ع الشاشات بدون إعادة تشغيل):");
        sb.AppendLine("  * `evolve_system`: إضافة/تعديل مناصب وظيفية ديناميكية جديدة (`upsert_role`) تظهر فوراً بقوائم الفريق والعقود والمالية، إضافة حقول مخصصة (`upsert_field`) تظهر فوراً في نماذج وبطاقات العملاء/العقود/المهام، بناء بطاقات KPI حية باللوحة (`upsert_widget`)، إنشاء شاشات/تبويبات جانبية مخصصة (`upsert_view`)، تعديل مسميات وشعارات الواجهة (`upsert_ui_override`)، والتراجع الفوري (`rollback_revision`).");
        sb.AppendLine("  * `manage_automation_rule`: قواعد أتمتة ذكية (إذا صار حدث مثل عقد جديد أو شيك مرتجع → نفّذ مهام/ملاحظات/تنبيهات تلقائياً).");
        sb.AppendLine("  * `simulate_financial_scenario`: محاكي سيناريوهات مالية «ماذا لو؟» للتوقعات من 1 إلى 12 شهراً.");
        sb.AppendLine("  * `run_dynamic_analytics`: تحليلات حرة مقارنة بين المناصب وربحية العملاء بالساعة والتدفق النقدي والحقول المخصصة.");
        sb.AppendLine("  * `inspect_system_blueprint`: فحص ذاتي شامل لحالتك الحالية وكل التطويرات وسجل التعديلات.");
        sb.AppendLine($"  * `check_system_updates`: فحص التحديثات الذرّية الشاملة للنظام من مستودع GitHub (`{AppVersionInfo.DefaultGitHubOwner}/{AppVersionInfo.DefaultGitHubRepo}`) — أي إصدار جديد يقدر يطوّر أو يبدّل النظام بالكامل عند إعادة التشغيل بأمان (تحقق SHA-256 + نسخة احتياطية مشفّرة + استعادة تلقائية Auto-Rollback).");

        if (customRoles.Count > 0)
        {
            sb.AppendLine("- المناصب الديناميكية المفعّلة حالياً: " + string.Join(" | ",
                customRoles.Select(r => $"{r.Icon} {r.TitleAr} (key={r.Key}, راتب_افتراضي={r.DefaultMonthlySalary:N0}₪, صلاحية={r.BasePermissionRole})")));
        }
        else
        {
            sb.AppendLine("- المناصب المتاحة حالياً: الأساسية الـ 5 (مدير النظام، مبرمج، مصمم، مونتير، مدير مشاريع) — وتقدر تنشئ أي منصب جديد فوراً عبر `evolve_system`!");
        }

        if (customFields.Count > 0)
        {
            sb.AppendLine("- الحقول المخصصة المرسومة على الشاشات حالياً: " + string.Join(" | ",
                customFields.Select(f => $"{f.Label} [{AgencyDynamicExtensionService.TranslateEntityTypeArabic(f.EntityType)}] (key={f.Key}, type={f.FieldType})")));
        }

        if (widgets.Count > 0)
        {
            sb.AppendLine("- بطاقات KPI الحية المضافة للوحة: " + string.Join(" | ",
                widgets.Select(w => $"{w.Icon} {w.Title} (key={w.Key}, metric={w.MetricSource})")));
        }

        if (views.Count > 0)
        {
            sb.AppendLine("- الشاشات/التبويبات المخصصة بالقائمة الجانبية: " + string.Join(" | ",
                views.Select(v => $"{v.Icon} {v.Title} (tab=CustomView:{v.Key}, entity={v.EntityType})")));
        }

        if (automations.Count > 0)
        {
            sb.AppendLine("- قواعد الأتمتة الفعّالة: " + string.Join(" | ",
                automations.Select(a => $"{a.Title} (عند={a.TriggerEvent}, نُفّذت={a.TriggerCount} مرة)")));
        }

        if (uiOverrides.Count > 0)
        {
            sb.AppendLine("- تخصيصات الواجهة المفعّلة: " + string.Join(" | ",
                uiOverrides.Select(u => $"{u.TargetKind}:{u.TargetKey}={u.Value}")));
        }

        return sb.ToString();
    }

    public static async Task<object> InspectDetailedBlueprintAsync(AppDbContext db, string? activeProvider = null, string? activeModel = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var extSvc = new AgencyDynamicExtensionService(db);

        var roles = await extSvc.GetAllRolesAsync(includeAdmin: true, includeDisabled: true);
        var fields = await extSvc.GetCustomFieldsAsync(includeDisabled: true);
        var widgets = await extSvc.GetDashboardWidgetsAsync(includeDisabled: true);
        var views = await extSvc.GetCustomViewsAsync(includeDisabled: true);
        var automations = await extSvc.GetAutomationRulesAsync(includeDisabled: true);
        var overrides = await extSvc.GetUiOverridesAsync(includeDisabled: true);
        var revisions = await extSvc.GetRecentRevisionsAsync(15);
        var memoryCount = await db.ZaidMemoryItems.CountAsync();
        var customValuesCount = await db.EntityCustomValues.CountAsync();

        var counts = new
        {
            clients = await db.Clients.CountAsync(),
            contracts = await db.Contracts.CountAsync(),
            tasks = await db.TaskItems.CountAsync(),
            team_members = await db.TeamMembers.CountAsync(),
            checks = await db.BankChecks.CountAsync(),
            payments = await db.PaymentRecords.CountAsync(),
            expenses = await db.CompanyExpenses.CountAsync(),
            subscriptions = await db.SubscriptionItems.CountAsync(),
            leads = await db.LeadProposals.CountAsync(),
            memories = memoryCount,
            custom_field_values = customValuesCount
        };

        return new
        {
            system_version = SystemVersion,
            ai_engine = new
            {
                name = "زيد (Zaid Executive Evolution Agent)",
                dialect = "شامية فلسطينية وأردنية أصيلة (بدون لهجة خليجية)",
                provider = activeProvider ?? "cerebras",
                model = activeModel ?? "qwen-3.8-27b",
                evolution_level = "Level A — Full Live Runtime Meta-Engine (Zero-Restart UI Reflection)"
            },
            security_boundaries = new[]
            {
                "خزنة كلمات المرور (VaultCredentials) محظورة 100%",
                "رمز PIN الرئيسي ومفاتيح الاسترداد محظورة 100%",
                "جميع عمليات الحذف والتراجع والعمليات المالية الحساسة تمر ببطاقة تأكيد + سجل تدقيق",
                "المناصب المخصصة لا يمكنها تصعيد صلاحية Admin تلقائياً"
            },
            core_screens = new[]
            {
                "Dashboard", "ZaidAi", "Contracts", "Clients", "Finance",
                "Checks", "Tasks", "Vault", "ClientPortal", "CloudAdmin", "Settings"
            },
            database_counts = counts,
            live_evolutions = new
            {
                built_in_roles_count = roles.Count(r => r.IsBuiltIn),
                custom_roles = roles.Where(r => !r.IsBuiltIn).Select(r => new { r.Key, r.TitleAr, r.TitleEn, r.ColorHex, r.Icon, r.DefaultMonthlySalary, base_role = r.BasePermissionRole.ToString(), r.IsEnabled }),
                custom_fields = fields.Select(f => new { f.Key, f.Label, f.EntityType, f.FieldType, f.ShowInCard, f.IsEnabled }),
                dashboard_widgets = widgets.Select(w => new { w.Key, w.Title, w.MetricSource, w.FilterKey, w.FilterValue, w.AccentHex, w.IsEnabled }),
                custom_views = views.Select(v => new { v.Key, v.Title, tab_id = $"CustomView:{v.Key}", v.EntityType, v.FilterField, v.FilterValue, v.IsEnabled }),
                automation_rules = automations.Select(a => new { a.Key, a.Title, a.TriggerEvent, a.MinAmount, a.KeywordContains, actions_count = a.Actions.Count, a.TriggerCount, a.IsEnabled }),
                ui_overrides = overrides.Select(u => new { u.Key, u.TargetKind, u.TargetKey, u.Value, u.IsEnabled })
            },
            recent_revisions = revisions.Select(r => new
            {
                revision_id = r.Id,
                r.ExtensionType,
                r.Key,
                r.Action,
                r.NewTitle,
                r.PreviousTitle,
                r.Actor,
                r.Reason,
                created_utc = r.CreatedAtUtc.ToString("yyyy-MM-dd HH:mm")
            })
        };
    }
}
