using AgencyManager.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace AgencyManager.Infrastructure.Data;

public class AppDbContext : DbContext
{
    private static readonly HashSet<Type> SyncableEntityTypes =
    [
        typeof(Client),
        typeof(TeamMember),
        typeof(Contract),
        typeof(ContractItem),
        typeof(TaskItem),
        typeof(PaymentRecord),
        typeof(BankCheck),
        typeof(SubscriptionItem),
        typeof(CompanyExpense),
        typeof(LeadProposal),
        typeof(ZaidMemoryItem),
        typeof(ZaidChatMessage),
        typeof(AgencyCustomExtension),
        typeof(EntityCustomValue)
    ];

    /// <summary>
    /// يُفعّل أثناء حفظ البيانات المسحوبة من السحابة حتى لا تُطلق عملية مزامنة ارتدادية (Echo Loop).
    /// </summary>
    public bool SuppressSyncNotification { get; set; }

    /// <summary>
    /// حدث فوري يُطلق تلقائياً فقط عند حدوث إضافة أو تعديل أو حذف محلي في أي جدول مرتبط بالمزامنة السحابية.
    /// </summary>
    public static event Action? OnSyncableLocalDataChanged;

    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    private bool HasPendingSyncableChanges()
    {
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted &&
                SyncableEntityTypes.Contains(entry.Entity.GetType()))
            {
                return true;
            }
        }
        return false;
    }

    private static void RaiseSyncableLocalDataChanged()
    {
        try { OnSyncableLocalDataChanged?.Invoke(); } catch { }
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        var shouldNotify = !SuppressSyncNotification && HasPendingSyncableChanges();
        var written = base.SaveChanges(acceptAllChangesOnSuccess);
        if (written > 0 && shouldNotify)
        {
            RaiseSyncableLocalDataChanged();
        }
        return written;
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var shouldNotify = !SuppressSyncNotification && HasPendingSyncableChanges();
        var written = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        if (written > 0 && shouldNotify)
        {
            RaiseSyncableLocalDataChanged();
        }
        return written;
    }

    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();
    public DbSet<Client> Clients => Set<Client>();
    public DbSet<Contract> Contracts => Set<Contract>();
    public DbSet<ContractItem> ContractItems => Set<ContractItem>();
    public DbSet<TaskItem> TaskItems => Set<TaskItem>();
    public DbSet<PaymentRecord> PaymentRecords => Set<PaymentRecord>();
    public DbSet<VaultCredential> VaultCredentials => Set<VaultCredential>();
    public DbSet<SubscriptionItem> SubscriptionItems => Set<SubscriptionItem>();
    public DbSet<CompanyExpense> CompanyExpenses => Set<CompanyExpense>();
    public DbSet<BankCheck> BankChecks => Set<BankCheck>();
    public DbSet<SecurityState> SecurityStates => Set<SecurityState>();
    public DbSet<SecurityAuditLog> SecurityAuditLogs => Set<SecurityAuditLog>();
    public DbSet<LeadProposal> LeadProposals => Set<LeadProposal>();
    public DbSet<ZaidMemoryItem> ZaidMemoryItems => Set<ZaidMemoryItem>();
    public DbSet<ZaidChatMessage> ZaidChatMessages => Set<ZaidChatMessage>();
    public DbSet<AgencyCustomExtension> AgencyCustomExtensions => Set<AgencyCustomExtension>();
    public DbSet<EntityCustomValue> EntityCustomValues => Set<EntityCustomValue>();
    public DbSet<AgencyExtensionRevision> AgencyExtensionRevisions => Set<AgencyExtensionRevision>();
    public DbSet<ArchivedDocument> ArchivedDocuments => Set<ArchivedDocument>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // ضبط علاقة العقد بالعميل
        modelBuilder.Entity<Contract>()
            .HasOne(c => c.Client)
            .WithMany(cl => cl.Contracts)
            .HasForeignKey(c => c.ClientId)
            .OnDelete(DeleteBehavior.Restrict);

        // ضبط علاقة بنود العقد
        modelBuilder.Entity<ContractItem>()
            .HasOne(ci => ci.Contract)
            .WithMany(c => c.Items)
            .HasForeignKey(ci => ci.ContractId)
            .OnDelete(DeleteBehavior.Cascade);

        // ضبط علاقة المهام بالعقد
        modelBuilder.Entity<TaskItem>()
            .HasOne(t => t.Contract)
            .WithMany(c => c.GeneratedTasks)
            .HasForeignKey(t => t.ContractId)
            .OnDelete(DeleteBehavior.SetNull);

        // ضبط علاقة المهام بعضو الفريق المكلف
        modelBuilder.Entity<TaskItem>()
            .HasOne(t => t.AssignedToUser)
            .WithMany(u => u.AssignedTasks)
            .HasForeignKey(t => t.AssignedToUserId)
            .OnDelete(DeleteBehavior.Restrict);

        // ضبط علاقة سندات الدفع بالعميل
        modelBuilder.Entity<PaymentRecord>()
            .HasOne(p => p.Client)
            .WithMany(cl => cl.Payments)
            .HasForeignKey(p => p.ClientId)
            .OnDelete(DeleteBehavior.Restrict);

        // ضبط علاقة سندات الدفع بالعقد
        modelBuilder.Entity<PaymentRecord>()
            .HasOne(p => p.Contract)
            .WithMany(c => c.Payments)
            .HasForeignKey(p => p.ContractId)
            .OnDelete(DeleteBehavior.SetNull);

        // خزنة كلمات المرور مع العميل (اختياري)
        modelBuilder.Entity<VaultCredential>()
            .HasOne(v => v.Client)
            .WithMany(cl => cl.Credentials)
            .HasForeignKey(v => v.ClientId)
            .OnDelete(DeleteBehavior.SetNull);

        // مصاريف الشركة وعضو الفريق
        modelBuilder.Entity<CompanyExpense>()
            .HasOne(e => e.TeamMember)
            .WithMany(m => m.MemberExpenses)
            .HasForeignKey(e => e.TeamMemberId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<CompanyExpense>()
            .HasIndex(e => e.AdvanceRequestId)
            .IsUnique()
            .HasFilter("AdvanceRequestId IS NOT NULL");

        // ضبط علاقة الشيكات المصرفية
        modelBuilder.Entity<BankCheck>()
            .HasOne(b => b.Client)
            .WithMany(cl => cl.Checks)
            .HasForeignKey(b => b.ClientId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<BankCheck>()
            .HasOne(b => b.Contract)
            .WithMany(c => c.Checks)
            .HasForeignKey(b => b.ContractId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<PaymentRecord>()
            .HasIndex(p => p.BankCheckId)
            .IsUnique()
            .HasFilter("BankCheckId IS NOT NULL");

        modelBuilder.Entity<ZaidMemoryItem>()
            .HasIndex(m => m.Key)
            .IsUnique();

        modelBuilder.Entity<ZaidChatMessage>()
            .HasIndex(m => m.CreatedAtUtc);

        modelBuilder.Entity<AgencyCustomExtension>()
            .HasIndex(e => new { e.ExtensionType, e.Key })
            .IsUnique();

        modelBuilder.Entity<EntityCustomValue>()
            .HasIndex(v => new { v.EntityType, v.EntityId, v.FieldKey })
            .IsUnique();

        modelBuilder.Entity<EntityCustomValue>()
            .HasIndex(v => new { v.EntityType, v.FieldKey });

        modelBuilder.Entity<AgencyExtensionRevision>()
            .HasIndex(r => r.CreatedAtUtc);

        modelBuilder.Entity<Contract>()
            .HasIndex(c => new { c.Status, c.CreatedAt });

        modelBuilder.Entity<TaskItem>()
            .HasIndex(t => new { t.Status, t.Deadline });

        modelBuilder.Entity<PaymentRecord>()
            .HasIndex(p => new { p.IsConfirmed, p.PaymentDate });

        modelBuilder.Entity<BankCheck>()
            .HasIndex(b => new { b.Status, b.DueDate });

        modelBuilder.Entity<CompanyExpense>()
            .HasIndex(e => new { e.ExpenseDate, e.Category });

        modelBuilder.Entity<LeadProposal>()
            .HasIndex(l => new { l.Status, l.CreatedAt });

        modelBuilder.Entity<SecurityAuditLog>()
            .HasIndex(l => l.TimestampUtc);

        modelBuilder.Entity<ArchivedDocument>()
            .HasIndex(d => d.CreatedAtUtc);

        modelBuilder.Entity<ArchivedDocument>()
            .HasIndex(d => new { d.Category, d.CreatedAtUtc });
    }
}
