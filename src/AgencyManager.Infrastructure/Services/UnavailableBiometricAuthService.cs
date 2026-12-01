using AgencyManager.Core.Interfaces;

namespace AgencyManager.Infrastructure.Services;

public class UnavailableBiometricAuthService : IBiometricAuthService
{
    public Task<bool> IsAvailableAsync() => Task.FromResult(false);

    public Task<BiometricAuthResult> VerifyIdentityAsync(string promptMessage) =>
        Task.FromResult(new BiometricAuthResult(false, "المصادقة الحيوية (Windows Hello) متاحة في تطبيق سطح المكتب لنظام ويندوز فقط."));
}
