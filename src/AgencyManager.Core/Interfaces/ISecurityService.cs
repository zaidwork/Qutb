namespace AgencyManager.Core.Interfaces;

public interface ISecurityService
{
    string HashPassword(string password);
    bool VerifyPassword(string password, string hashedPassword);
    string EncryptSecret(string plainText);
    string DecryptSecret(string cipherText);
    bool TryDecryptSecret(string cipherText, out string plainText);
    string SealRecord(string plainJson, string purpose);
    bool TryUnsealRecord(string sealedText, string purpose, out string plainJson);
    string ComputeHmac(string canonicalPayload, string purpose);
    bool VerifyHmac(string canonicalPayload, string purpose, string expectedSignatureBase64);
    string DeriveStorageDirectorySignature();
}
