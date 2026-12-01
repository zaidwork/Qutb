using AgencyManager.Core.Enums;

namespace AgencyManager.Core.Models;

/// <summary>
/// أنواع الامتدادات الحية المدعومة في محرك التطوير الديناميكي (Level A Live Runtime Meta-Engine).
/// </summary>
public static class DynamicExtensionTypes
{
    public const string CustomRole = "CustomRole";
    public const string CustomField = "CustomField";
    public const string DashboardWidget = "DashboardWidget";
    public const string CustomView = "CustomView";
    public const string AutomationRule = "AutomationRule";
    public const string UiOverride = "UiOverride";
    public const string ThemePreset = "ThemePreset";
    public const string CustomRule = "CustomRule";
    public const string ClientField = "ClientField";
    public const string WorkflowMacro = "WorkflowMacro";
}

/// <summary>
/// تعريف منصب وظيفي ديناميكي يظهر حياً على كل الشاشات (الفريق، المهام، العقود، المالية، وبوابة الويب).
/// </summary>
public sealed class CustomRoleDefinition
{
    public string Key { get; set; } = string.Empty;
    public string TitleAr { get; set; } = string.Empty;
    public string TitleEn { get; set; } = string.Empty;
    public string ColorHex { get; set; } = "#2563EB";
    public string Icon { get; set; } = "✦";
    public decimal DefaultMonthlySalary { get; set; } = 5000m;
    public RoleType BasePermissionRole { get; set; } = RoleType.Developer;
    public string Department { get; set; } = "عام";
    public string Description { get; set; } = string.Empty;
    public bool IsBuiltIn { get; set; }
    public bool IsEnabled { get; set; } = true;
}

/// <summary>
/// تعريف حقل مخصص حي يُرسم تلقائياً في نماذج وبطاقات العملاء أو العقود أو المهام أو الفريق أو الشيكات.
/// </summary>
public sealed class CustomFieldDefinition
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string EntityType { get; set; } = "client"; // client | contract | task | team_member | check
    public string FieldType { get; set; } = "text"; // text | number | currency | date | url | select | boolean
    public List<string> Options { get; set; } = new();
    public string Placeholder { get; set; } = string.Empty;
    public string DefaultValue { get; set; } = string.Empty;
    public bool ShowInCard { get; set; } = true;
    public bool IsRequired { get; set; }
    public bool IsEnabled { get; set; } = true;
}

/// <summary>
/// تعريف بطاقة KPI / ويدجت حية تُرسم مباشرة في اللوحة الرئيسية (DashboardView) ببيانات حية من قاعدة البيانات.
/// </summary>
public sealed class DashboardWidgetDefinition
{
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public string MetricSource { get; set; } = "clients_count";
    // clients_count | active_contracts_count | active_contracts_value | outstanding_debt | collected_revenue
    // pending_checks_value | open_tasks_count | overdue_tasks_count | team_count
    // role_members_count | role_payroll_sum | custom_field_count | custom_field_sum
    public string FilterKey { get; set; } = string.Empty;
    public string FilterValue { get; set; } = string.Empty;
    public string AccentHex { get; set; } = "#2563EB";
    public string Icon { get; set; } = "📊";
    public string Unit { get; set; } = string.Empty; // ₪ | عميل | عقد | عضو | مهمة
    public int Order { get; set; } = 100;
    public bool IsEnabled { get; set; } = true;
}

/// <summary>
/// نتيجة تقييم ويدجت لوحة تحكم حية جاهزة للعرض الفوري.
/// </summary>
public sealed record EvaluatedDashboardWidget(
    DashboardWidgetDefinition Definition,
    string DisplayValue,
    decimal NumericValue,
    string DetailText,
    string TargetTab);

/// <summary>
/// تعريف شاشة/تبويب مخصص حي يُضاف مباشرة في القائمة الجانبية (MainLayout) ويعرض جدولاً حياً مفلترأ.
/// </summary>
public sealed class CustomViewDefinition
{
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Icon { get; set; } = "🧩";
    public string AccentHex { get; set; } = "#2563EB";
    public string EntityType { get; set; } = "clients"; // clients | contracts | tasks | team_members | checks
    public string FilterField { get; set; } = string.Empty; // status | role | keyword | min_amount | overdue | custom_field:<key>
    public string FilterValue { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
}

/// <summary>
/// صف ونتيجة عرض شاشة ديناميكية مخصصة.
/// </summary>
public sealed record EvaluatedCustomView(
    CustomViewDefinition Definition,
    List<string> Columns,
    List<List<string>> Rows,
    string SummaryText);

/// <summary>
/// تعريف قاعدة أتمتة تلقائية (If X → Do Y) تتنفذ فور وقوع الحدث في النظام.
/// </summary>
public sealed class AutomationRuleDefinition
{
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string TriggerEvent { get; set; } = "contract_created";
    // contract_created | contract_activated | client_created | task_completed | payment_recorded | check_bounced
    public decimal? MinAmount { get; set; }
    public string KeywordContains { get; set; } = string.Empty;
    public string RoleKey { get; set; } = string.Empty;
    public List<AutomationActionStep> Actions { get; set; } = new();
    public int TriggerCount { get; set; }
    public DateTime? LastTriggeredUtc { get; set; }
    public bool IsEnabled { get; set; } = true;
}

public sealed class AutomationActionStep
{
    public string ActionType { get; set; } = "create_task"; // create_task | notify_admin | save_memory | append_note
    public string TitleTemplate { get; set; } = string.Empty;
    public string BodyTemplate { get; set; } = string.Empty;
    public string TargetRoleKey { get; set; } = string.Empty;
    public int EstimatedHours { get; set; } = 6;
    public int DeadlineDays { get; set; } = 5;
    public string Priority { get; set; } = "Medium";
}

/// <summary>
/// تخصيص حي لمسميات أو نصوص الواجهة بدون إعادة تشغيل.
/// </summary>
public sealed class UiOverrideDefinition
{
    public string Key { get; set; } = string.Empty;
    public string TargetKind { get; set; } = "tab_label"; // tab_label | dashboard_banner | invoice_footer | brand_slogan
    public string TargetKey { get; set; } = string.Empty; // e.g. Dashboard, Contracts, Clients, Tasks, Finance, Checks, ZaidAi
    public string Value { get; set; } = string.Empty;
    public string AccentHex { get; set; } = "#2563EB";
    public bool IsEnabled { get; set; } = true;
}

/// <summary>
/// نتيجة فحص ومحاكاة سيناريو مالي مستقبلي ("ماذا لو؟").
/// </summary>
public sealed record FinancialScenarioProjectionMonth(
    int MonthIndex,
    string MonthLabel,
    decimal BaselineCashflow,
    decimal ScenarioCashflow,
    decimal CumulativeBaseline,
    decimal CumulativeScenario);

public sealed record FinancialScenarioResult(
    string ScenarioSummary,
    int HorizonMonths,
    decimal BaselineMonthlyRevenue,
    decimal BaselineMonthlyBurn,
    decimal BaselineMonthlyNet,
    decimal ScenarioMonthlyRevenue,
    decimal ScenarioMonthlyBurn,
    decimal ScenarioMonthlyNet,
    decimal MonthlyNetDelta,
    decimal TotalHorizonDelta,
    decimal ProjectedEndingCashDelta,
    string RiskLevel,
    string ExecutiveRecommendationArabic,
    List<FinancialScenarioProjectionMonth> MonthlyBreakdown);
