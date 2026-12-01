using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using AgencyManager.Core.Interfaces;

namespace AgencyManager.Infrastructure.Services;

/// <summary>
/// خدمة التشفير والتجزئة المحصنة:
/// - مفتاح رئيسي عشوائي 256-bit لكل تثبيت محمي عبر Windows DPAPI مع نسخة احتياطية متزامنة.
/// - تشفير موثّق AES-256-GCM (AEAD) يضمن السرية وسلامة البيانات من التلاعب.
/// - تجزئة كلمات المرور والرموز عبر PBKDF2-SHA256 (310,000 تكرار) مع Salt عشوائي ومقارنة ثابتة الزمن.
/// </summary>
public class SecurityService : ISecurityService
{
    private const string SecretCipherPrefix = "v2:";
    private const string DpapiEnvelopePrefix = "DPAPI2:";
    private const string RawEnvelopePrefix = "RAW2:";
    private const string Pbkdf2Prefix = "pbkdf2-sha256";
    private const int Pbkdf2Iterations = 310_000;
    private const int SaltSizeBytes = 16;
    private const int HashSizeBytes = 32;
    private const int NonceSizeBytes = 12;
    private const int TagSizeBytes = 16;

    private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("AgencyManager.DPAPI.MasterEntropy.v2");

    private readonly string _primaryKeyFilePath;
    private readonly string _backupKeyFilePath;
    private readonly object _keyLock = new();
    private byte[]? _cachedMasterKey;

    public SecurityService() : this(null, null)
    {
    }

    public SecurityService(string? primaryKeyDir, string? backupKeyDir)
    {
        var resolvedPrimaryDir = string.IsNullOrWhiteSpace(primaryKeyDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgencyManager")
            : primaryKeyDir;

        var resolvedBackupDir = string.IsNullOrWhiteSpace(backupKeyDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AgencyManager")
            : backupKeyDir;

        _primaryKeyFilePath = Path.Combine(resolvedPrimaryDir, "vault_master.dpapi");
        _backupKeyFilePath = Path.Combine(resolvedBackupDir, ".vault_master_backup.dpapi");
    }

    public string HashPassword(string password)
    {
        if (string.IsNullOrEmpty(password)) return string.Empty;

        var salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
        var derived = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            Pbkdf2Iterations,
            HashAlgorithmName.SHA256,
            HashSizeBytes);

        return $"{Pbkdf2Prefix}${Pbkdf2Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(derived)}";
    }

    public bool VerifyPassword(string password, string hashedPassword)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrWhiteSpace(hashedPassword))
        {
            return false;
        }

        var parts = hashedPassword.Split('$');
        if (parts.Length != 4 || !string.Equals(parts[0], Pbkdf2Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        if (!int.TryParse(parts[1], out int iterations) || iterations < 10_000 || iterations > 2_000_000)
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expectedHash = Convert.FromBase64String(parts[3]);
            if (salt.Length < SaltSizeBytes || expectedHash.Length != HashSizeBytes)
            {
                return false;
            }
            var actualHash = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(password),
                salt,
                iterations,
                HashAlgorithmName.SHA256,
                expectedHash.Length);

            return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        }
        catch
        {
            return false;
        }
    }

    public string EncryptSecret(string plainText)
    {
        if (string.IsNullOrEmpty(plainText)) return string.Empty;

        var key = DeriveSubkey("AgencyManager.VaultSecret.AesGcm.v2");
        return SealBytes(Encoding.UTF8.GetBytes(plainText), key, SecretCipherPrefix);
    }

    public string DecryptSecret(string cipherText)
    {
        if (string.IsNullOrEmpty(cipherText)) return string.Empty;

        return TryDecryptSecret(cipherText, out var plainText)
            ? plainText
            : "خطأ في فك التشفير";
    }

    public bool TryDecryptSecret(string cipherText, out string plainText)
    {
        plainText = string.Empty;
        if (string.IsNullOrEmpty(cipherText))
        {
            return false;
        }

        if (!cipherText.StartsWith(SecretCipherPrefix, StringComparison.Ordinal))
        {
            // دعم رفض البيانات المشفرة بالصيغة القديمة أو غير الموثّقة بأمان
            return false;
        }

        var key = DeriveSubkey("AgencyManager.VaultSecret.AesGcm.v2");
        if (TryUnsealBytes(cipherText, key, SecretCipherPrefix, out var plainBytes))
        {
            plainText = Encoding.UTF8.GetString(plainBytes);
            return true;
        }

        return false;
    }

    public string SealRecord(string plainJson, string purpose)
    {
        if (string.IsNullOrEmpty(plainJson))
        {
            throw new ArgumentException("Record payload cannot be empty.", nameof(plainJson));
        }

        var key = DeriveSubkey(purpose);
        return SealBytes(Encoding.UTF8.GetBytes(plainJson), key, SecretCipherPrefix);
    }

    public bool TryUnsealRecord(string sealedText, string purpose, out string plainJson)
    {
        plainJson = string.Empty;
        if (string.IsNullOrWhiteSpace(sealedText))
        {
            return false;
        }

        var key = DeriveSubkey(purpose);
        if (TryUnsealBytes(sealedText, key, SecretCipherPrefix, out var plainBytes))
        {
            plainJson = Encoding.UTF8.GetString(plainBytes);
            return true;
        }

        return false;
    }

    public string ComputeHmac(string canonicalPayload, string purpose)
    {
        var hmacKey = DeriveSubkey(purpose);
        var payloadBytes = Encoding.UTF8.GetBytes(canonicalPayload);
        var tag = HMACSHA256.HashData(hmacKey, payloadBytes);
        return Convert.ToBase64String(tag);
    }

    public bool VerifyHmac(string canonicalPayload, string purpose, string expectedSignatureBase64)
    {
        if (string.IsNullOrWhiteSpace(canonicalPayload) || string.IsNullOrWhiteSpace(expectedSignatureBase64))
        {
            return false;
        }

        try
        {
            var hmacKey = DeriveSubkey(purpose);
            var payloadBytes = Encoding.UTF8.GetBytes(canonicalPayload);
            var actualTag = HMACSHA256.HashData(hmacKey, payloadBytes);
            var expectedTag = Convert.FromBase64String(expectedSignatureBase64);
            return actualTag.Length == expectedTag.Length &&
                   CryptographicOperations.FixedTimeEquals(actualTag, expectedTag);
        }
        catch
        {
            return false;
        }
    }

    public string DeriveStorageDirectorySignature()
    {
        var tagKey = DeriveSubkey("AgencyManager.StorageSignature.v2");
        return Convert.ToHexString(SHA256.HashData(tagKey)).Substring(0, 16);
    }

    private byte[] DeriveSubkey(string purpose)
    {
        var master = GetOrCreateMasterKey();
        return HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            master,
            32,
            info: Encoding.UTF8.GetBytes(purpose));
    }

    private byte[] GetOrCreateMasterKey()
    {
        lock (_keyLock)
        {
            if (_cachedMasterKey != null && _cachedMasterKey.Length == 32)
            {
                return _cachedMasterKey;
            }

            bool primaryMissing = !File.Exists(_primaryKeyFilePath);
            if (!primaryMissing && TryLoadMasterKey(_primaryKeyFilePath, out var loadedFromPrimary))
            {
                _cachedMasterKey = loadedFromPrimary;
                EnsureProtectedKeySaved(_backupKeyFilePath, loadedFromPrimary);
                return _cachedMasterKey;
            }

            bool backupMissing = !File.Exists(_backupKeyFilePath);
            if (!backupMissing && TryLoadMasterKey(_backupKeyFilePath, out var loadedFromBackup))
            {
                _cachedMasterKey = loadedFromBackup;
                if (primaryMissing)
                {
                    EnsureProtectedKeySaved(_primaryKeyFilePath, loadedFromBackup);
                }
                return _cachedMasterKey;
            }

            if (!primaryMissing || !backupMissing)
            {
                throw new InvalidOperationException("يوجد ملف مفتاح تشفير قائم لكن تعذرت قراءته حالياً؛ تم منع الكتابة فوقه لحماية البيانات.");
            }

            var newMasterKey = RandomNumberGenerator.GetBytes(32);
            SaveProtectedMasterKey(_primaryKeyFilePath, newMasterKey);
            SaveProtectedMasterKey(_backupKeyFilePath, newMasterKey);
            _cachedMasterKey = newMasterKey;
            return _cachedMasterKey;
        }
    }

    private static bool TryLoadMasterKey(string path, out byte[] keyBytes)
    {
        keyBytes = Array.Empty<byte>();
        if (!File.Exists(path)) return false;

        try
        {
            var content = File.ReadAllText(path, Encoding.UTF8).Trim();
            if (content.StartsWith(DpapiEnvelopePrefix, StringComparison.Ordinal))
            {
                if (!OperatingSystem.IsWindows()) return false;
                var protectedBytes = Convert.FromBase64String(content.Substring(DpapiEnvelopePrefix.Length));
                var unprotected = UnprotectWithWindowsDpapi(protectedBytes);
                if (unprotected.Length == 32)
                {
                    keyBytes = unprotected;
                    return true;
                }
            }
            else if (content.StartsWith(RawEnvelopePrefix, StringComparison.Ordinal) && !OperatingSystem.IsWindows())
            {
                var rawBytes = Convert.FromBase64String(content.Substring(RawEnvelopePrefix.Length));
                if (rawBytes.Length == 32)
                {
                    keyBytes = rawBytes;
                    return true;
                }
            }
        }
        catch (IOException ex)
        {
            throw new IOException($"تعذرت قراءة ملف المفتاح الرئيسي مؤقتاً: {path}", ex);
        }
        catch (CryptographicException)
        {
            keyBytes = Array.Empty<byte>();
        }
        catch (FormatException)
        {
            keyBytes = Array.Empty<byte>();
        }

        return false;
    }

    private static void EnsureProtectedKeySaved(string path, byte[] masterKey)
    {
        if (!File.Exists(path))
        {
            SaveProtectedMasterKey(path, masterKey);
        }
    }

    private static void SaveProtectedMasterKey(string path, byte[] masterKey)
    {
        string serialized;
        if (OperatingSystem.IsWindows())
        {
            var protectedBytes = ProtectWithWindowsDpapi(masterKey);
            serialized = DpapiEnvelopePrefix + Convert.ToBase64String(protectedBytes);
        }
        else
        {
            serialized = RawEnvelopePrefix + Convert.ToBase64String(masterKey);
        }

        AtomicFileWriter.WriteAllTextAtomic(path, serialized, Encoding.UTF8, restrictiveUnixMode: true);
    }

    private static string SealBytes(byte[] plainBytes, byte[] key, string prefix)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceSizeBytes);
        var cipherBytes = new byte[plainBytes.Length];
        var tag = new byte[TagSizeBytes];

        using var aes = new AesGcm(key, TagSizeBytes);
        aes.Encrypt(nonce, plainBytes, cipherBytes, tag);

        var combined = new byte[NonceSizeBytes + TagSizeBytes + cipherBytes.Length];
        Buffer.BlockCopy(nonce, 0, combined, 0, NonceSizeBytes);
        Buffer.BlockCopy(tag, 0, combined, NonceSizeBytes, TagSizeBytes);
        Buffer.BlockCopy(cipherBytes, 0, combined, NonceSizeBytes + TagSizeBytes, cipherBytes.Length);

        return prefix + Convert.ToBase64String(combined);
    }

    private static bool TryUnsealBytes(string token, byte[] key, string expectedPrefix, out byte[] plainBytes)
    {
        plainBytes = Array.Empty<byte>();
        try
        {
            if (!token.StartsWith(expectedPrefix, StringComparison.Ordinal))
            {
                return false;
            }

            var combined = Convert.FromBase64String(token.Substring(expectedPrefix.Length));
            var headerSize = NonceSizeBytes + TagSizeBytes;
            if (combined.Length < headerSize)
            {
                return false;
            }

            var nonce = combined.AsSpan(0, NonceSizeBytes);
            var tag = combined.AsSpan(NonceSizeBytes, TagSizeBytes);
            var cipherBytes = combined.AsSpan(headerSize);
            var decrypted = new byte[cipherBytes.Length];

            using var aes = new AesGcm(key, TagSizeBytes);
            aes.Decrypt(nonce, cipherBytes, tag, decrypted);

            plainBytes = decrypted;
            return true;
        }
        catch
        {
            plainBytes = Array.Empty<byte>();
            return false;
        }
    }

    // ---------------------------------------------------------------------
    // Windows DPAPI P/Invoke (crypt32.dll) — حماية مفتاح التثبيت بحساب المستخدم
    // ---------------------------------------------------------------------
    private const int CryptProtectUiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static byte[] ProtectWithWindowsDpapi(byte[] plainBytes)
    {
        var inputBlob = new DataBlob();
        var entropyBlob = new DataBlob();
        var outputBlob = new DataBlob();

        try
        {
            inputBlob.pbData = Marshal.AllocHGlobal(plainBytes.Length);
            inputBlob.cbData = plainBytes.Length;
            Marshal.Copy(plainBytes, 0, inputBlob.pbData, plainBytes.Length);

            entropyBlob.pbData = Marshal.AllocHGlobal(DpapiEntropy.Length);
            entropyBlob.cbData = DpapiEntropy.Length;
            Marshal.Copy(DpapiEntropy, 0, entropyBlob.pbData, DpapiEntropy.Length);

            if (!CryptProtectData(
                ref inputBlob,
                "AgencyManager Master Vault Key",
                ref entropyBlob,
                IntPtr.Zero,
                IntPtr.Zero,
                CryptProtectUiForbidden,
                out outputBlob))
            {
                throw new CryptographicException($"Windows DPAPI protection failed (Error: {Marshal.GetLastWin32Error()}).");
            }

            var protectedBytes = new byte[outputBlob.cbData];
            Marshal.Copy(outputBlob.pbData, protectedBytes, 0, outputBlob.cbData);
            return protectedBytes;
        }
        finally
        {
            if (inputBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inputBlob.pbData);
            if (entropyBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(entropyBlob.pbData);
            if (outputBlob.pbData != IntPtr.Zero) LocalFree(outputBlob.pbData);
        }
    }

    private static byte[] UnprotectWithWindowsDpapi(byte[] protectedBytes)
    {
        var inputBlob = new DataBlob();
        var entropyBlob = new DataBlob();
        var outputBlob = new DataBlob();

        try
        {
            inputBlob.pbData = Marshal.AllocHGlobal(protectedBytes.Length);
            inputBlob.cbData = protectedBytes.Length;
            Marshal.Copy(protectedBytes, 0, inputBlob.pbData, protectedBytes.Length);

            entropyBlob.pbData = Marshal.AllocHGlobal(DpapiEntropy.Length);
            entropyBlob.cbData = DpapiEntropy.Length;
            Marshal.Copy(DpapiEntropy, 0, entropyBlob.pbData, DpapiEntropy.Length);

            if (!CryptUnprotectData(
                ref inputBlob,
                IntPtr.Zero,
                ref entropyBlob,
                IntPtr.Zero,
                IntPtr.Zero,
                CryptProtectUiForbidden,
                out outputBlob))
            {
                throw new CryptographicException($"Windows DPAPI unprotection failed (Error: {Marshal.GetLastWin32Error()}).");
            }

            var plainBytes = new byte[outputBlob.cbData];
            Marshal.Copy(outputBlob.pbData, plainBytes, 0, outputBlob.cbData);
            return plainBytes;
        }
        finally
        {
            if (inputBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inputBlob.pbData);
            if (entropyBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(entropyBlob.pbData);
            if (outputBlob.pbData != IntPtr.Zero) LocalFree(outputBlob.pbData);
        }
    }
}
