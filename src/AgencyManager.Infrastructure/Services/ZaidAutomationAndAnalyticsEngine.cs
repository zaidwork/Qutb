using System.Globalization;
using System.Text.Json;
using AgencyManager.Core.Common;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using AgencyManager.Core.Models;
using AgencyManager.Core.Services;
using AgencyManager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgencyManager.Infrastructure.Services;

public sealed record AutomationEventContext(
    string EventName,
    string Title = "",
    decimal Amount = 0m,
    Guid? ClientId = null,
    string ClientName = "",
    Guid? ContractId = null,
    string ContractTitle = "",
    string RoleKey = "");

public sealed record AutomationExecutionReport(
    int MatchedRulesCount,
    int TasksCreatedCount,
    List<string> Logs);

public sealed record FinancialScenarioInput(
    int HorizonMonths = 6,
    decimal DeltaMonthlyRevenue = 0m,
    decimal DeltaMonthlyPayroll = 0m,
    decimal DeltaMonthlyExpenses = 0m,
    decimal OneTimeCashDelta = 0m,
    decimal PriceAdjustmentPercent = 0m,
    string Label = "");

/// <summary>
/// محرك القدرات الخارقة (Super-Admin Engine):
/// 1) محرك الأتمتة التلقائية عند الأحداث (If X → Do Y).
/// 2) محاكي السيناريوهات المالية المستقبلية ("ماذا لو؟").
/// 3) محرك التحليلات والاستعلامات الحرة المقارنة عبر الجداول والمناصب والحقول المخصصة.
/// </summary>
public sealed class ZaidAutomationAndAnalyticsEngine
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly AppDbContext _db;
    private readonly AgencyDynamicExtensionService _extSvc;
    private readonly SecurityAuditService? _auditSvc;

    public ZaidAutomationAndAnalyticsEngine(
        AppDbContext db,
        DynamicExtensionNotifier? notifier = null,
        SecurityAuditService? auditSvc = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _extSvc = new AgencyDynamicExtensionService(db, notifier, auditSvc);
        _auditSvc = auditSvc;
    }

    // =========================================================================
    // 1. Event-Driven Automation Engine (محرك الأتمتة التلقائية If X → Do Y)
    // =========================================================================

    public async Task<AutomationExecutionReport> TriggerEventAsync(AutomationEventContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var eventName = (ctx.EventName ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(eventName))
            return new AutomationExecutionReport(0, 0, []);

        var rules = await _extSvc.GetAutomationRulesAsync(includeDisabled: false);
        var matched = rules.Where(r => r.TriggerEvent.Equals(eventName, StringComparison.OrdinalIgnoreCase) && MatchesConditions(r, ctx)).ToList();
        if (matched.Count == 0)
            return new AutomationExecutionReport(0, 0, []);

        var activeMembers = await _db.TeamMembers.AsNoTracking().Where(m => m.IsActive).ToListAsync();
        var openTasks = await _db.TaskItems.AsNoTracking().Where(t => t.Status != TaskItemStatus.Completed).ToListAsync();
        var workloads = AgencyOperationsHelper.ComputeMemberWorkloads(activeMembers, openTasks).ToDictionary(w => w.MemberId, w => w.LoadPercent);
        var memSvc = new ZaidMemoryService(_db);

        var logs = new List<string>();
        int tasksCreated = 0;

        foreach (var rule in matched)
        {
            foreach (var step in rule.Actions)
            {
                var renderedTitle = RenderTemplate(step.TitleTemplate, ctx);
                var renderedBody = RenderTemplate(step.BodyTemplate, ctx);

                switch (step.ActionType)
                {
                    case "create_task":
                    {
                        var assignee = PickLeastLoadedMember(activeMembers, workloads, step.TargetRoleKey);
                        if (assignee == null)
                        {
                            logs.Add($"[أتمتة: {rule.Title}] لم يُعثر على عضو فريق نشط لإسناد المهمة «{renderedTitle}».");
                            break;
                        }

                        var prio = Enum.TryParse<TaskPriority>(step.Priority, true, out var parsedPrio) ? parsedPrio : TaskPriority.Medium;
                        var task = new TaskItem
                        {
                            Title = string.IsNullOrWhiteSpace(renderedTitle) ? $"مهمة تلقائية: {ctx.Title}" : renderedTitle,
                            Description = string.IsNullOrWhiteSpace(renderedBody) ? $"تم توليدها تلقائياً بواسطة قاعدة الأتمتة «{rule.Title}»." : renderedBody,
                            ContractId = ctx.ContractId,
                            AssignedToUserId = assignee.Id,
                            EstimatedHours = Math.Clamp(step.EstimatedHours, 1, 200),
                            Deadline = DateTime.Now.AddDays(Math.Clamp(step.DeadlineDays, 1, 180)),
                            Priority = prio,
                            Status = TaskItemStatus.Pending
                        };
                        _db.TaskItems.Add(task);
                        tasksCreated++;
                        workloads[assignee.Id] = workloads.GetValueOrDefault(assignee.Id, 0) + 15;
                        logs.Add($"[أتمتة ⚡ {rule.Title}] تم إنشاء مهمة «{task.Title}» وإسنادها إلى {assignee.FullName} ({assignee.DisplayRoleTitle}).");
                        break;
                    }
                    case "append_note":
                    {
                        if (ctx.ClientId.HasValue)
                        {
                            var cl = await _db.Clients.FirstOrDefaultAsync(c => c.Id == ctx.ClientId.Value);
                            if (cl != null)
                            {
                                var line = $"[{DateTime.Now:yyyy-MM-dd}] [أتمتة {rule.Title}] {(string.IsNullOrWhiteSpace(renderedBody) ? renderedTitle : renderedBody)}";
                                cl.Notes = string.IsNullOrWhiteSpace(cl.Notes) ? line : $"{cl.Notes}\n{line}";
                                logs.Add($"[أتمتة ⚡ {rule.Title}] أُضيفت ملاحظة تلقائية لملف العميل {cl.FullName}.");
                            }
                        }
                        break;
                    }
                    case "save_memory":
                    {
                        var memKey = string.IsNullOrWhiteSpace(renderedTitle) ? $"auto_{rule.Key}_{DateTime.UtcNow:yyyyMMdd}" : renderedTitle;
                        var memContent = string.IsNullOrWhiteSpace(renderedBody) ? $"{ctx.EventName}: {ctx.Title} ({CurrencyHelper.FormatIls(ctx.Amount)})" : renderedBody;
                        await memSvc.SaveMemoryAsync("workflow", memKey, memContent, importance: 3);
                        logs.Add($"[أتمتة ⚡ {rule.Title}] تم تسجيل ملاحظة بالذاكرة: {memKey}.");
                        break;
                    }
                    case "notify_admin":
                    {
                        logs.Add($"[تنبيه أتمتة ⚡ {rule.Title}] {(string.IsNullOrWhiteSpace(renderedBody) ? renderedTitle : renderedBody)}");
                        break;
                    }
                }
            }

            // تحديث عداد التنفيذ في قاعدة الامتدادات
            var extRow = await _db.AgencyCustomExtensions
                .FirstOrDefaultAsync(e => e.ExtensionType == DynamicExtensionTypes.AutomationRule && e.Key == rule.Key);
            if (extRow != null)
            {
                rule.TriggerCount += 1;
                rule.LastTriggeredUtc = DateTime.UtcNow;
                extRow.PayloadJson = JsonSerializer.Serialize(rule, JsonOpts);
                extRow.UpdatedAtUtc = DateTime.UtcNow;
            }
        }

        await _db.SaveChangesAsync();
        _auditSvc?.LogEvent("ZaidAutomationTriggered", "ZaidAutomationEngine", RoleType.Admin,
            $"Event={eventName} | Matched={matched.Count} | TasksCreated={tasksCreated}", "Info");

        return new AutomationExecutionReport(matched.Count, tasksCreated, logs);
    }

    private static bool MatchesConditions(AutomationRuleDefinition rule, AutomationEventContext ctx)
    {
        if (rule.MinAmount.HasValue && ctx.Amount < rule.MinAmount.Value) return false;
        if (!string.IsNullOrWhiteSpace(rule.KeywordContains))
        {
            var blob = $"{ctx.Title} {ctx.ClientName} {ctx.ContractTitle}";
            if (!ZaidPersonaHelper.ContainsNormalized(blob, rule.KeywordContains)) return false;
        }
        if (!string.IsNullOrWhiteSpace(rule.RoleKey) && !string.IsNullOrWhiteSpace(ctx.RoleKey))
        {
            if (!ctx.RoleKey.Equals(rule.RoleKey, StringComparison.OrdinalIgnoreCase) &&
                !ZaidPersonaHelper.ContainsNormalized(ctx.RoleKey, rule.RoleKey))
            {
                return false;
            }
        }
        return true;
    }

    private static TeamMember? PickLeastLoadedMember(
        List<TeamMember> activeMembers,
        Dictionary<Guid, int> workloads,
        string? targetRoleKey)
    {
        if (activeMembers.Count == 0) return null;
        IEnumerable<TeamMember> pool = activeMembers;

        if (!string.IsNullOrWhiteSpace(targetRoleKey))
        {
            var normTarget = ZaidPersonaHelper.NormalizeArabic(targetRoleKey);
            var matched = activeMembers.Where(m =>
                (!string.IsNullOrWhiteSpace(m.CustomRoleKey) && m.CustomRoleKey.Equals(targetRoleKey, StringComparison.OrdinalIgnoreCase)) ||
                ZaidPersonaHelper.ContainsNormalized(m.CustomRoleTitle, targetRoleKey) ||
                m.Role.ToString().Equals(targetRoleKey, StringComparison.OrdinalIgnoreCase) ||
                ZaidPersonaHelper.ContainsNormalized(m.Role.ToArabic(), normTarget)).ToList();

            if (matched.Count > 0) pool = matched;
        }

        // تفضيل غير الأدمن أولاً ثم الأقل ضغطاً
        return pool
            .OrderBy(m => m.Role == RoleType.Admin ? 1 : 0)
            .ThenBy(m => workloads.GetValueOrDefault(m.Id, 0))
            .ThenBy(m => m.FullName)
            .FirstOrDefault();
    }

    private static string RenderTemplate(string template, AutomationEventContext ctx)
    {
        if (string.IsNullOrWhiteSpace(template)) return string.Empty;
        return template
            .Replace("{client}", ctx.ClientName ?? "", StringComparison.OrdinalIgnoreCase)
            .Replace("{contract}", string.IsNullOrWhiteSpace(ctx.ContractTitle) ? ctx.Title : ctx.ContractTitle, StringComparison.OrdinalIgnoreCase)
            .Replace("{title}", ctx.Title ?? "", StringComparison.OrdinalIgnoreCase)
            .Replace("{amount}", CurrencyHelper.FormatIls(ctx.Amount), StringComparison.OrdinalIgnoreCase)
            .Trim();
    }

    // =========================================================================
    // 2. Financial What-If Simulator (محاكي السيناريوهات المالية "ماذا لو؟")
    // =========================================================================

    public async Task<FinancialScenarioResult> SimulateFinancialScenarioAsync(FinancialScenarioInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        int horizon = Math.Clamp(input.HorizonMonths <= 0 ? 6 : input.HorizonMonths, 1, 24);

        var contracts = await _db.Contracts.AsNoTracking().ToListAsync();
        var payments = await _db.PaymentRecords.AsNoTracking().Where(p => p.IsConfirmed && p.Amount > 0m).ToListAsync();
        var members = await _db.TeamMembers.AsNoTracking().Where(m => m.IsActive).ToListAsync();
        var subs = await _db.SubscriptionItems.AsNoTracking().Where(s => s.IsActive).ToListAsync();
        var expenses = await _db.CompanyExpenses.AsNoTracking().ToListAsync();

        // 1) الإيراد الشهري الأساسي: الباقات المتكررة + متوسط المقبوضات المؤكدة آخر 90 يوم (الأكثر واقعية)
        var retainersMonthly = contracts
            .Where(c => c.Status == ContractStatus.Active && c.IsRetainer)
            .Sum(c => c.EffectiveTotalAmount);

        var cutoff90 = DateTime.Now.AddDays(-90);
        var trailing90Avg = payments.Where(p => p.PaymentDate >= cutoff90).Sum(p => p.Amount) / 3m;
        var activeNonRetainerSpread = contracts
            .Where(c => c.Status == ContractStatus.Active && !c.IsRetainer)
            .Sum(c => c.EffectiveTotalAmount) / 3m;

        var baselineRevenue = Math.Round(
            Math.Max(retainersMonthly + activeNonRetainerSpread * 0.5m, trailing90Avg > 0m ? trailing90Avg : retainersMonthly + activeNonRetainerSpread),
            2, MidpointRounding.AwayFromZero);

        // 2) الحرق/المصروف الشهري الأساسي: الرواتب النشطة + الاشتراكات (مكافئ شهري) + متوسط المصاريف غير الرواتب
        var payrollMonthly = members.Sum(m => m.MonthlyRateOrSalary);
        var subsMonthly = subs.Sum(s => s.Cycle == BillingCycle.Yearly ? s.Cost / 12m : s.Cost);
        var otherExpAvg90 = expenses
            .Where(e => e.ExpenseDate >= cutoff90 && e.Category != ExpenseCategory.TeamSalaryOrAdvance)
            .Sum(e => e.Amount) / 3m;

        var baselineBurn = Math.Round(payrollMonthly + subsMonthly + otherExpAvg90, 2, MidpointRounding.AwayFromZero);
        var baselineNet = Math.Round(baselineRevenue - baselineBurn, 2, MidpointRounding.AwayFromZero);

        // 3) تطبيق افتراضات السيناريو
        var priceFactor = 1m + (Math.Clamp(input.PriceAdjustmentPercent, -90m, 300m) / 100m);
        var scenarioRevenue = Math.Round(Math.Max(0m, (baselineRevenue * priceFactor) + input.DeltaMonthlyRevenue), 2, MidpointRounding.AwayFromZero);
        var scenarioBurn = Math.Round(Math.Max(0m, baselineBurn + input.DeltaMonthlyPayroll + input.DeltaMonthlyExpenses), 2, MidpointRounding.AwayFromZero);
        var scenarioNet = Math.Round(scenarioRevenue - scenarioBurn, 2, MidpointRounding.AwayFromZero);

        var monthlyDelta = Math.Round(scenarioNet - baselineNet, 2, MidpointRounding.AwayFromZero);
        var totalHorizonDelta = Math.Round((monthlyDelta * horizon) + input.OneTimeCashDelta, 2, MidpointRounding.AwayFromZero);

        var breakdown = new List<FinancialScenarioProjectionMonth>(horizon);
        decimal cumBase = 0m;
        decimal cumScen = 0m;
        for (int i = 1; i <= horizon; i++)
        {
            var mDate = DateTime.Now.AddMonths(i);
            var baseCf = baselineNet;
            var scenCf = scenarioNet + (i == 1 ? input.OneTimeCashDelta : 0m);
            cumBase = Math.Round(cumBase + baseCf, 2, MidpointRounding.AwayFromZero);
            cumScen = Math.Round(cumScen + scenCf, 2, MidpointRounding.AwayFromZero);

            breakdown.Add(new FinancialScenarioProjectionMonth(
                i,
                mDate.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                baseCf,
                scenCf,
                cumBase,
                cumScen));
        }

        string risk;
        string rec;
        if (scenarioNet < 0m)
        {
            risk = "ضغط سيولة عالي ⚠️";
            var neededRev = Math.Abs(scenarioNet);
            rec = $"بصراحة يا معلم، بهالسيناريو بصير عجز شهري بمقدار {CurrencyHelper.FormatIls(neededRev)} — بنصحك ما تمشي فيه إلا إذا سكّرنا عقود إضافية تغطي ع الأقل {CurrencyHelper.FormatIls(neededRev * 1.2m)} شهرياً.";
        }
        else if (scenarioNet < baselineNet * 0.65m && baselineNet > 0m)
        {
            risk = "مراقبة مطلوبة 🟡";
            rec = $"الوضع بضل إيجابي بصافي {CurrencyHelper.FormatIls(scenarioNet)}/شهر، بس هامش الأمان بنزل شوي — بزبط تمشي فيه مع متابعة تحصيل الذمم والشيكات أول بأول.";
        }
        else
        {
            risk = "آمن ومستقر ✅";
            rec = totalHorizonDelta >= 0m
                ? $"سيناريو ممتاز يا معلم! برفعلك السيولة الصافية بـ {CurrencyHelper.FormatIls(totalHorizonDelta)} خلال {horizon} شهور، بزبط تباشر فيه ومية بالمية."
                : $"الوضع بضل مرتاح ومستقر بصافي شهري {CurrencyHelper.FormatIls(scenarioNet)} — الوكالة بتتحمل الخطوة بدون ضغط سيولة.";
        }

        var summaryLabel = string.IsNullOrWhiteSpace(input.Label)
            ? $"محاكاة {horizon} شهور (تغيّر إيراد: {input.DeltaMonthlyRevenue:+#,##0;-#,##0;0}₪ | رواتب: {input.DeltaMonthlyPayroll:+#,##0;-#,##0;0}₪ | مصاريف: {input.DeltaMonthlyExpenses:+#,##0;-#,##0;0}₪ | دفعة واحدة: {input.OneTimeCashDelta:+#,##0;-#,##0;0}₪)"
            : input.Label;

        return new FinancialScenarioResult(
            summaryLabel,
            horizon,
            baselineRevenue,
            baselineBurn,
            baselineNet,
            scenarioRevenue,
            scenarioBurn,
            scenarioNet,
            monthlyDelta,
            totalHorizonDelta,
            Math.Round(cumScen - cumBase, 2, MidpointRounding.AwayFromZero),
            risk,
            rec,
            breakdown);
    }

    // =========================================================================
    // 3. Dynamic Free-Form Analytics Engine (تحليلات Super-Admin الحرة)
    // =========================================================================

    public async Task<object> RunDynamicAnalyticsAsync(string analysisType, string? filterKey = null, string? filterValue = null)
    {
        var kind = (analysisType ?? "role_profitability").Trim().ToLowerInvariant();
        switch (kind)
        {
            case "role_profitability":
            {
                var members = await _db.TeamMembers.AsNoTracking().ToListAsync();
                var tasks = await _db.TaskItems.AsNoTracking().ToListAsync();
                var allRoles = await _extSvc.GetAllRolesAsync(includeAdmin: true, includeDisabled: false);

                var groups = members
                    .GroupBy(m => string.IsNullOrWhiteSpace(m.CustomRoleKey) ? m.Role.ToString() : m.CustomRoleKey, StringComparer.OrdinalIgnoreCase)
                    .Select(g =>
                    {
                        var sample = g.First();
                        var vis = AgencyDynamicExtensionService.ResolveMemberRoleVisual(sample, allRoles);
                        var memberIds = g.Select(m => m.Id).ToHashSet();
                        var roleTasks = tasks.Where(t => memberIds.Contains(t.AssignedToUserId)).ToList();
                        var hoursLogged = roleTasks.Sum(t => t.ActualHoursSpent);
                        var estHours = roleTasks.Sum(t => t.EstimatedHours);
                        var completed = roleTasks.Count(t => t.Status == TaskItemStatus.Completed);
                        var activeCount = g.Count(m => m.IsActive);
                        var payroll = g.Where(m => m.IsActive).Sum(m => m.MonthlyRateOrSalary);
                        return new
                        {
                            role_key = g.Key,
                            role_title = vis.Title,
                            is_custom_role = !string.IsNullOrWhiteSpace(sample.CustomRoleKey),
                            active_members = activeCount,
                            monthly_payroll_ils = payroll,
                            total_tasks = roleTasks.Count,
                            completed_tasks = completed,
                            completion_rate_pct = roleTasks.Count > 0 ? Math.Round((double)completed / roleTasks.Count * 100, 1) : 0,
                            estimated_hours = estHours,
                            actual_hours = hoursLogged,
                            cost_per_logged_hour = hoursLogged > 0 ? Math.Round(payroll / hoursLogged, 2) : 0m
                        };
                    })
                    .OrderByDescending(x => x.monthly_payroll_ils)
                    .ToList();

                return new { analysis = "role_profitability", roles = groups };
            }
            case "client_efficiency":
            {
                var clients = await _db.Clients.AsNoTracking().ToListAsync();
                var contracts = await _db.Contracts.AsNoTracking().ToListAsync();
                var tasks = await _db.TaskItems.Include(t => t.AssignedToUser).AsNoTracking().ToListAsync();
                var payments = await _db.PaymentRecords.AsNoTracking().Where(p => p.IsConfirmed && p.Amount > 0m).ToListAsync();
                var ledger = FinancialLedgerService.Compute(clients, contracts, payments);

                var rows = clients.Select(c =>
                {
                    var fin = ledger.GetClient(c.Id);
                    var cIds = contracts.Where(ct => ct.ClientId == c.Id).Select(ct => ct.Id).ToHashSet();
                    var cTasks = tasks.Where(t => t.ContractId.HasValue && cIds.Contains(t.ContractId.Value)).ToList();
                    var hours = cTasks.Sum(t => t.ActualHoursSpent);
                    var laborCost = cTasks.Sum(t => t.ActualHoursSpent * (t.AssignedToUser?.HourlyRate ?? 50m));
                    var netProfit = Math.Round(fin.TotalAgreedDeals - laborCost, 2);
                    var revenuePerHour = hours > 0 ? Math.Round(fin.TotalAgreedDeals / hours, 2) : fin.TotalAgreedDeals;
                    return new
                    {
                        client_id = c.Id,
                        client_name = c.FullName,
                        company = c.CompanyName,
                        agreed_ils = fin.TotalAgreedDeals,
                        collected_ils = fin.TotalPaid,
                        outstanding_ils = fin.OutstandingDebt,
                        actual_hours = hours,
                        labor_cost_ils = Math.Round(laborCost, 2),
                        estimated_net_profit_ils = netProfit,
                        revenue_per_hour_ils = revenuePerHour,
                        efficiency_tag = fin.TotalAgreedDeals == 0m ? "بلا عقود"
                            : (hours > 0 && revenuePerHour < 120m ? "مستهلك للساعات ⚠️"
                            : (netProfit > 0m && fin.OutstandingDebt == 0m ? "عميل ذهبي 🌟" : "متوازن"))
                    };
                })
                .OrderByDescending(x => x.agreed_ils)
                .ToList();

                return new { analysis = "client_efficiency", clients = rows };
            }
            case "cashflow_forecast_90d":
            {
                var checks = await _db.BankChecks.AsNoTracking()
                    .Where(c => c.Status == CheckStatus.InVault || c.Status == CheckStatus.Deposited)
                    .ToListAsync();
                var retainers = await _db.Contracts.AsNoTracking()
                    .Where(c => c.Status == ContractStatus.Active && c.IsRetainer)
                    .SumAsync(c => c.TotalAmount);
                var payroll = await _db.TeamMembers.AsNoTracking().Where(m => m.IsActive).SumAsync(m => m.MonthlyRateOrSalary);
                var subs = await _db.SubscriptionItems.AsNoTracking().Where(s => s.IsActive).ToListAsync();
                var subsMonthly = subs.Sum(s => s.Cycle == BillingCycle.Yearly ? s.Cost / 12m : s.Cost);

                var now = DateTime.Today;
                var buckets = new[] { 30, 60, 90 }.Select(days =>
                {
                    var start = now.AddDays(days - 30);
                    var end = now.AddDays(days);
                    var checksIn = checks.Where(c => c.DueDate.Date >= start && c.DueDate.Date < end).Sum(c => c.Amount);
                    var expectedIn = Math.Round(checksIn + retainers, 2);
                    var expectedOut = Math.Round(payroll + subsMonthly, 2);
                    return new
                    {
                        window_days = $"أيام {days - 30 + 1}..{days}",
                        checks_due_ils = checksIn,
                        retainers_ils = retainers,
                        total_inflow_ils = expectedIn,
                        fixed_outflow_ils = expectedOut,
                        projected_net_ils = Math.Round(expectedIn - expectedOut, 2)
                    };
                }).ToList();

                return new { analysis = "cashflow_forecast_90d", windows = buckets };
            }
            case "custom_field_breakdown":
            {
                var entityType = string.IsNullOrWhiteSpace(filterValue) ? null : AgencyDynamicExtensionService.NormalizeEntityType(filterValue);
                var allVals = await _db.EntityCustomValues.AsNoTracking().ToListAsync();
                var filtered = allVals.Where(v =>
                    (string.IsNullOrWhiteSpace(filterKey) || v.FieldKey.Equals(filterKey, StringComparison.OrdinalIgnoreCase)) &&
                    (entityType == null || v.EntityType.Equals(entityType, StringComparison.OrdinalIgnoreCase))).ToList();

                var grouped = filtered
                    .GroupBy(v => new { v.EntityType, v.FieldKey })
                    .Select(g =>
                    {
                        decimal numericSum = 0m;
                        int numericCount = 0;
                        foreach (var v in g)
                        {
                            var cleaned = System.Text.RegularExpressions.Regex.Replace(v.FieldValue, @"[^\d\.\-]", "");
                            if (decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out var num))
                            {
                                numericSum += num;
                                numericCount++;
                            }
                        }
                        var topValues = g.GroupBy(x => x.FieldValue)
                            .OrderByDescending(x => x.Count())
                            .Take(8)
                            .Select(x => new { value = x.Key, count = x.Count() })
                            .ToList();
                        return new
                        {
                            entity_type = g.Key.EntityType,
                            field_key = g.Key.FieldKey,
                            filled_records = g.Count(),
                            numeric_sum = numericCount > 0 ? (decimal?)Math.Round(numericSum, 2) : null,
                            top_values = topValues
                        };
                    })
                    .ToList();

                return new { analysis = "custom_field_breakdown", fields = grouped };
            }
            case "extensions_audit":
            {
                var exts = await _extSvc.GetAllExtensionsAsync();
                var revs = await _extSvc.GetRecentRevisionsAsync(25);
                return new
                {
                    analysis = "extensions_audit",
                    total_extensions = exts.Count,
                    enabled_extensions = exts.Count(e => e.IsEnabled),
                    extensions = exts.Select(e => new { e.Id, e.ExtensionType, e.Key, e.DisplayTitle, e.IsEnabled, updated_utc = e.UpdatedAtUtc.ToString("yyyy-MM-dd HH:mm") }),
                    recent_revisions = revs.Select(r => new { revision_id = r.Id, r.ExtensionType, r.Key, r.Action, r.NewTitle, r.PreviousTitle, r.Reason, created_utc = r.CreatedAtUtc.ToString("yyyy-MM-dd HH:mm") })
                };
            }
            default:
                return await RunDynamicAnalyticsAsync("role_profitability", filterKey, filterValue);
        }
    }
}
