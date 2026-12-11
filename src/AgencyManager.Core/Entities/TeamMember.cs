using AgencyManager.Core.Enums;

namespace AgencyManager.Core.Entities;

public class TeamMember
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string FullName { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string AccessPinHash { get; set; } = string.Empty;
    public RoleType Role { get; set; } = RoleType.Developer;
    public string CustomRoleKey { get; set; } = string.Empty;
    public string CustomRoleTitle { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public decimal MonthlyRateOrSalary { get; set; } // بالشيكل ₪
    public decimal HourlyRate => MonthlyRateOrSalary > 0 ? Math.Round(MonthlyRateOrSalary / 160m, 2, MidpointRounding.AwayFromZero) : 50; // سعر الساعة بالشيكل ₪
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public string DisplayRoleTitle => !string.IsNullOrWhiteSpace(CustomRoleTitle) ? CustomRoleTitle : Role.ToArabic();

    // علاقات
    public ICollection<TaskItem> AssignedTasks { get; set; } = new List<TaskItem>();
    public ICollection<CompanyExpense> MemberExpenses { get; set; } = new List<CompanyExpense>();
}
