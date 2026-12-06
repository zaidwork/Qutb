using System.Reflection;

namespace AgencyManager.Core.Common;

/// <summary>
/// مصدر الحقيقة الموحد لإصدار المنظومة ومستودع التحديثات الرسمي على GitHub.
/// </summary>
public static class AppVersionInfo
{
    public const string ProductName = "Qutb / Vivid Pulse";
    public const string DefaultGitHubOwner = "zaidwork";
    public const string DefaultGitHubRepo = "Qutb";
    public const string DefaultWebPortalBaseUrl = "https://vivid-pulsee.netlify.app";
    public const string CurrentFallbackVersion = "3.4.0";

    public static string GetCurrentVersion()
    {
        try
        {
            var entry = Assembly.GetEntryAssembly();
            var infoAttr = entry?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(infoAttr))
            {
                var clean = infoAttr.Split('+')[0].Trim().TrimStart('v', 'V');
                if (IsMeaningfulVersion(clean)) return clean;
            }

            var ver = entry?.GetName().Version;
            if (ver != null)
            {
                var formatted = $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}";
                if (IsMeaningfulVersion(formatted)) return formatted;
            }
        }
        catch { }

        return CurrentFallbackVersion;
    }

    private static bool IsMeaningfulVersion(string v)
    {
        if (string.IsNullOrWhiteSpace(v)) return false;
        // تجاهل 1.0.0 الافتراضي في مشاريع الاختبار غير المرقمة
        return !string.Equals(v, "1.0.0", StringComparison.Ordinal) &&
               !string.Equals(v, "0.0.0", StringComparison.Ordinal);
    }
}
