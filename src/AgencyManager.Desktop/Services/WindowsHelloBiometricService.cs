using AgencyManager.Core.Interfaces;
using Windows.Security.Credentials.UI;

namespace AgencyManager.Desktop.Services;

public class WindowsHelloBiometricService : IBiometricAuthService
{
    public async Task<bool> IsAvailableAsync()
    {
        try
        {
            var availability = await UserConsentVerifier.CheckAvailabilityAsync();
            return availability == UserConsentVerifierAvailability.Available;
        }
        catch
        {
            return false;
        }
    }

    public async Task<BiometricAuthResult> VerifyIdentityAsync(string promptMessage)
    {
        try
        {
            var availability = await UserConsentVerifier.CheckAvailabilityAsync();
            if (availability != UserConsentVerifierAvailability.Available)
            {
                return new BiometricAuthResult(false, "Windows Hello غير مُعد أو غير متاح على هذا الجهاز.");
            }

            var result = await UserConsentVerifier.RequestVerificationAsync(promptMessage);
            return result switch
            {
                UserConsentVerificationResult.Verified => new BiometricAuthResult(true, "تم التحقق الحيوي بنجاح."),
                UserConsentVerificationResult.Canceled => new BiometricAuthResult(false, "تم إلغاء عملية التحقق من قبل المستخدم."),
                UserConsentVerificationResult.RetriesExhausted => new BiometricAuthResult(false, "تم استنفاد محاولات التحقق الحيوي."),
                _ => new BiometricAuthResult(false, "تعذر إتمام التحقق عبر Windows Hello.")
            };
        }
        catch (Exception ex)
        {
            return new BiometricAuthResult(false, $"خطأ في التحقق الحيوي: {ex.Message}");
        }
    }
}
