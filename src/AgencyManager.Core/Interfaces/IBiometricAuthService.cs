namespace AgencyManager.Core.Interfaces;

public sealed record BiometricAuthResult(bool Success, string Message);

public interface IBiometricAuthService
{
    Task<bool> IsAvailableAsync();
    Task<BiometricAuthResult> VerifyIdentityAsync(string promptMessage);
}
