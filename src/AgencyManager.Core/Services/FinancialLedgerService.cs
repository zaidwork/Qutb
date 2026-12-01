using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;

namespace AgencyManager.Core.Services;

public sealed record ContractLedgerEntry(
    Guid ContractId,
    Guid ClientId,
    decimal AgreedAmount,
    decimal DirectPaid,
    decimal AllocatedFromPool,
    decimal EffectivePaid,
    decimal RemainingBalance,
    bool IsCancelled);

public sealed record ClientLedgerEntry(
    Guid ClientId,
    decimal TotalAgreedDeals,
    decimal TotalPaid,
    decimal SignedBalanceDue,
    decimal OutstandingDebt,
    decimal AdvanceCredit,
    int NonCancelledContractsCount);

public sealed record AgencyLedgerSnapshot(
    decimal TotalAgreedDeals,
    decimal TotalConfirmedPaid,
    decimal TotalOutstandingDebt,
    decimal TotalAdvanceCredit,
    IReadOnlyDictionary<Guid, ClientLedgerEntry> Clients,
    IReadOnlyDictionary<Guid, ContractLedgerEntry> Contracts)
{
    public ClientLedgerEntry GetClient(Guid clientId) =>
        Clients.TryGetValue(clientId, out var entry)
            ? entry
            : new ClientLedgerEntry(clientId, 0m, 0m, 0m, 0m, 0m, 0);

    public ContractLedgerEntry GetContract(Guid contractId) =>
        Contracts.TryGetValue(contractId, out var entry)
            ? entry
            : new ContractLedgerEntry(contractId, Guid.Empty, 0m, 0m, 0m, 0m, 0m, false);
}

public sealed record PayrollLedgerSummary(
    decimal TotalActiveSalaries,
    decimal CurrentMonthAdvances,
    decimal NetRemainingPayable,
    IReadOnlyDictionary<Guid, decimal> MemberMonthAdvances);

/// <summary>
/// محرك التسوية والحسابات المالية الموحد:
/// يضمن استبعاد العقود الملغاة، منع تداخل عقود العملاء المختلفين،
/// وتوزيع الدفعات العامة أو الفائضة تلقائياً بطريقة FIFO لكي تتطابق كل الشاشات 100%.
/// </summary>
public static class FinancialLedgerService
{
    public static decimal RoundMoney(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public static AgencyLedgerSnapshot Compute(
        IEnumerable<Client> clients,
        IEnumerable<Contract> contracts,
        IEnumerable<PaymentRecord> payments)
    {
        var clientList = (clients ?? []).ToList();
        var contractList = (contracts ?? []).ToList();
        var paymentList = (payments ?? [])
            .Where(p => p.IsConfirmed && p.Amount > 0m)
            .ToList();

        var clientIds = new HashSet<Guid>(clientList.Select(c => c.Id));
        foreach (var c in contractList) clientIds.Add(c.ClientId);
        foreach (var p in paymentList) clientIds.Add(p.ClientId);

        var contractsByClient = contractList
            .GroupBy(c => c.ClientId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var paymentsByClient = paymentList
            .GroupBy(p => p.ClientId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var clientEntries = new Dictionary<Guid, ClientLedgerEntry>(clientIds.Count);
        var contractEntries = new Dictionary<Guid, ContractLedgerEntry>(contractList.Count);

        decimal totalAgreedAll = 0m;
        decimal totalPaidAll = 0m;
        decimal totalDebtAll = 0m;
        decimal totalCreditAll = 0m;

        foreach (var clientId in clientIds)
        {
            contractsByClient.TryGetValue(clientId, out var cContracts);
            paymentsByClient.TryGetValue(clientId, out var cPayments);
            cContracts ??= [];
            cPayments ??= [];

            var orderedContracts = cContracts
                .OrderBy(c => c.StartDate)
                .ThenBy(c => c.CreatedAt)
                .ThenBy(c => c.Id)
                .ToList();

            var activeContractsById = orderedContracts
                .Where(c => c.Status != ContractStatus.Cancelled)
                .ToDictionary(c => c.Id);

            var directByContract = new Dictionary<Guid, decimal>(orderedContracts.Count);
            foreach (var ctr in orderedContracts)
            {
                directByContract[ctr.Id] = 0m;
            }

            decimal unallocatedPool = 0m;
            decimal clientTotalPaid = 0m;

            foreach (var p in cPayments)
            {
                var amt = RoundMoney(p.Amount);
                clientTotalPaid += amt;

                if (p.ContractId.HasValue && activeContractsById.ContainsKey(p.ContractId.Value))
                {
                    directByContract[p.ContractId.Value] = RoundMoney(directByContract[p.ContractId.Value] + amt);
                }
                else
                {
                    unallocatedPool = RoundMoney(unallocatedPool + amt);
                }
            }

            // أي فائض دفع مباشر على عقد يتم ترحيله لحوض التسوية لسداد باقي عقود نفس العميل إن وُجدت
            var cappedDirectByContract = new Dictionary<Guid, decimal>(orderedContracts.Count);
            foreach (var ctr in orderedContracts)
            {
                if (ctr.Status == ContractStatus.Cancelled)
                {
                    cappedDirectByContract[ctr.Id] = 0m;
                    continue;
                }

                var agreed = RoundMoney(Math.Max(0m, ctr.TotalAmount));
                var direct = directByContract[ctr.Id];
                if (direct > agreed)
                {
                    cappedDirectByContract[ctr.Id] = agreed;
                    unallocatedPool = RoundMoney(unallocatedPool + (direct - agreed));
                }
                else
                {
                    cappedDirectByContract[ctr.Id] = direct;
                }
            }

            // توزيع الحوض غير المخصص (دفعات عامة ContractId=null أو فوائض) على العقود المفتوحة بترتيب FIFO
            foreach (var ctr in orderedContracts)
            {
                if (ctr.Status == ContractStatus.Cancelled)
                {
                    var cancelledDirect = directByContract[ctr.Id];
                    contractEntries[ctr.Id] = new ContractLedgerEntry(
                        ctr.Id,
                        ctr.ClientId,
                        AgreedAmount: 0m,
                        DirectPaid: cancelledDirect,
                        AllocatedFromPool: 0m,
                        EffectivePaid: cancelledDirect,
                        RemainingBalance: 0m,
                        IsCancelled: true);
                    continue;
                }

                var agreed = RoundMoney(Math.Max(0m, ctr.TotalAmount));
                var basePaid = cappedDirectByContract[ctr.Id];
                var gap = RoundMoney(Math.Max(0m, agreed - basePaid));
                var alloc = unallocatedPool > 0m && gap > 0m
                    ? RoundMoney(Math.Min(unallocatedPool, gap))
                    : 0m;

                unallocatedPool = RoundMoney(Math.Max(0m, unallocatedPool - alloc));
                var effectivePaid = RoundMoney(basePaid + alloc);
                var remaining = RoundMoney(Math.Max(0m, agreed - effectivePaid));

                contractEntries[ctr.Id] = new ContractLedgerEntry(
                    ctr.Id,
                    ctr.ClientId,
                    AgreedAmount: agreed,
                    DirectPaid: directByContract[ctr.Id],
                    AllocatedFromPool: alloc,
                    EffectivePaid: effectivePaid,
                    RemainingBalance: remaining,
                    IsCancelled: false);
            }

            var clientAgreed = RoundMoney(orderedContracts
                .Where(c => c.Status != ContractStatus.Cancelled)
                .Sum(c => Math.Max(0m, c.TotalAmount)));
            clientTotalPaid = RoundMoney(clientTotalPaid);
            var signedBalance = RoundMoney(clientAgreed - clientTotalPaid);
            var outstanding = RoundMoney(Math.Max(0m, signedBalance));
            var credit = RoundMoney(Math.Max(0m, -signedBalance));

            clientEntries[clientId] = new ClientLedgerEntry(
                clientId,
                TotalAgreedDeals: clientAgreed,
                TotalPaid: clientTotalPaid,
                SignedBalanceDue: signedBalance,
                OutstandingDebt: outstanding,
                AdvanceCredit: credit,
                NonCancelledContractsCount: activeContractsById.Count);

            totalAgreedAll = RoundMoney(totalAgreedAll + clientAgreed);
            totalPaidAll = RoundMoney(totalPaidAll + clientTotalPaid);
            totalDebtAll = RoundMoney(totalDebtAll + outstanding);
            totalCreditAll = RoundMoney(totalCreditAll + credit);
        }

        return new AgencyLedgerSnapshot(
            TotalAgreedDeals: totalAgreedAll,
            TotalConfirmedPaid: totalPaidAll,
            TotalOutstandingDebt: totalDebtAll,
            TotalAdvanceCredit: totalCreditAll,
            Clients: clientEntries,
            Contracts: contractEntries);
    }

    public static PayrollLedgerSummary ComputePayrollSummary(
        IEnumerable<TeamMember> members,
        IEnumerable<CompanyExpense> expenses,
        int year,
        int month)
    {
        var activeStaff = (members ?? [])
            .Where(m => m.IsActive && m.Role != RoleType.Admin)
            .ToList();
        var activeStaffIds = activeStaff.Select(m => m.Id).ToHashSet();

        var monthAdvancesList = (expenses ?? [])
            .Where(e => e.Category == ExpenseCategory.TeamSalaryOrAdvance &&
                        e.ExpenseDate.Year == year &&
                        e.ExpenseDate.Month == month &&
                        e.Amount > 0m)
            .ToList();

        var advByMember = monthAdvancesList
            .Where(e => e.TeamMemberId.HasValue)
            .GroupBy(e => e.TeamMemberId!.Value)
            .ToDictionary(g => g.Key, g => RoundMoney(g.Sum(e => e.Amount)));

        var perMember = new Dictionary<Guid, decimal>();
        decimal totalActiveAdv = 0m;
        decimal sumPerMemberRemaining = 0m;
        foreach (var member in activeStaff)
        {
            var salary = RoundMoney(Math.Max(0m, member.MonthlyRateOrSalary));
            var adv = advByMember.GetValueOrDefault(member.Id);
            perMember[member.Id] = adv;
            totalActiveAdv = RoundMoney(totalActiveAdv + adv);
            // فائض سلفة موظف لا يجوز أن يخصم من صافي راتب موظف آخر
            sumPerMemberRemaining = RoundMoney(sumPerMemberRemaining + Math.Max(0m, salary - adv));
        }

        // تشمل فقط السلف العامة غير المنسوبة لعضو محدد (TeamMemberId == null) ولا تدخل سحوبات الأدمن أو الموظفين المعطّلين
        var generalUnattributedAdv = RoundMoney(monthAdvancesList
            .Where(e => !e.TeamMemberId.HasValue)
            .Sum(e => e.Amount));

        var totalSalaries = RoundMoney(activeStaff.Sum(m => Math.Max(0m, m.MonthlyRateOrSalary)));
        var totalMonthAdv = RoundMoney(totalActiveAdv + generalUnattributedAdv);
        var netPayable = RoundMoney(Math.Max(0m, sumPerMemberRemaining - generalUnattributedAdv));

        return new PayrollLedgerSummary(totalSalaries, totalMonthAdv, netPayable, perMember);
    }
}
