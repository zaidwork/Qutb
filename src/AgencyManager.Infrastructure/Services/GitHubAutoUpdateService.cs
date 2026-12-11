using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AgencyManager.Core.Common;
using AgencyManager.Core.Enums;
using AgencyManager.Core.Interfaces;
using AgencyManager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgencyManager.Infrastructure.Services;

public sealed class GitHubUpdateManifest
{
    [JsonPropertyName("version")] public string Version { get; set; } = string.Empty;
    [JsonPropertyName("tag")] public string Tag { get; set; } = string.Empty;
    [JsonPropertyName("release_notes")] public string ReleaseNotes { get; set; } = string.Empty;
    [JsonPropertyName("package_file")] public string PackageFileName { get; set; } = string.Empty;
    [JsonPropertyName("sha256")] public string PackageSha256 { get; set; } = string.Empty;
    [JsonPropertyName("package_type")] public string PackageType { get; set; } = "zip"; // zip | installer
    [JsonPropertyName("entry_executable")] public string EntryExecutable { get; set; } = "AgencyManager.Desktop.exe";
    [JsonPropertyName("mandatory")] public bool Mandatory { get; set; }
    [JsonPropertyName("published_at_utc")] public DateTime? PublishedAtUtc { get; set; }
    [JsonPropertyName("signature_ecdsa_p256")] public string SignatureEcdsaP256 { get; set; } = string.Empty;
}

public sealed record UpdateCheckResult(
    bool Ok,
    bool UpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseTag,
    string ReleaseTitle,
    string ReleaseNotes,
    string HtmlReleaseUrl,
    string DownloadUrl,
    string ExpectedSha256,
    string PackageFileName,
    string PackageType,
    string EntryExecutable,
    long SizeBytes,
    bool IsMandatory,
    string Message,
    string? ErrorDetail = null,
    string SourceRepository = "zaidwork/Qutb",
    string ManifestSignature = "");

public sealed record UpdateProgressInfo(
    string StageArabic,
    int Percent,
    long BytesDownloaded,
    long TotalBytes);

public sealed record UpdateStageResult(
    bool Success,
    string Message,
    string? StagedPackagePath = null,
    string? ExtractedDir = null,
    string? UpdaterScriptPath = null,
    string? BackupFilePath = null,
    string? EntryExecutable = null);

public sealed record UpdateCleanupReport(
    int RemovedStagingDirs,
    int RemovedOldBackups,
    int RemovedTempFiles,
    int TrimmedLogs,
    long FreedBytes);

/// <summary>
/// محرك التحديثات الذرّي الكامل المرتبط بـ GitHub Releases (zaidwork/Qutb):
/// - يدعم التحديثات الصغيرة والضخمة (استبدال كامل حزمة التشغيل 100% عند إعادة التشغيل).
/// - يتحقق إلزامياً من نطاقات GitHub HTTPS الرسمية ومن بصمة SHA-256 بوقت ثابت.
/// - يمنع ثغرات Zip Slip و Zip Bombs عند فك الضغط.
/// - يأخذ نسخة احتياطية مشفّرة للبيانات قبل التبديل، ويدعم الاستعادة التلقائية (Auto-Rollback) إذا فشل الإقلاع.
/// </summary>
public sealed class GitHubAutoUpdateService : IDisposable
{
    private const long MaxPackageBytes = 1024L * 1024L * 1024L;       // 1 GB max download
    private const long MaxUncompressedBytes = 2L * 1024L * 1024L * 1024L; // 2 GB max extracted (Zip Bomb guard)

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly Regex SemVerRegex = new(@"^[vV]?(\d+)(?:\.(\d+))?(?:\.(\d+))?", RegexOptions.Compiled);
    private static readonly Regex Sha256HexRegex = new(@"^[0-9a-fA-F]{64}$", RegexOptions.Compiled);
    private static readonly Regex RepoSegmentRegex = new(@"^[a-zA-Z0-9][a-zA-Z0-9._-]{0,99}$", RegexOptions.Compiled);

    private static readonly HashSet<string> ExactAllowedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "github.com",
        "api.github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "raw.githubusercontent.com",
        "codeload.github.com",
        "uploads.github.com"
    };

    private static readonly HashSet<string> PinnedAllowedRepositories = new(StringComparer.OrdinalIgnoreCase)
    {
        $"{AppVersionInfo.DefaultGitHubOwner}/{AppVersionInfo.DefaultGitHubRepo}"
    };

    /// <summary>
    /// [SEC-08] المفتاح العام الموثّق (ECDSA P-256 SubjectPublicKeyInfo PEM) لتوقيع ملفات update-manifest.json.
    /// عند تعبئته (وتعيين السر QUTB_UPDATE_SIGNING_KEY_PEM في GitHub Actions)، يصبح التوقيع الرقمي إلزامياً (Fail-Closed).
    /// </summary>
    public static string PinnedManifestPublicKeyPem { get; } = string.Empty;

    public static string BuildCanonicalManifestSigningPayload(
        string version,
        string tag,
        string packageFileName,
        string sha256,
        string packageType,
        string entryExecutable)
    {
        return string.Join(
            "\n",
            "QUTB-MANIFEST-V1",
            (version ?? string.Empty).Trim(),
            (tag ?? string.Empty).Trim(),
            (packageFileName ?? string.Empty).Trim(),
            (sha256 ?? string.Empty).Trim().ToLowerInvariant(),
            NormalizePackageType(packageType, packageFileName),
            (entryExecutable ?? string.Empty).Trim());
    }

    public static bool VerifyManifestSignature(string canonicalPayload, string? signatureBase64, string? publicKeyPem)
    {
        if (string.IsNullOrWhiteSpace(canonicalPayload) ||
            string.IsNullOrWhiteSpace(signatureBase64) ||
            string.IsNullOrWhiteSpace(publicKeyPem))
        {
            return false;
        }

        try
        {
            var sigBytes = Convert.FromBase64String(signatureBase64.Trim());
            if (sigBytes.Length < 32 || sigBytes.Length > 256) return false;
            var payloadBytes = Encoding.UTF8.GetBytes(canonicalPayload);

            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(publicKeyPem.AsSpan());
            return ecdsa.VerifyData(payloadBytes, sigBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence) ||
                   ecdsa.VerifyData(payloadBytes, sigBytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch
        {
            return false;
        }
    }

    public static bool VerifyUpdateCheckSignature(UpdateCheckResult check, string? publicKeyPemOverride = null)
    {
        ArgumentNullException.ThrowIfNull(check);
        var pubKey = string.IsNullOrWhiteSpace(publicKeyPemOverride) ? PinnedManifestPublicKeyPem : publicKeyPemOverride.Trim();
        if (string.IsNullOrWhiteSpace(pubKey))
        {
            // No pinned key configured yet — rely on GitHub TLS + pinned repo + constant-time SHA-256
            return true;
        }
        var canonical = BuildCanonicalManifestSigningPayload(
            check.LatestVersion,
            check.ReleaseTag,
            check.PackageFileName,
            check.ExpectedSha256,
            check.PackageType,
            check.EntryExecutable);
        return VerifyManifestSignature(canonical, check.ManifestSignature, pubKey);
    }

    public static bool IsAllowedRepository(string owner, string repo) =>
        !string.IsNullOrWhiteSpace(owner) &&
        !string.IsNullOrWhiteSpace(repo) &&
        PinnedAllowedRepositories.Contains($"{owner.Trim()}/{repo.Trim()}");

    public static string NormalizePackageType(string? rawType, string? packageFileName)
    {
        var clean = (rawType ?? string.Empty).Trim().ToLowerInvariant();
        if (clean is "zip" or "installer") return clean;
        return packageFileName?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true
            ? "installer"
            : "zip";
    }

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly ISecurityService? _security;
    private readonly SecurityStorageOptions? _storageOptions;
    private readonly SecurityAuditService? _auditSvc;
    private bool _disposed;

    public UpdateCheckResult? LastCheckResult { get; private set; }
    public event Action<UpdateCheckResult>? OnUpdateAvailable;

    public GitHubAutoUpdateService(
        ISecurityService? security = null,
        SecurityStorageOptions? storageOptions = null,
        SecurityAuditService? auditSvc = null,
        HttpClient? httpClient = null)
    {
        _security = security;
        _storageOptions = storageOptions;
        _auditSvc = auditSvc;
        _ownsHttp = httpClient == null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
        {
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Qutb-AutoUpdater", AppVersionInfo.GetCurrentVersion()));
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsHttp) _http.Dispose();
        GC.SuppressFinalize(this);
    }

    // =========================================================================
    // Security & SemVer Primitives
    // =========================================================================

    public static bool IsAllowedGitHubUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl)) return false;
        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;

        var host = uri.Host.Trim().ToLowerInvariant();
        if (ExactAllowedHosts.Contains(host)) return true;
        return host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryParseOwnerRepo(string? input, out string owner, out string repo)
    {
        owner = AppVersionInfo.DefaultGitHubOwner;
        repo = AppVersionInfo.DefaultGitHubRepo;
        if (string.IsNullOrWhiteSpace(input)) return true;

        var clean = input.Trim();
        if (Uri.TryCreate(clean, UriKind.Absolute, out var uri) &&
            uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            clean = uri.AbsolutePath.Trim('/');
        }
        if (clean.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            clean = clean[..^4];
        }

        var parts = clean.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2) return false;
        if (!RepoSegmentRegex.IsMatch(parts[0]) || !RepoSegmentRegex.IsMatch(parts[1])) return false;

        owner = parts[0];
        repo = parts[1];
        return true;
    }

    /// <summary>
    /// مقارنة دلالية للإصدارات: يعيد قيمة موجبة إذا كان candidate أحدث من current.
    /// </summary>
    public static int CompareSemVer(string? current, string? candidate)
    {
        var c1 = ParseSemVerTuple(current);
        var c2 = ParseSemVerTuple(candidate);
        int cmp = c2.Major.CompareTo(c1.Major);
        if (cmp != 0) return cmp;
        cmp = c2.Minor.CompareTo(c1.Minor);
        if (cmp != 0) return cmp;
        return c2.Patch.CompareTo(c1.Patch);
    }

    private static (int Major, int Minor, int Patch) ParseSemVerTuple(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (0, 0, 0);
        var m = SemVerRegex.Match(raw.Trim());
        if (!m.Success) return (0, 0, 0);
        int.TryParse(m.Groups[1].Value, out var maj);
        int.TryParse(m.Groups[2].Success ? m.Groups[2].Value : "0", out var min);
        int.TryParse(m.Groups[3].Success ? m.Groups[3].Value : "0", out var pat);
        return (maj, min, pat);
    }

    public static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken ct = default)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        var hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool VerifySha256ConstantTime(string? actualHex, string? expectedHex)
    {
        if (string.IsNullOrWhiteSpace(actualHex) || string.IsNullOrWhiteSpace(expectedHex)) return false;
        var a = actualHex.Trim().ToLowerInvariant();
        var b = expectedHex.Trim().ToLowerInvariant();
        if (!Sha256HexRegex.IsMatch(a) || !Sha256HexRegex.IsMatch(b)) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));
    }

    public static string SanitizeExecutableName(string? rawName, string fallback = "AgencyManager.Desktop.exe")
    {
        var name = Path.GetFileName((rawName ?? string.Empty).Trim());
        if (string.IsNullOrWhiteSpace(name) ||
            !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("..", StringComparison.Ordinal) ||
            name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0)
        {
            return fallback;
        }
        return name;
    }

    /// <summary>
    /// فك ضغط آمن مع حظر كامل لهجمات Zip Slip و Zip Bomb.
    /// </summary>
    public static void ExtractZipSafely(string zipPath, string destinationDir, long maxTotalBytes = MaxUncompressedBytes)
    {
        if (!File.Exists(zipPath)) throw new FileNotFoundException("ملف التحديث المضغوط غير موجود.", zipPath);
        Directory.CreateDirectory(destinationDir);
        var fullDestRoot = Path.GetFullPath(destinationDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                           + Path.DirectorySeparatorChar;

        long totalExtracted = 0;
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.FullName)) continue;

            var normalizedEntry = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(normalizedEntry))
                throw new InvalidOperationException($"تم حظر مسار غير آمن داخل حزمة التحديث: {entry.FullName}");

            var targetPath = Path.GetFullPath(Path.Combine(destinationDir, normalizedEntry));
            if (!targetPath.StartsWith(fullDestRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"تم رصد محاولة اختراق مسار (Zip Slip) وحظرها: {entry.FullName}");

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(targetPath);
                continue;
            }

            var parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(parentDir)) Directory.CreateDirectory(parentDir);

            using var inStream = entry.Open();
            using var outStream = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None);
            var buffer = new byte[65536];
            int read;
            while ((read = inStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                totalExtracted += read;
                if (totalExtracted > maxTotalBytes)
                    throw new InvalidOperationException("تم إيقاف فك الضغط: تجاوز حجم حزمة التحديث الحد الأمني المسموح (Zip Bomb Guard).");
                outStream.Write(buffer, 0, read);
            }
        }
    }

    // =========================================================================
    // 1. Check GitHub Releases API
    // =========================================================================

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(
        string? repoOwnerOrSlug = null,
        string? repoName = null,
        string? currentVersionOverride = null,
        CancellationToken ct = default)
    {
        var currentVersion = string.IsNullOrWhiteSpace(currentVersionOverride)
            ? AppVersionInfo.GetCurrentVersion()
            : currentVersionOverride.Trim();

        string owner;
        string repo;
        if (!string.IsNullOrWhiteSpace(repoOwnerOrSlug) && string.IsNullOrWhiteSpace(repoName))
        {
            if (!TryParseOwnerRepo(repoOwnerOrSlug, out owner, out repo))
            {
                return FailCheck(currentVersion, "صيغة عنوان مستودع GitHub غير صالحة (استخدم owner/repo مثل zaidwork/Qutb).");
            }
        }
        else
        {
            owner = string.IsNullOrWhiteSpace(repoOwnerOrSlug) ? AppVersionInfo.DefaultGitHubOwner : repoOwnerOrSlug.Trim();
            repo = string.IsNullOrWhiteSpace(repoName) ? AppVersionInfo.DefaultGitHubRepo : repoName.Trim();
            if (!RepoSegmentRegex.IsMatch(owner) || !RepoSegmentRegex.IsMatch(repo))
            {
                return FailCheck(currentVersion, "معرّف قناة التحديثات الرسمية غير صالح.");
            }
        }

        if (!IsAllowedRepository(owner, repo))
        {
            _auditSvc?.LogEvent("BlockedUntrustedUpdateRepo", "AutoUpdater", RoleType.Admin, $"Repo={owner}/{repo}", "Critical");
            return FailCheck(currentVersion, "تم حظر التحديث أمنياً: مصدر التحديث المطلوب خارج القناة الرسمية المعتمدة.");
        }

        var sourceRepoSlug = $"{owner}/{repo}";
        var apiUrl = $"https://api.github.com/repos/{owner}/{repo}/releases/latest";
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            req.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            using var resp = await _http.SendAsync(req, ct);

            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                var noRel = new UpdateCheckResult(
                    Ok: true,
                    UpdateAvailable: false,
                    CurrentVersion: currentVersion,
                    LatestVersion: currentVersion,
                    ReleaseTag: $"v{currentVersion}",
                    ReleaseTitle: "لا توجد إصدارات أحدث بعد",
                    ReleaseNotes: "قناة التحديثات الرسمية متصلة بنجاح؛ فور توفر إصدار أحدث سيظهر هنا تلقائياً.",
                    HtmlReleaseUrl: $"https://github.com/{owner}/{repo}/releases",
                    DownloadUrl: string.Empty,
                    ExpectedSha256: string.Empty,
                    PackageFileName: string.Empty,
                    PackageType: "zip",
                    EntryExecutable: "AgencyManager.Desktop.exe",
                    SizeBytes: 0,
                    IsMandatory: false,
                    Message: $"أنت على أحدث إصدار متاح (v{currentVersion}).",
                    SourceRepository: sourceRepoSlug);
                LastCheckResult = noRel;
                return noRel;
            }

            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                return FailCheck(currentVersion, $"تعذر الاتصال بخادم التحديثات الرسمي (HTTP {(int)resp.StatusCode}).", body);
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString()?.Trim() ?? "" : "";
            var releaseTitle = root.TryGetProperty("name", out var nameEl) ? nameEl.GetString()?.Trim() ?? tag : tag;
            var releaseNotes = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString()?.Trim() ?? "" : "";
            var htmlUrl = root.TryGetProperty("html_url", out var htmlEl) ? htmlEl.GetString()?.Trim() ?? $"https://github.com/{owner}/{repo}/releases" : $"https://github.com/{owner}/{repo}/releases";

            var assets = new List<(string Name, string DownloadUrl, long Size)>();
            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assetsEl.EnumerateArray())
                {
                    var aName = a.TryGetProperty("name", out var an) ? an.GetString()?.Trim() ?? "" : "";
                    var aUrl = a.TryGetProperty("browser_download_url", out var au) ? au.GetString()?.Trim() ?? "" : "";
                    var aSize = a.TryGetProperty("size", out var asz) && asz.TryGetInt64(out var s) ? s : 0L;
                    if (!string.IsNullOrWhiteSpace(aName) && IsAllowedGitHubUrl(aUrl))
                    {
                        assets.Add((aName, aUrl, aSize));
                    }
                }
            }

            // 1) البحث عن update-manifest.json الموثّق داخل الإصدار
            GitHubUpdateManifest? manifest = null;
            var manifestAsset = assets.FirstOrDefault(a =>
                a.Name.Equals("update-manifest.json", StringComparison.OrdinalIgnoreCase) ||
                a.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrWhiteSpace(manifestAsset.DownloadUrl))
            {
                try
                {
                    var mJson = await DownloadTextFromGitHubAsync(manifestAsset.DownloadUrl, ct);
                    manifest = JsonSerializer.Deserialize<GitHubUpdateManifest>(mJson, JsonOpts);
                }
                catch { }
            }

            var latestVersion = !string.IsNullOrWhiteSpace(manifest?.Version)
                ? manifest.Version.Trim().TrimStart('v', 'V')
                : tag.TrimStart('v', 'V');

            // 2) اختيار ملف حزمة التحديث (.zip أولاً للاستبدال الذرّي الكامل، ثم .exe installer)
            (string Name, string DownloadUrl, long Size) pkgAsset = default;
            if (!string.IsNullOrWhiteSpace(manifest?.PackageFileName))
            {
                pkgAsset = assets.FirstOrDefault(a => a.Name.Equals(manifest.PackageFileName, StringComparison.OrdinalIgnoreCase));
            }
            if (string.IsNullOrWhiteSpace(pkgAsset.DownloadUrl))
            {
                pkgAsset = assets.FirstOrDefault(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !a.Name.Contains("WebPortal", StringComparison.OrdinalIgnoreCase));
            }
            if (string.IsNullOrWhiteSpace(pkgAsset.DownloadUrl))
            {
                pkgAsset = assets.FirstOrDefault(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
            }

            // 3) استخراج SHA-256 من المانيفيست أو من ملف .sha256 / SHA256SUMS.txt
            var expectedSha = manifest?.PackageSha256?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(expectedSha) && !string.IsNullOrWhiteSpace(pkgAsset.Name))
            {
                var shaAsset = assets.FirstOrDefault(a =>
                    a.Name.Equals($"{pkgAsset.Name}.sha256", StringComparison.OrdinalIgnoreCase) ||
                    a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(shaAsset.DownloadUrl))
                {
                    try
                    {
                        var shaText = await DownloadTextFromGitHubAsync(shaAsset.DownloadUrl, ct);
                        expectedSha = ExtractSha256ForFile(shaText, pkgAsset.Name);
                    }
                    catch { }
                }
            }

            var pkgType = NormalizePackageType(manifest?.PackageType, pkgAsset.Name);

            var entryExe = SanitizeExecutableName(manifest?.EntryExecutable);
            var isNewer = CompareSemVer(currentVersion, latestVersion) > 0;
            var hasPackage = !string.IsNullOrWhiteSpace(pkgAsset.DownloadUrl);
            var finalNotes = !string.IsNullOrWhiteSpace(releaseNotes) ? releaseNotes : (manifest?.ReleaseNotes ?? "");

            var result = new UpdateCheckResult(
                Ok: true,
                UpdateAvailable: isNewer && hasPackage,
                CurrentVersion: currentVersion,
                LatestVersion: string.IsNullOrWhiteSpace(latestVersion) ? currentVersion : latestVersion,
                ReleaseTag: tag,
                ReleaseTitle: string.IsNullOrWhiteSpace(releaseTitle) ? $"الإصدار {latestVersion}" : releaseTitle,
                ReleaseNotes: finalNotes,
                HtmlReleaseUrl: htmlUrl,
                DownloadUrl: pkgAsset.DownloadUrl ?? string.Empty,
                ExpectedSha256: expectedSha,
                PackageFileName: pkgAsset.Name ?? string.Empty,
                PackageType: pkgType,
                EntryExecutable: entryExe,
                SizeBytes: pkgAsset.Size,
                IsMandatory: manifest?.Mandatory ?? false,
                Message: isNewer && hasPackage
                    ? $"يتوفر تحديث جديد v{latestVersion} جاهز للتنزيل والتطبيق (الإصدار الحالي v{currentVersion})."
                    : isNewer
                        ? $"تم رصد الإصدار v{latestVersion} وجارٍ تجهيز حزمة التشغيل الآمنة على خادم التحديثات الرسمي."
                        : $"النظام محدّث بالكامل على أحدث إصدار (v{currentVersion}).",
                SourceRepository: sourceRepoSlug,
                ManifestSignature: manifest?.SignatureEcdsaP256?.Trim() ?? string.Empty);

            LastCheckResult = result;
            if (result.UpdateAvailable)
            {
                OnUpdateAvailable?.Invoke(result);
            }
            return result;
        }
        catch (Exception ex)
        {
            return FailCheck(currentVersion, $"تعذر التحقق من التحديثات حالياً: {ex.Message}", ex.Message);
        }
    }

    private async Task<string> DownloadTextFromGitHubAsync(string url, CancellationToken ct)
    {
        if (!IsAllowedGitHubUrl(url))
            throw new InvalidOperationException("URL outside GitHub allowlist.");
        using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseContentRead, ct);
        resp.EnsureSuccessStatusCode();
        var finalUri = resp.RequestMessage?.RequestUri?.AbsoluteUri;
        if (!string.IsNullOrWhiteSpace(finalUri) && !IsAllowedGitHubUrl(finalUri))
            throw new InvalidOperationException("Redirected URL outside GitHub allowlist.");
        return (await resp.Content.ReadAsStringAsync(ct)).TrimStart('\uFEFF');
    }

    public static string ExtractSha256ForFile(string rawSumsText, string fileName)
    {
        if (string.IsNullOrWhiteSpace(rawSumsText)) return string.Empty;
        foreach (var line in rawSumsText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.Trim().TrimStart('\uFEFF');
            if (Sha256HexRegex.IsMatch(trimmed)) return trimmed.ToLowerInvariant();
            var parts = Regex.Split(trimmed, @"\s+");
            if (parts.Length >= 2 && Sha256HexRegex.IsMatch(parts[0]) &&
                (string.IsNullOrWhiteSpace(fileName) || parts[^1].TrimStart('*').Equals(fileName, StringComparison.OrdinalIgnoreCase)))
            {
                return parts[0].ToLowerInvariant();
            }
        }
        return string.Empty;
    }

    // =========================================================================
    // 2. Download, Verify SHA-256, Safety DB Backup & Stage Atomic Swapper
    // =========================================================================

    public async Task<UpdateStageResult> DownloadAndStageUpdateAsync(
        UpdateCheckResult check,
        string? targetAppDirOverride = null,
        IProgress<UpdateProgressInfo>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(check);
        if (!check.UpdateAvailable || !IsAllowedGitHubUrl(check.DownloadUrl))
        {
            return new UpdateStageResult(false, "رابط التحديث غير صالح أو خارج قناة التحديثات الرسمية المعتمدة.");
        }

        if (!TryParseOwnerRepo(check.SourceRepository, out var srcOwner, out var srcRepo) ||
            !IsAllowedRepository(srcOwner, srcRepo))
        {
            _auditSvc?.LogEvent("BlockedUntrustedUpdateStage", "AutoUpdater", RoleType.Admin, $"Repo={check.SourceRepository}", "Critical");
            return new UpdateStageResult(false, "تم حظر التحديث أمنياً: مصدر الحزمة خارج قناة التحديثات الرسمية المعتمدة.");
        }

        if (Uri.TryCreate(check.DownloadUrl, UriKind.Absolute, out var dlUri) &&
            dlUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
            !dlUri.AbsolutePath.StartsWith($"/{srcOwner}/{srcRepo}/", StringComparison.OrdinalIgnoreCase))
        {
            _auditSvc?.LogEvent("BlockedCrossRepoDownload", "AutoUpdater", RoleType.Admin, $"Url={check.DownloadUrl}", "Critical");
            return new UpdateStageResult(false, "تم حظر التحديث أمنياً: حزمة التنزيل لا تنتمي إلى القناة الرسمية المعتمدة.");
        }

        if (!Sha256HexRegex.IsMatch((check.ExpectedSha256 ?? string.Empty).Trim()))
        {
            return new UpdateStageResult(false, "تم رفض التحديث أمنياً: حزمة التحديث لا تحتوي على بصمة تحقق SHA-256 صالحة.");
        }

        if (!VerifyUpdateCheckSignature(check))
        {
            _auditSvc?.LogEvent("InvalidUpdateManifestSignature", "AutoUpdater", RoleType.Admin, $"Version={check.LatestVersion};Repo={check.SourceRepository}", "Critical");
            return new UpdateStageResult(false, "تم حظر التحديث أمنياً: فشل التحقق من التوقيع الرقمي (ECDSA P-256) لملف التحديث.");
        }

        var rootDataDir = _storageOptions?.PrimaryDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VividPulse");
        var updatesDir = Path.Combine(rootDataDir, "updates");
        var safeVersionTag = Regex.Replace(check.LatestVersion, @"[^a-zA-Z0-9._-]", "_");
        var stageDir = Path.Combine(updatesDir, $"stage_{safeVersionTag}_{DateTime.UtcNow:yyyyMMddHHmmss}");
        Directory.CreateDirectory(stageDir);

        // 1) أخذ نسخة احتياطية مشفّرة لقاعدة البيانات قبل التحديث
        string? backupPath = null;
        progress?.Report(new UpdateProgressInfo("تأمين نسخة احتياطية مشفّرة لقاعدة البيانات...", 5, 0, check.SizeBytes));
        if (_security != null && !string.IsNullOrWhiteSpace(_storageOptions?.SqliteDbPath) && File.Exists(_storageOptions.SqliteDbPath))
        {
            try
            {
                SqliteDurabilityHelper.CheckpointWal(_storageOptions.SqliteDbPath, truncate: false);
                var dbOpts = new DbContextOptionsBuilder<AppDbContext>()
                    .UseSqlite($"Data Source={_storageOptions.SqliteDbPath}")
                    .Options;
                using var tmpDb = new AppDbContext(dbOpts);
                var bkSvc = new BackupService(tmpDb);
                backupPath = bkSvc.CreateEncryptedBackup(rootDataDir, _security, _storageOptions.SqliteDbPath, "pre_update_");
            }
            catch (Exception bkEx)
            {
                _auditSvc?.LogEvent("PreUpdateBackupWarning", "AutoUpdater", RoleType.Admin, $"Warning={bkEx.Message}", "Warning");
            }
        }

        // 2) تنزيل الحزمة من GitHub HTTPS مع شريط تقدم وحد أقصى للحجم
        var safeFileName = Path.GetFileName(string.IsNullOrWhiteSpace(check.PackageFileName) ? "update_package.zip" : check.PackageFileName);
        var downloadedPath = Path.Combine(stageDir, safeFileName);
        progress?.Report(new UpdateProgressInfo($"جاري تنزيل الإصدار v{check.LatestVersion} من خادم التحديثات الرسمي...", 10, 0, check.SizeBytes));

        using (var resp = await _http.GetAsync(check.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateStageResult(false, $"فشل تنزيل حزمة التحديث (HTTP {(int)resp.StatusCode}).");
            }
            // التحقق أيضاً من الرابط النهائي بعد أي Redirect من GitHub
            var finalUri = resp.RequestMessage?.RequestUri?.AbsoluteUri;
            if (!string.IsNullOrWhiteSpace(finalUri) && !IsAllowedGitHubUrl(finalUri))
            {
                return new UpdateStageResult(false, "تم حظر التحديث: تحوّل رابط التنزيل إلى نطاق غير معتمد.");
            }

            var total = resp.Content.Headers.ContentLength ?? check.SizeBytes;
            if (total > MaxPackageBytes)
            {
                return new UpdateStageResult(false, "حجم حزمة التحديث يتجاوز الحد الأمني الأقصى (1 جيجابايت).");
            }

            await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
            await using var outFs = new FileStream(downloadedPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);
            var buffer = new byte[65536];
            long received = 0;
            int read;
            while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
            {
                received += read;
                if (received > MaxPackageBytes)
                {
                    outFs.Close();
                    try { File.Delete(downloadedPath); } catch { }
                    return new UpdateStageResult(false, "تم إيقاف التنزيل لتجاوز الحد الأقصى الآمن للحجم.");
                }
                await outFs.WriteAsync(buffer.AsMemory(0, read), ct);
                var pct = total > 0 ? Math.Clamp(10 + (int)(received * 65L / total), 10, 75) : 45;
                progress?.Report(new UpdateProgressInfo($"جاري التنزيل... ({received / 1024 / 1024:0.0} MB)", pct, received, total));
            }
        }

        // 3) التحقق الإلزامي من بصمة SHA-256 بوقت ثابت
        progress?.Report(new UpdateProgressInfo("التحقق التشفيري من سلامة الحزمة (SHA-256)...", 80, check.SizeBytes, check.SizeBytes));
        var actualSha = await ComputeFileSha256Async(downloadedPath, ct);
        if (!VerifySha256ConstantTime(actualSha, check.ExpectedSha256))
        {
            try { File.Delete(downloadedPath); } catch { }
            _auditSvc?.LogEvent("UpdateHashMismatch", "AutoUpdater", RoleType.Admin, $"Expected={check.ExpectedSha256} Actual={actualSha}", "Critical");
            return new UpdateStageResult(false, "فشل التحقق التشفيري SHA-256! تم حذف الحزمة تلقائياً حمايةً لجهازك.");
        }

        // 4) فك الضغط الآمن (في حالة ZIP) وتوليد سكريبت التبديل الذرّي الخارجي مع Auto-Rollback
        var targetAppDir = string.IsNullOrWhiteSpace(targetAppDirOverride)
            ? AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : Path.GetFullPath(targetAppDirOverride).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        string? extractedDir = null;
        string resolvedEntryExe = SanitizeExecutableName(check.EntryExecutable);

        if (check.PackageType.Equals("zip", StringComparison.OrdinalIgnoreCase) ||
            downloadedPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            progress?.Report(new UpdateProgressInfo("فك ضغط الحزمة والتحقق من مسارات الملفات...", 88, check.SizeBytes, check.SizeBytes));
            extractedDir = Path.Combine(stageDir, "payload");
            ExtractZipSafely(downloadedPath, extractedDir);

            // إذا كان داخل الـ ZIP مجلد جذر وحيد يحتوي الملفات، نستخدمه تلقائياً
            var topDirs = Directory.GetDirectories(extractedDir);
            var topFiles = Directory.GetFiles(extractedDir);
            if (topFiles.Length == 0 && topDirs.Length == 1)
            {
                extractedDir = topDirs[0];
            }

            if (!File.Exists(Path.Combine(extractedDir, resolvedEntryExe)))
            {
                var firstExe = Directory.GetFiles(extractedDir, "*.exe", SearchOption.TopDirectoryOnly).FirstOrDefault();
                if (firstExe == null)
                {
                    return new UpdateStageResult(false, $"حزمة التحديث لا تحتوي على ملف تنفيذي (.exe) صالح في جذر الحزمة.");
                }
                resolvedEntryExe = Path.GetFileName(firstExe);
            }
        }

        progress?.Report(new UpdateProgressInfo("تجهيز مُبدّل الإصدار الذرّي مع الحماية والتراجع التلقائي...", 95, check.SizeBytes, check.SizeBytes));
        var scriptPath = Path.Combine(stageDir, "apply_update.ps1");
        var logPath = Path.Combine(rootDataDir, "logs", "updater.log");
        var backupAppDir = Path.Combine(updatesDir, $"_prev_backup_{DateTime.UtcNow:yyyyMMddHHmmss}");
        var prevExeCandidate = Directory.Exists(targetAppDir)
            ? Directory.GetFiles(targetAppDir, "*.exe", SearchOption.TopDirectoryOnly).Select(Path.GetFileName).FirstOrDefault()
            : null;
        var rollbackExe = SanitizeExecutableName(prevExeCandidate ?? Path.GetFileName(Environment.ProcessPath));
        var scriptContent = BuildAtomicUpdaterScript(
            currentPid: Environment.ProcessId,
            targetAppDir: targetAppDir,
            backupAppDir: backupAppDir,
            packageType: check.PackageType,
            extractedDir: extractedDir ?? string.Empty,
            installerPath: downloadedPath,
            entryExecutable: resolvedEntryExe,
            logPath: logPath,
            rollbackExecutable: rollbackExe);

        File.WriteAllText(scriptPath, scriptContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        _auditSvc?.LogEvent("UpdateStaged", "AutoUpdater", RoleType.Admin, $"Staged v{check.LatestVersion} SHA256={actualSha[..12]}...", "Info");

        progress?.Report(new UpdateProgressInfo("التحديث جاهز للتطبيق وإعادة التشغيل!", 100, check.SizeBytes, check.SizeBytes));
        return new UpdateStageResult(
            Success: true,
            Message: $"تم تنزيل التحديث v{check.LatestVersion} والتحقق من سلامته بنجاح — جاهز للتبديل وإعادة التشغيل!",
            StagedPackagePath: downloadedPath,
            ExtractedDir: extractedDir,
            UpdaterScriptPath: scriptPath,
            BackupFilePath: backupPath,
            EntryExecutable: resolvedEntryExe);
    }

    public static string BuildAtomicUpdaterScript(
        int currentPid,
        string targetAppDir,
        string backupAppDir,
        string packageType,
        string extractedDir,
        string installerPath,
        string entryExecutable,
        string logPath,
        string rollbackExecutable = "AgencyManager.Desktop.exe")
    {
        static string PsEsc(string s) => (s ?? string.Empty)
            .Replace("\r", string.Empty)
            .Replace("\n", string.Empty)
            .Replace("'", "''");
        var safePackageType = packageType.Equals("installer", StringComparison.OrdinalIgnoreCase) ? "installer" : "zip";
        var isInstaller = safePackageType == "installer";
        var safeEntryExe = SanitizeExecutableName(entryExecutable);
        var safeRollbackExe = SanitizeExecutableName(rollbackExecutable);

        return $@"
$ErrorActionPreference = 'Stop'
$logPath = '{PsEsc(logPath)}'
$logDir = Split-Path -Parent $logPath
if (-not (Test-Path $logDir)) {{ New-Item -ItemType Directory -Path $logDir -Force | Out-Null }}
function Write-Log([string]$msg) {{
    $ts = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
    Add-Content -Path $logPath -Value ""[$ts] $msg"" -Encoding UTF8
}}

$targetDir = '{PsEsc(targetAppDir)}'
$backupDir = '{PsEsc(backupAppDir)}'
$extractedDir = '{PsEsc(extractedDir)}'
$installerPath = '{PsEsc(installerPath)}'
$entryExe = '{PsEsc(safeEntryExe)}'
$rollbackExe = '{PsEsc(safeRollbackExe)}'
$pkgType = '{safePackageType}'
$oldPid = {currentPid}

$protectedExtensions = @('.db', '.db-wal', '.db-shm', '.key', '.agb', '.agbp', '.dat')
$protectedDirs = @('updates', 'backups', 'logs', 'Documents', 'security')
$protectedFileNames = @('unins000.exe', 'unins000.dat', 'unins001.exe', 'unins001.dat', 'agency_settings.json')

function Test-IsProtectedItem($item) {{
    if ($null -eq $item) {{ return $true }}
    if ($item.FullName -eq $backupDir) {{ return $true }}
    if ($protectedDirs -contains $item.Name) {{ return $true }}
    if ($protectedFileNames -contains $item.Name) {{ return $true }}
    if ($item.PSIsContainer -and ($item.Name -like '*.WebView2')) {{ return $true }}
    if ((-not $item.PSIsContainer) -and ($protectedExtensions -contains $item.Extension.ToLowerInvariant())) {{ return $true }}
    return $false
}}

function Remove-ItemWithRetry([string]$path) {{
    for ($attempt = 1; $attempt -le 4; $attempt++) {{
        if (-not (Test-Path -LiteralPath $path)) {{ return $true }}
        try {{
            Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction Stop
            return $true
        }}
        catch {{
            if ($attempt -eq 4) {{
                Write-Log ('Warning: could not remove locked item ' + $path + ' -> ' + $_.Exception.Message)
                return $false
            }}
            Start-Sleep -Milliseconds 350
        }}
    }}
    return $false
}}

function Clear-WebView2HttpCache([string]$rootDir) {{
    try {{
        Get-ChildItem -Path $rootDir -Directory -Filter '*.WebView2' -ErrorAction SilentlyContinue | ForEach-Object {{
            $defaultProfile = Join-Path $_.FullName 'EBWebView\Default'
            foreach ($cacheSub in @('Cache', 'Code Cache', 'GPUCache', 'DawnCache')) {{
                $cachePath = Join-Path $defaultProfile $cacheSub
                if (Test-Path -LiteralPath $cachePath) {{
                    Remove-Item -LiteralPath $cachePath -Recurse -Force -ErrorAction SilentlyContinue
                }}
            }}
            Write-Log ('Cleared transient WebView2 HTTP/JS cache in ' + $_.Name)
        }}
    }}
    catch {{
        Write-Log ('WebView2 cache hygiene skipped: ' + $_.Exception.Message)
    }}
}}

Write-Log ('Starting Qutb Atomic Update (PID=' + $oldPid + ', Type=' + $pkgType + ', Entry=' + $entryExe + ')')

# 1. انتظار إغلاق التطبيق الرئيسي بأمان
for ($i = 0; $i -lt 60; $i++) {{
    if (-not (Get-Process -Id $oldPid -ErrorAction SilentlyContinue)) {{ break }}
    Start-Sleep -Milliseconds 500
}}
Start-Sleep -Milliseconds 850

try {{
    if ({(isInstaller ? "$true" : "$false")}) {{
        Write-Log ""Running silent installer: $installerPath""
        $p = Start-Process -FilePath $installerPath -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS' -Wait -PassThru
        Write-Log ""Installer exited with code $($p.ExitCode)""
        Clear-WebView2HttpCache $targetDir
        $launchPath = Join-Path $targetDir $entryExe
        if (Test-Path $launchPath) {{
            Start-Process -FilePath $launchPath -WorkingDirectory $targetDir
        }}
        exit 0
    }}

    if (-not (Test-Path $targetDir)) {{ New-Item -ItemType Directory -Path $targetDir -Force | Out-Null }}

    # 2. حفظ نسخة احتياطية كاملة من ملفات الإصدار السابق للتراجع التلقائي (بدون نسخ البيانات المحمية)
    New-Item -ItemType Directory -Path $backupDir -Force | Out-Null
    Get-ChildItem -Path $targetDir -Force | Where-Object {{ -not (Test-IsProtectedItem $_) }} | ForEach-Object {{
        Copy-Item -Path $_.FullName -Destination (Join-Path $backupDir $_.Name) -Recurse -Force
    }}
    Write-Log ""Backed up previous app binaries to $backupDir""

    # 3. مسح الملفات القديمة والـ DLLs المهجورة مع Retry ذكي وحماية 100% لبيانات المستخدم وملفات إلغاء التثبيت
    Get-ChildItem -Path $targetDir -Force | Where-Object {{ -not (Test-IsProtectedItem $_) }} | ForEach-Object {{
        Remove-ItemWithRetry $_.FullName | Out-Null
    }}
    Clear-WebView2HttpCache $targetDir

    Get-ChildItem -Path $extractedDir -Force | Where-Object {{ -not (Test-IsProtectedItem $_) }} | ForEach-Object {{
        Copy-Item -Path $_.FullName -Destination (Join-Path $targetDir $_.Name) -Recurse -Force
    }}
    Write-Log ""Deployed clean new payload to $targetDir""

    # 4. تشغيل الإصدار الجديد + فحص صحة الإقلاع مع Auto-Rollback عند الانهيار الفوري
    $launchPath = Join-Path $targetDir $entryExe
    if (-not (Test-Path $launchPath)) {{
        throw ""Entry executable missing after swap: $launchPath""
    }}
    $newProc = Start-Process -FilePath $launchPath -WorkingDirectory $targetDir -PassThru
    Start-Sleep -Seconds 5
    if ($newProc.HasExited -and $newProc.ExitCode -ne 0) {{
        throw ""New version crashed immediately with exit code $($newProc.ExitCode)""
    }}
    Write-Log ""Update succeeded cleanly! New process PID=$($newProc.Id)""
}}
catch {{
    Write-Log ""UPDATE FAILED: $($_.Exception.Message) — Triggering Automatic Rollback!""
    if (Test-Path $backupDir) {{
        Get-ChildItem -Path $targetDir -Force | Where-Object {{ -not (Test-IsProtectedItem $_) }} | ForEach-Object {{
            Remove-ItemWithRetry $_.FullName | Out-Null
        }}
        Get-ChildItem -Path $backupDir -Force | ForEach-Object {{
            Copy-Item -Path $_.FullName -Destination (Join-Path $targetDir $_.Name) -Recurse -Force
        }}
        $fallbackExe = Join-Path $targetDir $rollbackExe
        if (Test-Path $fallbackExe) {{
            Start-Process -FilePath $fallbackExe -WorkingDirectory $targetDir
        }}
        Write-Log ""Rollback completed successfully.""
    }}
}}
";
    }

    /// <summary>
    /// تنظيف تلقائي بالخلفية بعد استقرار إقلاع النسخة الجديدة: يزيل مجلدات الـ staging والـ ZIP القديمة،
    /// يحتفظ بآخر نسخة طوارئ (_prev_backup_*) واحدة فقط، ويحافظ على حجم ملفات السجل ضمن حد آمن.
    /// </summary>
    public static UpdateCleanupReport CleanupUpdateArtifactsOnStartup(
        string? rootDataDirOverride = null,
        int keepPrevBackups = 1,
        TimeSpan? minStagingAge = null,
        long maxLogBytes = 5 * 1024 * 1024)
    {
        var rootDataDir = string.IsNullOrWhiteSpace(rootDataDirOverride)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgencyManager")
            : Path.GetFullPath(rootDataDirOverride);

        var stagingAge = minStagingAge ?? TimeSpan.FromMinutes(2);
        var keepBackups = Math.Clamp(keepPrevBackups, 0, 5);
        int removedStaging = 0;
        int removedBackups = 0;
        int removedTemps = 0;
        int trimmedLogs = 0;
        long freedBytes = 0;

        static long SafeDirSize(string path)
        {
            long sum = 0;
            try
            {
                foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    try { sum += new FileInfo(f).Length; } catch { }
                }
            }
            catch { }
            return sum;
        }

        var updatesDir = Path.Combine(rootDataDir, "updates");
        if (Directory.Exists(updatesDir))
        {
            var nowUtc = DateTime.UtcNow;

            // 1) مسح مجلدات التجهيز المؤقتة (v3.x.x_*) بعد مرور مهلة الأمان
            foreach (var dir in Directory.GetDirectories(updatesDir))
            {
                var name = Path.GetFileName(dir);
                if (name.StartsWith("_prev_backup_", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var info = new DirectoryInfo(dir);
                    if ((nowUtc - info.LastWriteTimeUtc) < stagingAge) continue;
                    var bytes = SafeDirSize(dir);
                    Directory.Delete(dir, recursive: true);
                    removedStaging++;
                    freedBytes += bytes;
                }
                catch { }
            }

            // 2) الإبقاء على أحدث نسخة _prev_backup_* واحدة فقط للطوارئ وحذف الأقدم
            var prevBackups = Directory.GetDirectories(updatesDir, "_prev_backup_*")
                .Select(d => new DirectoryInfo(d))
                .OrderByDescending(di => di.LastWriteTimeUtc)
                .ToList();
            foreach (var oldBk in prevBackups.Skip(keepBackups))
            {
                try
                {
                    var bytes = SafeDirSize(oldBk.FullName);
                    Directory.Delete(oldBk.FullName, recursive: true);
                    removedBackups++;
                    freedBytes += bytes;
                }
                catch { }
            }

            // 3) تنظيف أي ملفات مؤقتة شاردة داخل مجلد التحديثات فقط
            foreach (var tmp in Directory.GetFiles(updatesDir, "*.tmp"))
            {
                try
                {
                    var fi = new FileInfo(tmp);
                    if ((nowUtc - fi.LastWriteTimeUtc) < stagingAge) continue;
                    var len = fi.Length;
                    File.Delete(tmp);
                    removedTemps++;
                    freedBytes += len;
                }
                catch { }
            }
        }

        // 4) تقليم ملفات السجل (crash.log / updater.log) إذا تجاوزت الحد المسموح
        var logsDir = Path.Combine(rootDataDir, "logs");
        if (Directory.Exists(logsDir) && maxLogBytes >= 65536)
        {
            const int KeepTailBytes = 256 * 1024;
            foreach (var logName in new[] { "crash.log", "updater.log" })
            {
                var lp = Path.Combine(logsDir, logName);
                if (!File.Exists(lp)) continue;
                try
                {
                    var fi = new FileInfo(lp);
                    if (fi.Length <= maxLogBytes) continue;
                    var keepLen = (int)Math.Min(KeepTailBytes, fi.Length);
                    var tailBuf = new byte[keepLen];
                    using (var fs = new FileStream(lp, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        fs.Seek(-keepLen, SeekOrigin.End);
                        var read = fs.Read(tailBuf, 0, keepLen);
                        var trimmedText = Encoding.UTF8.GetString(tailBuf, 0, read);
                        var nlIdx = trimmedText.IndexOf('\n');
                        if (nlIdx > 0 && nlIdx < trimmedText.Length - 1) trimmedText = trimmedText[(nlIdx + 1)..];
                        var header = $"[Log rotated automatically at {DateTime.Now:yyyy-MM-dd HH:mm:ss} — previous size {fi.Length / 1024:N0} KB]\n";
                        fs.Close();
                        File.WriteAllText(lp, header + trimmedText, Encoding.UTF8);
                        freedBytes += Math.Max(0, fi.Length - new FileInfo(lp).Length);
                        trimmedLogs++;
                    }
                }
                catch { }
            }
        }

        return new UpdateCleanupReport(removedStaging, removedBackups, removedTemps, trimmedLogs, freedBytes);
    }

    public static bool CanWriteDirectory(string dirPath)
    {
        try
        {
            var probe = Path.Combine(dirPath, $".write_probe_{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool LaunchStagedUpdaterAndExit(UpdateStageResult staged, Action? requestAppShutdown = null)
    {
        if (!staged.Success || string.IsNullOrWhiteSpace(staged.UpdaterScriptPath) || !File.Exists(staged.UpdaterScriptPath))
            return false;

        var appDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var needsElevation = !CanWriteDirectory(appDir);

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{staged.UpdaterScriptPath}\"",
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        if (needsElevation)
        {
            psi.Verb = "runas";
        }

        try
        {
            Process.Start(psi);
            requestAppShutdown?.Invoke();
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // رفض المستخدم نافذة صلاحية المسؤول (UAC)
            return false;
        }
    }

    private static UpdateCheckResult FailCheck(string currentVersion, string message, string? detail = null) =>
        new(false, false, currentVersion, currentVersion, "", "", "", "", "", "", "", "zip", "AgencyManager.Desktop.exe", 0, false, message, detail);
}
