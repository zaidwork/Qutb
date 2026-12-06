using AgencyManager.Core.Enums;

namespace AgencyManager.Infrastructure.Services;

/// <summary>
/// محرك الصلاحيات المبني على الأدوار (RBAC) للتحكم في الوصول للتبويبات والبيانات الحساسة.
/// </summary>
public static class RbacAuthorizationService
{
    public static bool CanAccessTab(RoleType role, string tabName)
    {
        if (role == RoleType.Admin) return true;
        if (tabName is "CloudAdmin" or "ZaidAi") return false;

        return role switch
        {
            RoleType.ProjectManager => tabName is "Dashboard" or "Contracts" or "Clients" or "Tasks" or "Messages" or "MyAdvances" or "ClientPortal" or "Files" or "Settings",
            RoleType.Developer or RoleType.Designer or RoleType.VideoEditor =>
                tabName is "Tasks" or "Messages" or "MyAdvances" or "Settings",
            _ => tabName is "Tasks" or "Messages" or "MyAdvances" or "Settings"
        };
    }

    public static bool CanAccessSettingsSection(RoleType role, string sectionKey)
    {
        if (role == RoleType.Admin) return true;

        // منع الأدوار غير الإدارية من إعدادات الأمان والمالية وقاعدة البيانات والتنبيهات
        return sectionKey is "profile" or "appearance" or "services" or "about";
    }

    public static bool CanViewFinancialTotals(RoleType role) =>
        role is RoleType.Admin or RoleType.ProjectManager;

    public static bool CanManageVault(RoleType role) =>
        role == RoleType.Admin;

    public static string GetDefaultLandingTab(RoleType role) => role switch
    {
        RoleType.Admin => "Dashboard",
        RoleType.ProjectManager => "Dashboard",
        _ => "Tasks"
    };
}
