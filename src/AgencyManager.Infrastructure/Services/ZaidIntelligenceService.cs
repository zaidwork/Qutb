using System.Text;
using AgencyManager.Core.Common;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using AgencyManager.Core.Services;
using AgencyManager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgencyManager.Infrastructure.Services;

public sealed record ZaidAgencyAlert(
    string Category,
    string Severity,
    string TitleArabic,
    string DetailArabic,
    string TargetTab,
    string SuggestedPrompt);

public sealed record ZaidAgencyRadarSnapshot(
    decimal TotalAgreedDeals,
    decimal TotalConfirmedPaid,
    decimal TotalOutstandingDebt,
    decimal TotalAdvanceCredit,
    int CollectionRatePercent,
    decimal CurrentMonthCashInflow,
    decimal CurrentMonthExpenses,
    decimal ActiveMonthlyPayrollRemaining,
    decimal MonthlySubscriptionsCost,
    decimal EstimatedMonthlyNetMargin,
    decimal CurrentLiquidCash,
    decimal MonthlyBurnRate,
    int OverdueChecksCount,
    int DueSoonChecksCount,
    int BouncedChecksCount,
    int OverdueTasksCount,
    int UrgentSubscriptionsCount,
    int DueRetainersCount,
    int StaleLeadsCount,
    int OverloadedMembersCount,
    decimal ProjectedCashflow30Days,
    decimal ProjectedCashflow60Days,
    decimal ProjectedCashflow90Days,
    int CashflowRunwayDays,
    int ProfitErosionContractsCount,
    List<string> ProfitErosionAlerts,
    List<ZaidAgencyAlert> Alerts,
    List<string> SuggestedPrompts,
    string ExecutiveSummaryArabic);

/// <summary>
/// محرك الوعي التنفيذي والرادار الاستباقي لزيد:
/// يراقب الشيكات، الذمم، ربحية العقود، المهام المتأخرة، الاشتراكات، وضغط فريق العمل لحظياً دون لمس أي بيانات سرية.
/// </summary>
public static class ZaidIntelligenceService
{
    public static ZaidAgencyRadarSnapshot Analyze(AppDbContext db, DateTime? referenceNow = null)
    {
        ArgumentNullException.ThrowIfNull(db);

        var clients = db.Clients.AsNoTracking().ToList();
        var contracts = db.Contracts.AsNoTracking().Include(c => c.Client).Include(c => c.GeneratedTasks).ThenInclude(t => t.AssignedToUser).ToList();
        var payments = db.PaymentRecords.AsNoTracking().Where(p => p.IsConfirmed).ToList();
        var checks = db.BankChecks.AsNoTracking().Include(c => c.Client).ToList();
        var tasks = db.TaskItems.AsNoTracking().Include(t => t.AssignedToUser).ToList();
        var members = db.TeamMembers.AsNoTracking().ToList();
        var expenses = db.CompanyExpenses.AsNoTracking().ToList();
        var subscriptions = db.SubscriptionItems.AsNoTracking().ToList();
        var leads = db.LeadProposals.AsNoTracking().ToList();

        return Analyze(clients, contracts, payments, checks, tasks, members, expenses, subscriptions, leads, referenceNow);
    }

    public static ZaidAgencyRadarSnapshot Analyze(
        IReadOnlyList<Client> clients,
        IReadOnlyList<Contract> contracts,
        IReadOnlyList<PaymentRecord> payments,
        IReadOnlyList<BankCheck> checks,
        IReadOnlyList<TaskItem> tasks,
        IReadOnlyList<TeamMember> members,
        IReadOnlyList<CompanyExpense> expenses,
        IReadOnlyList<SubscriptionItem> subscriptions,
        IReadOnlyList<LeadProposal> leads,
        DateTime? referenceNow = null)
    {
        var now = referenceNow ?? DateTime.Now;
        var today = now.Date;

        var ledger = FinancialLedgerService.Compute(clients, contracts, payments);
        var payroll = FinancialLedgerService.ComputePayrollSummary(members, expenses, now.Year, now.Month);
        var workloads = AgencyOperationsHelper.ComputeMemberWorkloads(members, tasks);

        var monthInflow = FinancialLedgerService.RoundMoney(
            payments.Where(p => p.IsConfirmed && p.Amount > 0m && p.PaymentDate.Year == now.Year && p.PaymentDate.Month == now.Month)
                    .Sum(p => p.Amount));
        var monthExpenses = FinancialLedgerService.RoundMoney(
            expenses.Where(e => e.ExpenseDate.Year == now.Year && e.ExpenseDate.Month == now.Month && e.Amount > 0m)
                    .Sum(e => e.Amount));
        var monthSubExpenses = FinancialLedgerService.RoundMoney(
            expenses.Where(e => e.Category == ExpenseCategory.SoftwareSubscription &&
                                e.ExpenseDate.Year == now.Year && e.ExpenseDate.Month == now.Month && e.Amount > 0m)
                    .Sum(e => e.Amount));
        var monthlySubs = FinancialLedgerService.RoundMoney(
            subscriptions.Where(s => s.IsActive)
                         .Sum(s =>
                         {
                             var safeCost = Math.Max(0m, s.Cost);
                             return s.Cycle == BillingCycle.Yearly ? FinancialLedgerService.RoundMoney(safeCost / 12m) : safeCost;
                         }));
        // منع الازدواجية: الاشتراكات التي دُفعت وسُجلت كمصروف خلال الشهر الحالي لا تُخصم مرة ثانية من صافي الشهر أو توقع 30 يوم
        var remainingMonthlySubs = FinancialLedgerService.RoundMoney(Math.Max(0m, monthlySubs - monthSubExpenses));
        var netMargin = FinancialLedgerService.RoundMoney(
            monthInflow - monthExpenses - payroll.NetRemainingPayable - remainingMonthlySubs);

        var appliedTotal = Math.Max(0m, ledger.TotalConfirmedPaid - ledger.TotalAdvanceCredit);
        var collectionPct = ledger.TotalAgreedDeals > 0m
            ? (int)Math.Min(100, Math.Round((appliedTotal / ledger.TotalAgreedDeals) * 100m, MidpointRounding.AwayFromZero))
            : 100;

        var overdueChecks = checks.Where(c => c.Status is CheckStatus.InVault or CheckStatus.Deposited && c.DueDate.Date < today).OrderBy(c => c.DueDate).ToList();
        var dueSoonChecks = checks.Where(c => c.Status is CheckStatus.InVault or CheckStatus.Deposited && c.DueDate.Date >= today && c.DueDate.Date <= today.AddDays(3)).OrderBy(c => c.DueDate).ToList();
        var bouncedChecks = checks.Where(c => c.Status == CheckStatus.Bounced).ToList();
        var overdueTasks = tasks.Where(t => t.Status != TaskItemStatus.Completed && t.Deadline < now).OrderBy(t => t.Deadline).ToList();
        var urgentSubs = subscriptions.Where(s => s.IsActive && s.DaysUntilRenewal <= s.AlertDaysBefore).OrderBy(s => s.NextRenewalDate).ToList();
        var dueRetainers = contracts.Where(c => c.IsRetainer && c.Status == ContractStatus.Active && c.NextBillingDate.HasValue && c.NextBillingDate.Value.Date <= today.AddDays(3)).ToList();
        var staleLeads = leads.Where(l => l.Status is not "converted" and not "archived" && l.CreatedAt.ToLocalTime() <= now.AddDays(-5)).ToList();
        var overloaded = workloads.Where(w => w.LoadPercent >= 85).ToList();

        // توقعات السيولة للأيام الـ 30 و 60 و 90 القادمة + كاشف تآكل أرباح العقود
        var totalExpensesAllTime = FinancialLedgerService.RoundMoney(
            expenses.Where(e => e.Amount > 0m).Sum(e => e.Amount));
        var currentLiquidCash = FinancialLedgerService.RoundMoney(ledger.TotalConfirmedPaid - totalExpensesAllTime);

        var pendingCheckPool = checks.Where(c => c.Status is CheckStatus.InVault or CheckStatus.Deposited && c.DueDate.Date >= today && c.Amount > 0m).ToList();
        var checks30 = FinancialLedgerService.RoundMoney(pendingCheckPool.Where(c => c.DueDate.Date <= today.AddDays(30)).Sum(c => c.Amount));
        var checks60 = FinancialLedgerService.RoundMoney(pendingCheckPool.Where(c => c.DueDate.Date <= today.AddDays(60)).Sum(c => c.Amount));
        var checks90 = FinancialLedgerService.RoundMoney(pendingCheckPool.Where(c => c.DueDate.Date <= today.AddDays(90)).Sum(c => c.Amount));

        var activeRetainerMonthly = FinancialLedgerService.RoundMoney(contracts.Where(c => c.IsRetainer && c.Status == ContractStatus.Active).Sum(c => c.EffectiveTotalAmount));
        var monthlyBurn = FinancialLedgerService.RoundMoney(payroll.TotalActiveSalaries + monthlySubs);
        // الشهر الأول يخصم المتبقي غير المدفوع فقط (بعد طرح سلف واشتراكات الشهر المسجلة أصلاً ضمن المصروفات)
        var month1RemainingOutflow = FinancialLedgerService.RoundMoney(payroll.NetRemainingPayable + remainingMonthlySubs);

        var proj30 = FinancialLedgerService.RoundMoney(
            currentLiquidCash + checks30 + activeRetainerMonthly - month1RemainingOutflow);
        var proj60 = FinancialLedgerService.RoundMoney(
            currentLiquidCash + checks60 + (activeRetainerMonthly * 2m) - month1RemainingOutflow - monthlyBurn);
        var proj90 = FinancialLedgerService.RoundMoney(
            currentLiquidCash + checks90 + (activeRetainerMonthly * 3m) - month1RemainingOutflow - (monthlyBurn * 2m));

        var availableLiquidityBuffer = Math.Max(0m, currentLiquidCash) + checks30;
        int runwayDays = monthlyBurn > 0m
            ? (int)Math.Clamp(Math.Round((availableLiquidityBuffer / (monthlyBurn / 30m)), MidpointRounding.AwayFromZero), 0m, 365m)
            : 365;

        var erosionAlerts = new List<string>();
        foreach (var c in contracts.Where(c => c.Status == ContractStatus.Active && c.EffectiveTotalAmount > 0m))
        {
            if (c.ActualLaborCost >= c.EffectiveTotalAmount * 0.75m || (c.ActualLaborCost > 0m && c.ProfitMarginPercentage < 25m))
            {
                erosionAlerts.Add($"العقد «{c.Title}»: هامش الربح {c.ProfitMarginPercentage:0.#}% (تكلفة العمالة {CurrencyHelper.FormatIls(c.ActualLaborCost)} من {CurrencyHelper.FormatIls(c.EffectiveTotalAmount)})");
            }
        }

        var alerts = new List<ZaidAgencyAlert>();
        var prompts = new List<string>();

        if (overdueChecks.Count > 0)
        {
            var sum = overdueChecks.Sum(c => c.Amount);
            var first = overdueChecks[0];
            alerts.Add(new("checks", "critical",
                $"{overdueChecks.Count} شيكات متأخرة الصرف ({CurrencyHelper.FormatIls(sum)})",
                $"أقدمها #{first.CheckNumber} ({first.Client?.FullName ?? first.DrawerName}) بقيمة {CurrencyHelper.FormatIls(first.Amount)}.",
                "Checks",
                $"شيك #{first.CheckNumber} متأخر؛ جهزلي تذكير واتساب للعميل وخيارات التصرف"));
            prompts.Add($"افحص الشيكات المتأخرة وعلى رأسها #{first.CheckNumber}");
        }

        if (bouncedChecks.Count > 0)
        {
            var first = bouncedChecks[0];
            alerts.Add(new("checks", "critical",
                $"{bouncedChecks.Count} شيك مرتجع بانتظار التسوية",
                $"شيك #{first.CheckNumber} ({CurrencyHelper.FormatIls(first.Amount)}) مرتجع — يحتاج متابعة وتحصيل بديل.",
                "Checks",
                $"جهز رسالة متابعة واتساب بخصوص الشيك المرتجع #{first.CheckNumber}"));
        }

        if (dueSoonChecks.Count > 0)
        {
            var first = dueSoonChecks[0];
            alerts.Add(new("checks", "warning",
                $"{dueSoonChecks.Count} شيكات تستحق خلال 3 أيام",
                $"أقربها #{first.CheckNumber} ({first.BankName}) بقيمة {CurrencyHelper.FormatIls(first.Amount)} بتاريخ {first.DueDate:MM/dd}.",
                "Checks",
                $"شو تفاصيل الشيكات المستحقة هالأسبوع؟"));
            prompts.Add($"ذكرني بالشيكات المستحقة قريباً زي #{first.CheckNumber}");
        }

        if (overdueTasks.Count > 0)
        {
            alerts.Add(new("tasks", "warning",
                $"{overdueTasks.Count} مهام متجاوزة للموعد النهائي",
                $"أهمها: «{overdueTasks[0].Title}» ({overdueTasks[0].AssignedToUser?.FullName ?? "غير مسند"}).",
                "Tasks",
                "اعرض لي المهام المتأخرة ومين فاضي أوزع عليه الشغل"));
            prompts.Add("شو المهام المتأخرة ومن أكثر عضو مضغوط اليوم؟");
        }

        if (overloaded.Count > 0)
        {
            alerts.Add(new("team", "warning",
                $"ضغط عمل مرتفع على {overloaded[0].FullName} ({overloaded[0].LoadPercent}%)",
                $"{overloaded[0].OpenTasksCount} مهام مفتوحة بمقدار {overloaded[0].EstimatedOpenHours:0.#} ساعة.",
                "Tasks",
                $"حلل طاقة الفريق واقترح إعادة توزيع من {overloaded[0].FullName}"));
        }

        if (urgentSubs.Count > 0)
        {
            alerts.Add(new("subscriptions", "warning",
                $"{urgentSubs.Count} اشتراكات أدوات قريبة التجديد",
                $"أولها {urgentSubs[0].ServiceName} ({CurrencyHelper.FormatIls(urgentSubs[0].Cost)}).",
                "Finance",
                "اعرض اشتراكات الأدوات القريبة من التجديد"));
        }

        if (dueRetainers.Count > 0)
        {
            alerts.Add(new("contracts", "info",
                $"{dueRetainers.Count} باقات شهرية حان موعد فوترتها",
                $"أقربها «{dueRetainers[0].Title}».",
                "Contracts",
                "اعرض الباقات الشهرية التي تستحق الفوترة الآن"));
        }

        if (staleLeads.Count > 0)
        {
            alerts.Add(new("leads", "info",
                $"{staleLeads.Count} عروض أسعار بانتظار المتابعة منذ +5 أيام",
                $"مثل عرض «{staleLeads[0].ProjectTitle}» للعميل {staleLeads[0].FullName}.",
                "Contracts",
                "اعطيني ملخص عروض الأسعار المعلقة وخطة إغلاقها"));
        }

        if (erosionAlerts.Count > 0)
        {
            alerts.Add(new("profit", "warning",
                $"تنبيه تآكل ربح في {erosionAlerts.Count} عقد نشط",
                erosionAlerts[0],
                "Contracts",
                "اعرض تفاصيل تكاليف العمالة وربحية العقود المتآكلة"));
        }

        if (ledger.TotalOutstandingDebt > 0m)
        {
            prompts.Add("مين أعلى العملاء مديونية وجهّزلي خطة تحصيل وروابط واتساب");
        }
        prompts.Add("أعطيني تقرير الذكاء المالي، ربحية العقود، وصافي ربح الشهر");
        prompts.Add("افحص طاقة فريق العمل ومين متاح لمهمة جديدة");
        if (prompts.Count < 4)
        {
            prompts.Add("ملخص عام للوكالة والشيكات والمشاريع الحالية");
        }

        var distinctPrompts = prompts.Distinct().Take(4).ToList();

        var summary = new StringBuilder();
        summary.Append($"الوضع الحي ({now:yyyy-MM-dd}): ");
        summary.Append($"السيولة المتاحة الآن {CurrencyHelper.FormatIls(currentLiquidCash)} | ");
        summary.Append($"إجمالي العقود السارية {CurrencyHelper.FormatIls(ledger.TotalAgreedDeals)} | ");
        summary.Append($"المحصّل المؤكد {CurrencyHelper.FormatIls(ledger.TotalConfirmedPaid)} (تحصيل {collectionPct}%) | ");
        summary.Append($"الذمم المستحقة {CurrencyHelper.FormatIls(ledger.TotalOutstandingDebt)}");
        if (ledger.TotalAdvanceCredit > 0m)
        {
            summary.Append($" | أرصدة دائنة للعملاء {CurrencyHelper.FormatIls(ledger.TotalAdvanceCredit)}");
        }
        summary.Append($" | صافي تقديري للشهر {CurrencyHelper.FormatIls(netMargin)} | ");
        summary.Append($"تنبيهات: {overdueChecks.Count} شيك متأخر، {dueSoonChecks.Count} شيك قريب، {overdueTasks.Count} مهمة متأخرة، {urgentSubs.Count} اشتراك عاجل.");

        return new ZaidAgencyRadarSnapshot(
            TotalAgreedDeals: ledger.TotalAgreedDeals,
            TotalConfirmedPaid: ledger.TotalConfirmedPaid,
            TotalOutstandingDebt: ledger.TotalOutstandingDebt,
            TotalAdvanceCredit: ledger.TotalAdvanceCredit,
            CollectionRatePercent: collectionPct,
            CurrentMonthCashInflow: monthInflow,
            CurrentMonthExpenses: monthExpenses,
            ActiveMonthlyPayrollRemaining: payroll.NetRemainingPayable,
            MonthlySubscriptionsCost: monthlySubs,
            EstimatedMonthlyNetMargin: netMargin,
            CurrentLiquidCash: currentLiquidCash,
            MonthlyBurnRate: monthlyBurn,
            OverdueChecksCount: overdueChecks.Count,
            DueSoonChecksCount: dueSoonChecks.Count,
            BouncedChecksCount: bouncedChecks.Count,
            OverdueTasksCount: overdueTasks.Count,
            UrgentSubscriptionsCount: urgentSubs.Count,
            DueRetainersCount: dueRetainers.Count,
            StaleLeadsCount: staleLeads.Count,
            OverloadedMembersCount: overloaded.Count,
            ProjectedCashflow30Days: proj30,
            ProjectedCashflow60Days: proj60,
            ProjectedCashflow90Days: proj90,
            CashflowRunwayDays: runwayDays,
            ProfitErosionContractsCount: erosionAlerts.Count,
            ProfitErosionAlerts: erosionAlerts,
            Alerts: alerts,
            SuggestedPrompts: distinctPrompts,
            ExecutiveSummaryArabic: summary.ToString());
    }
}
