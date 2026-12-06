using System.Text.Json;
using AgencyManager.Core.Common;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using AgencyManager.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AgencyManager.Infrastructure.Services;

public sealed record ProjectProfitabilitySummary(
    Guid ContractId,
    string ContractNumber,
    string Title,
    string ClientName,
    decimal AgreedAmount,
    decimal LoggedHours,
    decimal LaborCost,
    decimal NetProfit,
    decimal ProfitMarginPercent,
    string HealthLabel,
    string HealthTone,
    int TasksCount,
    bool IsClientSigned);

public sealed record ContractTemplateItem(
    string Title,
    string Description,
    decimal Price,
    RoleType TargetRole,
    int EstimatedHours);

public sealed record ContractPackageTemplate(
    string Key,
    string Name,
    string Category,
    string ProjectTitle,
    string ProjectScope,
    bool IsRetainer,
    int DefaultDeliveryDays,
    bool IsBuiltIn,
    List<ContractTemplateItem> Items)
{
    public decimal TotalPrice => Items.Sum(i => Math.Max(0m, i.Price));
}

public sealed record MemberWorkloadSummary(
    Guid MemberId,
    string FullName,
    string RoleLabel,
    int OpenTasksCount,
    decimal EstimatedOpenHours,
    decimal ActualLoggedHours,
    int LoadPercent);

public sealed record UnifiedActivityItem(
    string Title,
    string Subtitle,
    string Category,
    string Tone,
    DateTime TimestampLocal,
    string TargetTab);

public sealed record StopwatchStopEvaluation(decimal ElapsedHours, bool RequiresOutageConfirmation);

public enum TeamMemberMutationKind
{
    Deactivate,
    Delete,
    UpdateRole
}

public sealed record TeamMemberMutationDecision(bool Allowed, string Reason);

/// <summary>
/// عمليات تشغيلية موحدة لربط المالية والشيكات والمؤقت وضغط العمل والخط الزمني للأنشطة دون تكرار.
/// </summary>
public static class AgencyOperationsHelper
{
    /// <summary>
    /// حماية حسابات المديرين والمستخدم الحالي من التعطيل أو الحذف أو خفض الرتبة حتى لا ينغلق النظام بلا مدير نشط.
    /// </summary>
    public static TeamMemberMutationDecision EvaluateTeamMemberProtection(
        IReadOnlyCollection<TeamMember> allMembers,
        TeamMember target,
        TeamMemberMutationKind action,
        Guid? currentUserId = null,
        RoleType? requestedNewRole = null)
    {
        ArgumentNullException.ThrowIfNull(allMembers);
        ArgumentNullException.ThrowIfNull(target);

        var activeOtherAdmins = allMembers.Count(m => m.Id != target.Id && m.Role == RoleType.Admin && m.IsActive);
        var totalOtherAdmins = allMembers.Count(m => m.Id != target.Id && m.Role == RoleType.Admin);

        switch (action)
        {
            case TeamMemberMutationKind.Delete:
                if (currentUserId.HasValue && target.Id == currentUserId.Value)
                {
                    return new TeamMemberMutationDecision(false, "لا يمكنك حذف حسابك النشط حالياً.");
                }
                if (string.Equals(target.Username, "admin", StringComparison.OrdinalIgnoreCase))
                {
                    return new TeamMemberMutationDecision(false, "لا يمكن حذف حساب المدير العام الأساسي (admin) لحماية صلاحيات المنظومة.");
                }
                if (target.Role == RoleType.Admin && (target.IsActive || activeOtherAdmins == 0))
                {
                    return new TeamMemberMutationDecision(
                        false,
                        totalOtherAdmins == 0 || activeOtherAdmins == 0
                            ? "لا يمكن حذف حساب المدير العام الوحيد النشط في المنظومة."
                            : "لا يمكن حذف حساب مدير عام نشط مباشرة؛ عطّله أو عدّل منصبه أولاً لحماية صلاحيات المنظومة.");
                }
                return new TeamMemberMutationDecision(true, string.Empty);

            case TeamMemberMutationKind.Deactivate:
                if (currentUserId.HasValue && target.Id == currentUserId.Value)
                {
                    return new TeamMemberMutationDecision(false, "لا يمكنك تعطيل حسابك النشط حالياً.");
                }
                if (target.Role == RoleType.Admin && activeOtherAdmins == 0)
                {
                    return new TeamMemberMutationDecision(false, "لا يمكن تعطيل حساب المدير الوحيد النشط في المنظومة؛ يجب بقاء مدير نشط واحد على الأقل.");
                }
                return new TeamMemberMutationDecision(true, string.Empty);

            case TeamMemberMutationKind.UpdateRole:
                if (requestedNewRole.HasValue && target.Role == RoleType.Admin && requestedNewRole.Value != RoleType.Admin)
                {
                    if (currentUserId.HasValue && target.Id == currentUserId.Value)
                    {
                        return new TeamMemberMutationDecision(false, "لا يمكنك خفض صلاحية حسابك الإداري الحالي.");
                    }
                    if (activeOtherAdmins == 0 || totalOtherAdmins == 0)
                    {
                        return new TeamMemberMutationDecision(false, "لا يمكن تغيير رتبة المدير الوحيد في المنظومة أو خفض صلاحيته.");
                    }
                }
                return new TeamMemberMutationDecision(true, string.Empty);

            default:
                return new TeamMemberMutationDecision(true, string.Empty);
        }
    }

    /// <summary>
    /// تعافٍ تلقائي عند الإقلاع: يضمن بقاء حساب مدير نشط واحد على الأقل داخل قاعدة البيانات.
    /// </summary>
    public static int EnsureActiveAdminExists(AppDbContext db, Core.Interfaces.ISecurityService securityService)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(securityService);

        var members = db.TeamMembers
            .AsNoTracking()
            .OrderBy(m => m.CreatedAt)
            .Select(m => new { m.Id, m.Role, m.IsActive, m.Username, m.FullName })
            .ToList();

        if (members.Count == 0 || members.Any(m => m.Role == RoleType.Admin && m.IsActive))
        {
            return 0;
        }

        var inactiveAdmin = members.FirstOrDefault(m => m.Role == RoleType.Admin);
        if (inactiveAdmin != null)
        {
            db.TeamMembers
                .Where(m => m.Id == inactiveAdmin.Id)
                .ExecuteUpdate(s => s.SetProperty(m => m.IsActive, true));
            return 1;
        }

        var originalOwner = members.FirstOrDefault(m =>
            string.Equals(m.Username, "admin", StringComparison.OrdinalIgnoreCase) ||
            (m.FullName != null && m.FullName.Contains("المدير العام", StringComparison.Ordinal)));
        if (originalOwner != null)
        {
            db.TeamMembers
                .Where(m => m.Id == originalOwner.Id)
                .ExecuteUpdate(s => s
                    .SetProperty(m => m.Role, RoleType.Admin)
                    .SetProperty(m => m.IsActive, true));
            return 1;
        }

        db.TeamMembers.Add(new TeamMember
        {
            FullName = "المدير العام (المالك)",
            Username = "admin",
            PasswordHash = securityService.HashPassword(Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))),
            Role = RoleType.Admin,
            Phone = "059-9001122",
            Email = "owner@agency.com",
            MonthlyRateOrSalary = 15000,
            IsActive = true
        });
        return 1;
    }
    public static PaymentRecord? ClearCheckToPayment(AppDbContext db, BankCheck check)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(check);

        if (check.Amount <= 0m)
        {
            return null;
        }

        check.Status = CheckStatus.Cleared;
        var validContractId = ResolveValidCheckContractId(db, check);
        check.ContractId = validContractId;

        var existingPayment = db.PaymentRecords.Local.FirstOrDefault(p => p.BankCheckId == check.Id)
                              ?? db.PaymentRecords.FirstOrDefault(p => p.BankCheckId == check.Id);
        if (existingPayment != null)
        {
            if (existingPayment.IsConfirmed)
            {
                return null;
            }
            existingPayment.ClientId = check.ClientId;
            existingPayment.ContractId = validContractId;
            existingPayment.Amount = check.Amount;
            existingPayment.PaymentDate = DateTime.Now;
            existingPayment.Method = PaymentMethod.Check;
            existingPayment.ReferenceNumber = $"شيك {check.CheckNumber} - {check.BankName}";
            existingPayment.Notes = "تم إعادة تحصيل الشيك وتأكيد الدفعة تلقائياً";
            existingPayment.IsConfirmed = true;
            return existingPayment;
        }

        var payment = new PaymentRecord
        {
            ClientId = check.ClientId,
            ContractId = validContractId,
            BankCheckId = check.Id,
            Amount = check.Amount,
            Method = PaymentMethod.Check,
            PaymentDate = DateTime.Now,
            ReferenceNumber = $"شيك {check.CheckNumber} - {check.BankName}",
            Notes = "تم تحصيل الشيك وقيد الدفعة تلقائياً",
            IsConfirmed = true
        };
        db.PaymentRecords.Add(payment);
        return payment;
    }

    private static Guid? ResolveValidCheckContractId(AppDbContext db, BankCheck check)
    {
        if (!check.ContractId.HasValue) return null;
        var ctr = db.Contracts.Local.FirstOrDefault(c => c.Id == check.ContractId.Value)
                  ?? db.Contracts.FirstOrDefault(c => c.Id == check.ContractId.Value);
        return ctr != null && ctr.ClientId == check.ClientId && ctr.Status != ContractStatus.Cancelled
            ? ctr.Id
            : null;
    }

    /// <summary>
    /// عكس أثر شيك عند إرجاعه من حالة «تم الصرف» إلى حالة غير محصلة (في الخزنة أو مودع أو مرتجع) لمنع بقاء دفعة مؤكدة وهمية.
    /// </summary>
    public static int ReverseCheckPayment(AppDbContext db, BankCheck check, CheckStatus targetStatus, string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(check);
        if (targetStatus == CheckStatus.Cleared)
        {
            throw new ArgumentException("Target status for payment reversal cannot be Cleared.", nameof(targetStatus));
        }

        check.Status = targetStatus;
        if (!string.IsNullOrWhiteSpace(reason))
        {
            var tag = targetStatus == CheckStatus.Bounced ? "مرتجع" : "تعديل حالة";
            check.Notes = string.IsNullOrWhiteSpace(check.Notes)
                ? $"{tag}: {reason.Trim()}"
                : $"{check.Notes} | {tag}: {reason.Trim()}";
        }

        int reversed = 0;
        var linkedPayments = db.PaymentRecords.Local.Where(p => p.BankCheckId == check.Id).ToList();
        if (linkedPayments.Count == 0)
        {
            linkedPayments = db.PaymentRecords.Where(p => p.BankCheckId == check.Id).ToList();
        }
        foreach (var pay in linkedPayments.Where(p => p.IsConfirmed))
        {
            pay.IsConfirmed = false;
            var noteSuffix = targetStatus == CheckStatus.Bounced
                ? "ملغاة لارتجاع الشيك"
                : "ملغاة لإعادة حالة الشيك لغير محصّل";
            pay.Notes = string.IsNullOrWhiteSpace(pay.Notes)
                ? $"دفعة {noteSuffix}"
                : $"{pay.Notes} [{noteSuffix}]";
            reversed++;
        }
        return reversed;
    }

    /// <summary>
    /// تحديث كافة بيانات الشيك ومزامنة حالته وأثره المحاسبي مع سجل المقبوضات بأمان.
    /// يُرجع عدد الدفعات المؤكدة التي تم عكسها عند إعادة الشيك لغير محصّل.
    /// </summary>
    public static int UpdateCheckWithSync(
        AppDbContext db,
        BankCheck target,
        BankCheck updatedValues,
        CheckStatus desiredStatus,
        string? statusReason = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(updatedValues);

        var cleanAmount = Math.Round(updatedValues.Amount, 2, MidpointRounding.AwayFromZero);
        if (cleanAmount <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(updatedValues), "قيمة الشيك يجب أن تكون أكبر من صفر.");
        }

        target.ClientId = updatedValues.ClientId;
        target.ContractId = updatedValues.ContractId;
        target.CheckNumber = (updatedValues.CheckNumber ?? string.Empty).Trim();
        target.BankName = (updatedValues.BankName ?? string.Empty).Trim();
        target.BranchName = (updatedValues.BranchName ?? string.Empty).Trim();
        target.DrawerName = (updatedValues.DrawerName ?? string.Empty).Trim();
        target.Amount = cleanAmount;
        target.ReceivedDate = updatedValues.ReceivedDate;
        target.DueDate = updatedValues.DueDate;
        target.Notes = (updatedValues.Notes ?? string.Empty).Trim();
        target.ContractId = ResolveValidCheckContractId(db, target);

        int reversed = 0;
        if (desiredStatus == CheckStatus.Cleared)
        {
            if (target.Status != CheckStatus.Cleared)
            {
                ClearCheckToPayment(db, target);
            }
            var linkedPays = db.PaymentRecords.Local.Where(p => p.BankCheckId == target.Id).ToList();
            if (linkedPays.Count == 0)
            {
                linkedPays = db.PaymentRecords.Where(p => p.BankCheckId == target.Id).ToList();
            }
            foreach (var pay in linkedPays.Where(p => p.IsConfirmed))
            {
                pay.ClientId = target.ClientId;
                pay.ContractId = target.ContractId;
                pay.Amount = target.Amount;
                pay.ReferenceNumber = $"شيك {target.CheckNumber} - {target.BankName}";
            }
        }
        else if (target.Status == CheckStatus.Cleared)
        {
            reversed = ReverseCheckPayment(db, target, desiredStatus, statusReason);
        }
        else
        {
            target.Status = desiredStatus;
            if (!string.IsNullOrWhiteSpace(statusReason))
            {
                var tag = desiredStatus == CheckStatus.Bounced ? "مرتجع" : "تعديل حالة";
                target.Notes = string.IsNullOrWhiteSpace(target.Notes)
                    ? $"{tag}: {statusReason.Trim()}"
                    : $"{target.Notes} | {tag}: {statusReason.Trim()}";
            }
        }
        return reversed;
    }

    /// <summary>
    /// عكس أثر شيك مرتجع على سجل المقبوضات إن كان قد سُوّي كدفعة سابقة حتى لا يظهر سداد وهمي.
    /// </summary>
    public static int BounceCheckWithReversal(AppDbContext db, BankCheck check, string? reason = null) =>
        ReverseCheckPayment(db, check, CheckStatus.Bounced, reason);

    public static void DeleteCheckWithReversal(AppDbContext db, BankCheck check)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(check);

        var linked = db.PaymentRecords.Local.Where(p => p.BankCheckId == check.Id).ToList();
        if (linked.Count == 0)
        {
            linked = db.PaymentRecords.Where(p => p.BankCheckId == check.Id).ToList();
        }
        if (linked.Count > 0)
        {
            db.PaymentRecords.RemoveRange(linked);
        }
        db.BankChecks.Remove(check);
    }

    public static (bool Ok, string Message) DeleteClientSafely(AppDbContext db, Client client)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(client);

        var hasContracts = db.Contracts.Any(c => c.ClientId == client.Id && c.Status != ContractStatus.Cancelled);
        var hasPayments = db.PaymentRecords.Any(p => p.ClientId == client.Id);
        var hasChecks = db.BankChecks.Any(ch => ch.ClientId == client.Id);
        if (hasContracts || hasPayments || hasChecks)
        {
            return (false, $"لا يمكن حذف العميل «{client.FullName}» لوجود عقود نشطة أو دفعات أو شيكات مرتبطة به.");
        }

        var cancelledContracts = db.Contracts.Where(c => c.ClientId == client.Id && c.Status == ContractStatus.Cancelled).ToList();
        if (cancelledContracts.Count > 0)
        {
            db.Contracts.RemoveRange(cancelledContracts);
        }
        db.Clients.Remove(client);
        return (true, $"تم حذف العميل «{client.FullName}» بنجاح.");
    }

    /// <summary>
    /// حذف عضو فريق بأمان تام: يتحقق من حماية الأدمن، وينقل أي مهام مرتبطة بالعضو تلقائياً
    /// إلى العضو المستلم المحدد أو المدير العام النشط، ويفصل ربط المصروفات التاريخية (SET NULL) مع حفظها محاسبياً.
    /// </summary>
    public static (bool Ok, string Message, int ReassignedTasks, string ReassignedToName) DeleteTeamMemberSafely(
        AppDbContext db,
        TeamMember member,
        Guid? reassignToMemberId = null,
        Guid? currentUserId = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(member);

        var roster = db.TeamMembers.AsNoTracking().ToList();
        var guard = EvaluateTeamMemberProtection(roster, member, TeamMemberMutationKind.Delete, currentUserId);
        if (!guard.Allowed)
        {
            return (false, guard.Reason, 0, string.Empty);
        }

        var assignedTasks = db.TaskItems.Where(t => t.AssignedToUserId == member.Id).ToList();
        int reassignedCount = 0;
        string reassignedName = string.Empty;

        if (assignedTasks.Count > 0)
        {
            TeamMember? recipient = null;
            if (reassignToMemberId.HasValue && reassignToMemberId.Value != member.Id)
            {
                recipient = roster.FirstOrDefault(m => m.Id == reassignToMemberId.Value && m.IsActive)
                            ?? roster.FirstOrDefault(m => m.Id == reassignToMemberId.Value);
            }
            recipient ??= roster.FirstOrDefault(m => m.Id != member.Id && m.IsActive && string.Equals(m.Username, "admin", StringComparison.OrdinalIgnoreCase))
                          ?? roster.FirstOrDefault(m => m.Id != member.Id && m.IsActive && m.Role == RoleType.Admin)
                          ?? roster.FirstOrDefault(m => m.Id != member.Id && m.IsActive);

            if (recipient == null)
            {
                return (false, $"لا يوجد عضو نشط آخر لنقل مهام «{member.FullName}» ({assignedTasks.Count}) إليه قبل الحذف.", 0, string.Empty);
            }

            foreach (var task in assignedTasks)
            {
                task.AssignedToUserId = recipient.Id;
            }
            reassignedCount = assignedTasks.Count;
            reassignedName = recipient.FullName;
        }

        var linkedExpenses = db.CompanyExpenses.Where(e => e.TeamMemberId == member.Id).ToList();
        foreach (var exp in linkedExpenses)
        {
            exp.TeamMemberId = null;
        }

        db.TeamMembers.Remove(member);
        var suffix = reassignedCount > 0
            ? $" (تم نقل {reassignedCount} مهمة تلقائياً إلى «{reassignedName}»)."
            : ".";
        return (true, $"تم حذف العضو «{member.FullName}» نهائياً{suffix}", reassignedCount, reassignedName);
    }

    public static void DeletePaymentWithCheckReversal(AppDbContext db, PaymentRecord pay)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(pay);

        if (pay.BankCheckId.HasValue)
        {
            var chk = db.BankChecks.Local.FirstOrDefault(c => c.Id == pay.BankCheckId.Value)
                      ?? db.BankChecks.FirstOrDefault(c => c.Id == pay.BankCheckId.Value);
            if (chk != null && chk.Status == CheckStatus.Cleared)
            {
                chk.Status = CheckStatus.InVault;
                chk.Notes = string.IsNullOrWhiteSpace(chk.Notes)
                    ? "أُعيد للخزنة بعد حذف الدفعة المرتبطة"
                    : $"{chk.Notes} [أعيد للخزنة بعد حذف الدفعة]";
            }
        }
        db.PaymentRecords.Remove(pay);
    }

    /// <summary>
    /// فحص وإصلاح الروابط الشاذة بين العملاء والعقود والدفعات والشيكات (مثل ربط دفعة عميل بعقد عميل آخر أو إبقاء دفعة شيك مرتجع مؤكدة).
    /// </summary>
    public static int RepairFinancialIntegrity(AppDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (db.Database.IsSqlite())
        {
            var connStr = db.Database.GetConnectionString();
            if (!string.IsNullOrWhiteSpace(connStr))
            {
                using var conn = new SqliteConnection(connStr);
                conn.Open();
                if (!TableExists(conn, "Contracts") || !TableExists(conn, "PaymentRecords") || !TableExists(conn, "BankChecks"))
                {
                    return 0;
                }
            }
        }

        int repaired = 0;

        var contractClientMap = db.Contracts
            .AsNoTracking()
            .Select(c => new { c.Id, c.ClientId })
            .ToDictionary(c => c.Id, c => c.ClientId);

        foreach (var pay in db.PaymentRecords.Where(p => p.ContractId != null).ToList())
        {
            if (!contractClientMap.TryGetValue(pay.ContractId!.Value, out var contractClientId) ||
                contractClientId != pay.ClientId)
            {
                pay.ContractId = null;
                repaired++;
            }
        }

        foreach (var chk in db.BankChecks.Where(c => c.ContractId != null).ToList())
        {
            if (!contractClientMap.TryGetValue(chk.ContractId!.Value, out var contractClientId) ||
                contractClientId != chk.ClientId)
            {
                chk.ContractId = null;
                repaired++;
            }
        }

        var nonClearedCheckIds = db.BankChecks
            .AsNoTracking()
            .Where(c => c.Status != CheckStatus.Cleared)
            .Select(c => c.Id)
            .ToHashSet();

        if (nonClearedCheckIds.Count > 0)
        {
            foreach (var pay in db.PaymentRecords.Where(p => p.BankCheckId != null && p.IsConfirmed).ToList())
            {
                if (nonClearedCheckIds.Contains(pay.BankCheckId!.Value))
                {
                    pay.IsConfirmed = false;
                    repaired++;
                }
            }
        }

        return repaired;
    }

    public static (bool Ok, string Message) DeleteContractSafely(AppDbContext db, Contract contract)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(contract);

        var hasConfirmedPayments = db.PaymentRecords.Any(p => p.ContractId == contract.Id && p.IsConfirmed);
        var hasActiveChecks = db.BankChecks.Any(c => c.ContractId == contract.Id && c.Status != CheckStatus.Bounced);
        if (hasConfirmedPayments || hasActiveChecks)
        {
            return (false, $"لا يمكن حذف العقد «{contract.Title}» لوجود دفعات مؤكدة أو شيكات فعّالة مرتبطة به؛ يمكنك تحويل حالته إلى «ملغي» أو عكس الدفعات أولاً للحفاظ على دقة الحسابات.");
        }

        var unconfirmedPays = db.PaymentRecords.Where(p => p.ContractId == contract.Id && !p.IsConfirmed).ToList();
        foreach (var p in unconfirmedPays) p.ContractId = null;

        var bouncedChecks = db.BankChecks.Where(c => c.ContractId == contract.Id && c.Status == CheckStatus.Bounced).ToList();
        foreach (var c in bouncedChecks) c.ContractId = null;

        var linkedTasks = db.TaskItems.Where(t => t.ContractId == contract.Id).ToList();
        foreach (var t in linkedTasks) t.ContractId = null;

        var items = db.ContractItems.Where(i => i.ContractId == contract.Id).ToList();
        if (items.Count > 0) db.ContractItems.RemoveRange(items);

        db.Contracts.Remove(contract);
        return (true, $"تم حذف العقد «{contract.Title}» وبنوده بنجاح.");
    }

    public static DateTime? NormalizeUtc(DateTime? dt)
    {
        if (!dt.HasValue) return null;
        return dt.Value.Kind switch
        {
            DateTimeKind.Utc => dt.Value,
            DateTimeKind.Local => dt.Value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(dt.Value, DateTimeKind.Utc)
        };
    }

    public static DateTime NormalizeUtc(DateTime dt) =>
        dt.Kind switch
        {
            DateTimeKind.Utc => dt,
            DateTimeKind.Local => dt.ToUniversalTime(),
            _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc)
        };

    public static TimeSpan ComputeLiveElapsed(TaskItem task, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (!task.IsTimerRunning || !task.TimerStartedAt.HasValue) return TimeSpan.Zero;
        var started = NormalizeUtc(task.TimerStartedAt.Value);
        var now = NormalizeUtc(nowUtc);
        var elapsed = now - started;
        return elapsed > TimeSpan.Zero ? elapsed : TimeSpan.Zero;
    }

    public static string FormatDurationHhMmSs(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) return "00:00:00";
        var totalHours = (int)Math.Floor(duration.TotalHours);
        return $"{totalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}";
    }

    public static string FormatTotalTaskDuration(TaskItem task, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(task);
        var loggedSeconds = (double)Math.Max(0m, task.ActualHoursSpent) * 3600d;
        var running = ComputeLiveElapsed(task, nowUtc);
        return FormatDurationHhMmSs(TimeSpan.FromSeconds(loggedSeconds) + running);
    }

    public static void StartTaskStopwatch(TaskItem task, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (task.IsTimerRunning) return;
        task.IsTimerRunning = true;
        task.TimerStartedAt = NormalizeUtc(nowUtc);
        if (task.Status == TaskItemStatus.Pending)
        {
            task.Status = TaskItemStatus.InProgress;
        }
    }

    /// <summary>
    /// تشغيل عداد المهمة مع إيقاف وحفظ أي عداد آخر جارٍ لنفس العضو تلقائياً لمنع تداخل الساعات.
    /// يُرجع قائمة المهام التي تم إيقافها تلقائياً حتى تُزامَن مع السحابة فوراً.
    /// </summary>
    public static List<TaskItem> StartTaskStopwatchExclusive(AppDbContext db, TaskItem target, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(target);
        var utc = NormalizeUtc(nowUtc);

        var otherRunning = db.TaskItems
            .Where(t => t.Id != target.Id && t.AssignedToUserId == target.AssignedToUserId && t.IsTimerRunning)
            .ToList();

        foreach (var prev in otherRunning)
        {
            StopTaskStopwatch(prev, utc);
        }

        StartTaskStopwatch(target, utc);
        return otherRunning;
    }

    public static StopwatchStopEvaluation EvaluateStopwatchStop(DateTime? startedAtUtc, DateTime nowUtc, decimal maxSafeSessionHours = 8.0m)
    {
        if (!startedAtUtc.HasValue) return new StopwatchStopEvaluation(0m, false);
        var elapsed = NormalizeUtc(nowUtc) - NormalizeUtc(startedAtUtc.Value);
        if (elapsed <= TimeSpan.Zero) return new StopwatchStopEvaluation(0m, false);
        var hrs = Math.Round((decimal)elapsed.TotalHours, 4, MidpointRounding.AwayFromZero);
        if (hrs < 0.0003m && elapsed.TotalSeconds >= 1) hrs = 0.0003m;
        return new StopwatchStopEvaluation(hrs, hrs > maxSafeSessionHours);
    }

    public static decimal StopTaskStopwatch(TaskItem task, DateTime nowUtc, decimal? overrideHours = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        decimal added = 0m;
        if (task.IsTimerRunning && task.TimerStartedAt.HasValue)
        {
            if (overrideHours.HasValue)
            {
                added = Math.Max(0m, Math.Round(overrideHours.Value, 4, MidpointRounding.AwayFromZero));
            }
            else
            {
                added = EvaluateStopwatchStop(task.TimerStartedAt, nowUtc, decimal.MaxValue).ElapsedHours;
            }
            task.ActualHoursSpent = Math.Round(task.ActualHoursSpent + added, 4, MidpointRounding.AwayFromZero);
        }
        task.IsTimerRunning = false;
        task.TimerStartedAt = null;
        return added;
    }

    public static List<MemberWorkloadSummary> ComputeMemberWorkloads(
        IEnumerable<TeamMember> members,
        IEnumerable<TaskItem> tasks,
        decimal monthlyCapacityHours = 40m)
    {
        var tasksByMember = tasks.GroupBy(t => t.AssignedToUserId).ToDictionary(g => g.Key, g => g.ToList());
        return members
            .Where(m => m.IsActive)
            .Select(m =>
            {
                var mine = tasksByMember.GetValueOrDefault(m.Id) ?? [];
                var open = mine.Where(t => t.Status != TaskItemStatus.Completed).ToList();
                var estOpen = open.Sum(t => t.EstimatedHours);
                var actual = mine.Sum(t => t.ActualHoursSpent);
                var pct = monthlyCapacityHours > 0
                    ? (int)Math.Min(100, Math.Round((double)(estOpen / monthlyCapacityHours) * 100))
                    : 0;
                return new MemberWorkloadSummary(
                    m.Id,
                    m.FullName,
                    m.Role.ToArabic(),
                    open.Count,
                    estOpen,
                    actual,
                    pct);
            })
            .OrderByDescending(w => w.EstimatedOpenHours)
            .ToList();
    }

    /// <summary>
    /// حساب الربحية الفعلية لكل عقد بربط قيمة العقد بساعات التنفيذ المسجلة (بما فيها العدادات النشطة لحظياً) × تكلفة الساعة الفعلية لأعضاء الفريق.
    /// </summary>
    public static List<ProjectProfitabilitySummary> ComputeProjectProfitabilities(
        IEnumerable<Contract> contracts,
        IEnumerable<TaskItem> tasks,
        IEnumerable<TeamMember> members,
        DateTime? nowUtc = null)
    {
        var utc = NormalizeUtc(nowUtc ?? DateTime.UtcNow);
        var rateByMember = members.ToDictionary(m => m.Id, m => m.HourlyRate);
        var tasksByContract = tasks
            .Where(t => t.ContractId.HasValue)
            .GroupBy(t => t.ContractId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var results = new List<ProjectProfitabilitySummary>();
        foreach (var c in contracts.Where(x => x.Status != ContractStatus.Cancelled))
        {
            var agreed = Math.Round(Math.Max(0m, c.TotalAmount), 2, MidpointRounding.AwayFromZero);
            var cTasks = tasksByContract.GetValueOrDefault(c.Id) ?? [];

            decimal totalHours = 0m;
            decimal laborCost = 0m;
            foreach (var t in cTasks)
            {
                var baseHours = Math.Max(0m, t.ActualHoursSpent);
                var liveHours = t.IsTimerRunning && t.TimerStartedAt.HasValue
                    ? (decimal)ComputeLiveElapsed(t, utc).TotalHours
                    : 0m;
                var effHours = baseHours + liveHours;
                var rate = rateByMember.TryGetValue(t.AssignedToUserId, out var r)
                    ? r
                    : (t.AssignedToUser?.HourlyRate ?? 50m);
                totalHours += effHours;
                laborCost += effHours * rate;
            }

            totalHours = Math.Round(totalHours, 2, MidpointRounding.AwayFromZero);
            laborCost = Math.Round(laborCost, 2, MidpointRounding.AwayFromZero);
            var netProfit = Math.Round(agreed - laborCost, 2, MidpointRounding.AwayFromZero);
            var marginPct = agreed > 0m
                ? Math.Round((netProfit / agreed) * 100m, 1, MidpointRounding.AwayFromZero)
                : (laborCost > 0m ? -100m : 0m);

            var (healthLabel, healthTone) = marginPct >= 50m
                ? ("مربح ممتاز", "green")
                : marginPct >= 25m
                    ? ("ربحية متوازنة", "blue")
                    : marginPct >= 0m
                        ? ("هامش ضيق", "amber")
                        : ("مرتفع التكلفة / خسارة", "red");

            results.Add(new ProjectProfitabilitySummary(
                c.Id,
                c.ContractNumber,
                c.Title,
                c.Client?.FullName ?? "عميل",
                agreed,
                totalHours,
                laborCost,
                netProfit,
                marginPct,
                healthLabel,
                healthTone,
                cTasks.Count,
                c.IsClientSigned));
        }

        return results
            .OrderByDescending(r => r.LoggedHours > 0m)
            .ThenBy(r => r.ProfitMarginPercent)
            .ThenByDescending(r => r.AgreedAmount)
            .ToList();
    }

    public static IReadOnlyList<ContractPackageTemplate> GetBuiltInContractTemplates() =>
    [
        new ContractPackageTemplate(
            "tpl_social_monthly",
            "باقة إدارة سوشيال ميديا شهرية",
            "تسويق ومحتوى",
            "إدارة حسابات السوشيال ميديا الشهرية وإنتاج المحتوى",
            "إدارة شاملة لحسابات التواصل الاجتماعي تشمل خطة محتوى شهرية، تصاميم إبداعية، ريلز احترافية وتقرير أداء شهري.",
            IsRetainer: true,
            DefaultDeliveryDays: 30,
            IsBuiltIn: true,
            Items:
            [
                new("خطة المحتوى الشهرية وكتابة النصوص", "جدولة 12 منشوراً + كتابة نصوص تسويقية مخصصة للهوية", 800m, RoleType.ProjectManager, 8),
                new("تصميم 12 بوست + 10 ستوري", "تصاميم جرافيك متوافقة مع الهوية البصرية للمنصات", 1200m, RoleType.Designer, 14),
                new("مونتاج 4 فيديوهات ريلز احترافية", "مونتاج ديناميكي مع مؤثرات صوتية ونصوص متحركة", 1000m, RoleType.VideoEditor, 10),
                new("إدارة الحملات الممولة وتقرير الأداء", "متابعة الإعلانات وتقديم تقرير نتائج شهري مفصل", 600m, RoleType.ProjectManager, 6)
            ]),
        new ContractPackageTemplate(
            "tpl_brand_identity",
            "باقة بناء هوية بصرية كاملة",
            "تصميم وهوية",
            "تصميم الهوية البصرية الشاملة ودليل العلامة التجارية",
            "تطوير هوية بصرية متكاملة تشمل الشعار الرئيسي والثانوي، لوحة الألوان والخطوط، القرطاسية، ودليل الاستخدام الرسمي (Brand Guidelines).",
            IsRetainer: false,
            DefaultDeliveryDays: 21,
            IsBuiltIn: true,
            Items:
            [
                new("تصميم الشعار (3 مقترحات أولية)", "دراسة العلامة وتقديم 3 أفكار مبتكرة مع جولتي تعديل", 1500m, RoleType.Designer, 14),
                new("نظام الألوان والخطوط والأنماط", "تحديد لوحة الألوان الرقمية والطباعية والخطوط المعتمدة", 700m, RoleType.Designer, 6),
                new("تطبيقات الهوية والقرطاسية والسوشيال", "بطاقات عمل، ورق رسمي، أختام، وقوالب منصات التواصل", 900m, RoleType.Designer, 8),
                new("كتيّب دليل الهوية (Brand Book PDF)", "ملف مرجعي شامل للاستخدام المستقبلي + الملفات المصدرية", 600m, RoleType.Designer, 6)
            ]),
        new ContractPackageTemplate(
            "tpl_web_store",
            "باقة موقع / متجر إلكتروني متكامل",
            "برمجة وتطوير",
            "تصميم وتطوير موقع إلكتروني احترافي متجاوب",
            "تصميم واجهات UX/UI حديثة، تطوير متجاوب سريع الأداء، ربط لوحة تحكم ونماذج تواصل وتحسين أولي لمحركات البحث (SEO).",
            IsRetainer: false,
            DefaultDeliveryDays: 35,
            IsBuiltIn: true,
            Items:
            [
                new("تصميم واجهات المستخدم (UI/UX)", "تصميم الصفحات الرئيسية والداخلية لسطح المكتب والجوال", 1800m, RoleType.Designer, 16),
                new("التطوير البرمجي ولوحة التحكم", "بناء الموقع بجميع الصفحات والنماذج ولوحة إدارة المحتوى", 3500m, RoleType.Developer, 36),
                new("الربط التقني والسرعة وSEO الأساسي", "ربط الدومين، شهادة SSL، تحسين السرعة وتجربة الأداء", 700m, RoleType.Developer, 8)
            ]),
        new ContractPackageTemplate(
            "tpl_reels_production",
            "باقة إنتاج ومونتاج ريلز احترافية",
            "فيديو وموشن",
            "إنتاج ومونتاج حزمة فيديوهات ريلز تسويقية",
            "كتابة سكريبتات قصيرة جذابة ومونتاج احترافي مع تلوين ومؤثرات بصرية وصوتية مخصصة لزيادة الوصول والتحويل.",
            IsRetainer: false,
            DefaultDeliveryDays: 14,
            IsBuiltIn: true,
            Items:
            [
                new("كتابة 8 سكريبتات ريلز إبداعية", "أفكار خطافية (Hooks) وسيناريو قصير لكل فيديو", 600m, RoleType.ProjectManager, 6),
                new("مونتاج 8 فيديوهات ريلز + تلوين", "مونتاج سريع الإيقاع مع ترجمة نصية ومؤثرات صوتية", 1800m, RoleType.VideoEditor, 18),
                new("تصميم أغلفة (Covers) احترافية", "تصميم 8 أغلفة متناسقة لصفحة الانستغرام وتيك توك", 400m, RoleType.Designer, 4)
            ])
    ];

    private static readonly JsonSerializerOptions TemplateJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static string SerializeContractTemplate(ContractPackageTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return JsonSerializer.Serialize(new
        {
            name = template.Name,
            category = template.Category,
            projectTitle = template.ProjectTitle,
            projectScope = template.ProjectScope,
            isRetainer = template.IsRetainer,
            defaultDeliveryDays = Math.Clamp(template.DefaultDeliveryDays, 1, 365),
            items = template.Items.Select(i => new
            {
                title = i.Title,
                description = i.Description,
                price = Math.Max(0m, i.Price),
                targetRole = (int)i.TargetRole,
                estimatedHours = Math.Max(1, i.EstimatedHours)
            }).ToList()
        }, TemplateJsonOptions);
    }

    public static List<ContractPackageTemplate> ParseSavedContractTemplates(IEnumerable<AgencyCustomExtension> extensions)
    {
        var list = new List<ContractPackageTemplate>();
        foreach (var ext in extensions.Where(e =>
                     e.IsEnabled &&
                     string.Equals(e.ExtensionType, "ContractTemplate", StringComparison.OrdinalIgnoreCase) &&
                     !string.IsNullOrWhiteSpace(e.PayloadJson)))
        {
            try
            {
                using var doc = JsonDocument.Parse(ext.PayloadJson);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;

                var name = root.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String
                    ? nEl.GetString() ?? ext.DisplayTitle : ext.DisplayTitle;
                var category = root.TryGetProperty("category", out var cEl) && cEl.ValueKind == JsonValueKind.String
                    ? cEl.GetString() ?? "قالب محفوظ" : "قالب محفوظ";
                var projTitle = root.TryGetProperty("projectTitle", out var ptEl) && ptEl.ValueKind == JsonValueKind.String
                    ? ptEl.GetString() ?? name : name;
                var scope = root.TryGetProperty("projectScope", out var scEl) && scEl.ValueKind == JsonValueKind.String
                    ? scEl.GetString() ?? string.Empty : string.Empty;
                var isRetainer = root.TryGetProperty("isRetainer", out var rEl) && rEl.ValueKind == JsonValueKind.True;
                var days = root.TryGetProperty("defaultDeliveryDays", out var dEl) && dEl.TryGetInt32(out var dVal)
                    ? Math.Clamp(dVal, 1, 365) : 30;

                var items = new List<ContractTemplateItem>();
                if (root.TryGetProperty("items", out var itemsEl) && itemsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var it in itemsEl.EnumerateArray())
                    {
                        var title = it.TryGetProperty("title", out var tEl) && tEl.ValueKind == JsonValueKind.String ? tEl.GetString() ?? string.Empty : string.Empty;
                        if (string.IsNullOrWhiteSpace(title)) continue;
                        var desc = it.TryGetProperty("description", out var deEl) && deEl.ValueKind == JsonValueKind.String ? deEl.GetString() ?? string.Empty : string.Empty;
                        var price = it.TryGetProperty("price", out var pEl) && pEl.TryGetDecimal(out var pVal) ? Math.Max(0m, pVal) : 0m;
                        var roleRaw = it.TryGetProperty("targetRole", out var roEl) && roEl.TryGetInt32(out var roVal) ? roVal : (int)RoleType.Designer;
                        var role = Enum.IsDefined(typeof(RoleType), roleRaw) ? (RoleType)roleRaw : RoleType.Designer;
                        var hrs = it.TryGetProperty("estimatedHours", out var hEl) && hEl.TryGetInt32(out var hVal) ? Math.Max(1, hVal) : 8;
                        items.Add(new ContractTemplateItem(title, desc, price, role, hrs));
                    }
                }

                if (items.Count > 0)
                {
                    list.Add(new ContractPackageTemplate(ext.Key, name, category, projTitle, scope, isRetainer, days, false, items));
                }
            }
            catch { }
        }
        return list;
    }

    public static void AdvanceRetainerBillingDate(Contract contract)
    {
        ArgumentNullException.ThrowIfNull(contract);
        var anchor = contract.NextBillingDate ?? DateTime.Today;
        var nextMonth = anchor.AddMonths(1);
        var safeDay = Math.Clamp(contract.BillingDay <= 0 ? anchor.Day : contract.BillingDay, 1, DateTime.DaysInMonth(nextMonth.Year, nextMonth.Month));
        contract.NextBillingDate = new DateTime(nextMonth.Year, nextMonth.Month, safeDay);
    }

    public static (Client Client, Contract Contract) ConvertLeadToClientAndContract(LeadProposal lead)
    {
        ArgumentNullException.ThrowIfNull(lead);
        if (string.Equals(lead.Status, "converted", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("تم تحويل عرض السعر هذا إلى عميل وعقد مسبقاً ولا يمكن تحويله مرتين.");
        }

        var client = new Client
        {
            FullName = lead.FullName.Trim(),
            CompanyName = lead.CompanyName.Trim(),
            Phone = lead.Phone.Trim(),
            Email = lead.Email.Trim(),
            Notes = "محول من عرض سعر معتمد"
        };

        var contract = new Contract
        {
            ClientId = client.Id,
            Title = lead.ProjectTitle.Trim(),
            TotalAmount = Math.Max(0m, lead.ProposedAmount),
            ProjectScope = lead.Scope.Trim(),
            Status = ContractStatus.Active,
            StartDate = DateTime.Now,
            DeliveryDeadline = DateTime.Now.AddDays(30)
        };

        lead.Status = "converted";
        lead.UpdatedAt = DateTime.UtcNow;
        return (client, contract);
    }

    public static List<UnifiedActivityItem> BuildUnifiedActivityFeed(
        IEnumerable<TaskItem> tasks,
        IEnumerable<PaymentRecord> payments,
        IEnumerable<BankCheck> checks,
        IEnumerable<CloudAdvanceRequestDto> advances,
        string? latestIncomingChatPreview = null)
    {
        var list = new List<UnifiedActivityItem>();

        foreach (var t in tasks.OrderByDescending(x => x.CompletedAt ?? x.CreatedAt).Take(8))
        {
            var ts = t.CompletedAt ?? t.CreatedAt;
            if (t.Status == TaskItemStatus.Completed)
            {
                list.Add(new UnifiedActivityItem(
                    $"تسليم مهمة: {t.Title}",
                    string.IsNullOrWhiteSpace(t.DeliverableLinkOrNotes) ? "تم الإنجاز بنسبة 100%" : t.DeliverableLinkOrNotes,
                    "مهمة مكتملة",
                    "green",
                    ts,
                    "Tasks"));
            }
            else if (!string.IsNullOrWhiteSpace(t.DeliverableLinkOrNotes))
            {
                list.Add(new UnifiedActivityItem(
                    $"تحديث مخرج: {t.Title}",
                    t.DeliverableLinkOrNotes,
                    "تسليم / مراجعة",
                    "blue",
                    ts,
                    "Tasks"));
            }
        }

        foreach (var p in payments.Where(x => x.IsConfirmed).OrderByDescending(x => x.PaymentDate).Take(6))
        {
            list.Add(new UnifiedActivityItem(
                $"سند قبض مؤكد بقيمة {CurrencyHelper.FormatIls(p.Amount)}",
                $"{p.Client?.FullName ?? "عميل"} • {p.Method.ToArabic()}",
                "مالية",
                "green",
                p.PaymentDate,
                "Clients"));
        }

        foreach (var ch in checks.Where(x => x.IsDueSoon || x.IsOverdue || x.Status == CheckStatus.Cleared || x.Status == CheckStatus.Bounced).Take(6))
        {
            var tone = ch.Status == CheckStatus.Bounced || ch.IsOverdue ? "red"
                     : ch.Status == CheckStatus.Cleared ? "green" : "amber";
            var label = ch.Status == CheckStatus.Cleared ? $"شيك محصّل #{ch.CheckNumber}"
                      : ch.Status == CheckStatus.Bounced ? $"شيك مرتجع #{ch.CheckNumber}"
                      : ch.IsOverdue ? $"شيك متأخر الصرف #{ch.CheckNumber}"
                      : $"شيك مستحق قريباً #{ch.CheckNumber}";
            list.Add(new UnifiedActivityItem(
                label,
                $"{ch.BankName} • {CurrencyHelper.FormatIls(ch.Amount)}",
                "شيكات",
                tone,
                ch.DueDate,
                "Checks"));
        }

        foreach (var adv in advances.OrderByDescending(x => x.CreatedAt).Take(5))
        {
            var stLabel = adv.Status == "pending" ? "طلب سلفة معلق"
                        : adv.Status == "approved" ? "طلب سلفة معتمد" : "طلب سلفة مرفوض";
            list.Add(new UnifiedActivityItem(
                $"{stLabel}: {CurrencyHelper.FormatIls(adv.Amount)}",
                string.IsNullOrWhiteSpace(adv.Reason) ? "من بوابة الفريق" : adv.Reason,
                "سلف سحابية",
                adv.Status == "pending" ? "amber" : "blue",
                adv.CreatedAt.ToLocalTime(),
                "CloudAdmin"));
        }

        if (!string.IsNullOrWhiteSpace(latestIncomingChatPreview))
        {
            list.Add(new UnifiedActivityItem(
                "رسالة واردة في بوابة Vivid Pulse",
                latestIncomingChatPreview,
                "محادثات",
                "blue",
                DateTime.Now,
                "CloudAdmin"));
        }

        return list
            .OrderByDescending(i => i.TimestampLocal)
            .Take(16)
            .ToList();
    }

    public static void EnsureLocalOperationsSchema(SqliteConnection conn)
    {
        EnsureColumn(conn, "Clients", "BrandColors", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(conn, "Clients", "BrandFonts", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(conn, "Clients", "BrandLinks", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(conn, "Clients", "LastCollectionReminderAtUtc", "TEXT NULL");

        EnsureColumn(conn, "Contracts", "IsRetainer", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(conn, "Contracts", "BillingDay", "INTEGER NOT NULL DEFAULT 1");
        EnsureColumn(conn, "Contracts", "NextBillingDate", "TEXT NULL");
        EnsureColumn(conn, "Contracts", "ClientSignedName", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(conn, "Contracts", "ClientSignedAtUtc", "TEXT NULL");
        EnsureColumn(conn, "Contracts", "ClientSignatureCode", "TEXT NOT NULL DEFAULT ''");

        EnsureColumn(conn, "PaymentRecords", "BankCheckId", "TEXT NULL");

        if (TableExists(conn, "PaymentRecords"))
        {
            using var idxCmd = conn.CreateCommand();
            idxCmd.CommandText = @"
                CREATE UNIQUE INDEX IF NOT EXISTS IX_PaymentRecords_BankCheckId
                ON PaymentRecords(BankCheckId)
                WHERE BankCheckId IS NOT NULL;";
            idxCmd.ExecuteNonQuery();
        }

        using var leadCmd = conn.CreateCommand();
        leadCmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS LeadProposals (
                Id TEXT NOT NULL PRIMARY KEY,
                FullName TEXT NOT NULL,
                CompanyName TEXT NOT NULL DEFAULT '',
                Phone TEXT NOT NULL DEFAULT '',
                Email TEXT NOT NULL DEFAULT '',
                ProjectTitle TEXT NOT NULL,
                ProposedAmount TEXT NOT NULL DEFAULT '0',
                Scope TEXT NOT NULL DEFAULT '',
                QuoteItemsJson TEXT NOT NULL DEFAULT '[]',
                QuoteValidityDays INTEGER NOT NULL DEFAULT 14,
                Status TEXT NOT NULL DEFAULT 'new',
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );";
        leadCmd.ExecuteNonQuery();
        EnsureColumn(conn, "LeadProposals", "QuoteItemsJson", "TEXT NOT NULL DEFAULT '[]'");
        EnsureColumn(conn, "LeadProposals", "QuoteValidityDays", "INTEGER NOT NULL DEFAULT 14");
    }

    private static bool IsSafeSqlIdentifier(string ident) =>
        !string.IsNullOrWhiteSpace(ident) &&
        (char.IsAsciiLetter(ident[0]) || ident[0] == '_') &&
        ident.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static bool TableExists(SqliteConnection conn, string table)
    {
        if (!IsSafeSqlIdentifier(table)) return false;
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=@name;";
        cmd.Parameters.AddWithValue("@name", table);
        return cmd.ExecuteScalar() is not null;
    }

    private static void EnsureColumn(SqliteConnection conn, string table, string colName, string colDef)
    {
        if (!IsSafeSqlIdentifier(table) || !IsSafeSqlIdentifier(colName))
            throw new ArgumentException("Invalid SQL identifier.");
        if (!TableExists(conn, table)) return;

        using var pragma = conn.CreateCommand();
        pragma.CommandText = $"PRAGMA table_info(\"{table}\");";
        using var reader = pragma.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader["name"]?.ToString(), colName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }
        reader.Close();

        using var alter = conn.CreateCommand();
        alter.CommandText = $"ALTER TABLE \"{table}\" ADD COLUMN \"{colName}\" {colDef};";
        alter.ExecuteNonQuery();
    }
}
