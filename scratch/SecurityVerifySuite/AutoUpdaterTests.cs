using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgencyManager.Core.Common;
using AgencyManager.Core.Enums;
using AgencyManager.Infrastructure.Data;
using AgencyManager.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace SecurityVerifySuite;

public static class AutoUpdaterTests
{
    private sealed class MockGitHubHttpHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, (HttpStatusCode Code, byte[] Body, string? RedirectedUri)> _routes =
            new(StringComparer.OrdinalIgnoreCase);

        public void MapText(string url, string text, HttpStatusCode code = HttpStatusCode.OK, string? finalUri = null) =>
            _routes[url] = (code, Encoding.UTF8.GetBytes(text), finalUri);

        public void MapBytes(string url, byte[] bytes, HttpStatusCode code = HttpStatusCode.OK, string? finalUri = null) =>
            _routes[url] = (code, bytes, finalUri);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.AbsoluteUri ?? "";
            if (_routes.TryGetValue(url, out var entry))
            {
                var resp = new HttpResponseMessage(entry.Code)
                {
                    Content = new ByteArrayContent(entry.Body),
                    RequestMessage = string.IsNullOrWhiteSpace(entry.RedirectedUri)
                        ? request
                        : new HttpRequestMessage(request.Method, entry.RedirectedUri)
                };
                return Task.FromResult(resp);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent("{\"message\":\"Not Found\"}", Encoding.UTF8, "application/json"),
                RequestMessage = request
            });
        }
    }

    public static void Run(Action<bool, string, string?> assert)
    {
        // U01: CompareSemVer handles SemVer ordering, 'v' prefix, multi-digit components
        assert(
            GitHubAutoUpdateService.CompareSemVer("3.0.0", "3.1.0") > 0 &&
            GitHubAutoUpdateService.CompareSemVer("3.0.0", "v4.0.0") > 0 &&
            GitHubAutoUpdateService.CompareSemVer("3.0.2", "3.0.10") > 0 &&
            GitHubAutoUpdateService.CompareSemVer("3.0.0", "v3.0.0") == 0 &&
            GitHubAutoUpdateService.CompareSemVer("3.1.0", "3.0.9") < 0,
            "U01 CompareSemVer compares major/minor/patch cleanly including v-prefix and multi-digit patches",
            null);

        // U02: IsAllowedGitHubUrl enforces HTTPS + strict GitHub domain allowlist
        assert(
            GitHubAutoUpdateService.IsAllowedGitHubUrl("https://api.github.com/repos/zaidwork/Qutb/releases/latest") &&
            GitHubAutoUpdateService.IsAllowedGitHubUrl("https://github.com/zaidwork/Qutb/releases/download/v3.1.0/pkg.zip") &&
            GitHubAutoUpdateService.IsAllowedGitHubUrl("https://objects.githubusercontent.com/github-production-release-asset/123") &&
            GitHubAutoUpdateService.IsAllowedGitHubUrl("https://release-assets.githubusercontent.com/file.zip") &&
            !GitHubAutoUpdateService.IsAllowedGitHubUrl("http://github.com/zaidwork/Qutb") &&
            !GitHubAutoUpdateService.IsAllowedGitHubUrl("https://evil.com/github.com/Qutb.zip") &&
            !GitHubAutoUpdateService.IsAllowedGitHubUrl("https://169.254.169.254/latest/meta-data") &&
            !GitHubAutoUpdateService.IsAllowedGitHubUrl("https://127.0.0.1:8080/update.zip"),
            "U02 IsAllowedGitHubUrl permits official HTTPS GitHub domains and blocks HTTP/evil/SSRF hosts",
            null);

        // U03: TryParseOwnerRepo normalizes slugs, URLs, .git suffixes, and rejects bad syntax
        var p1 = GitHubAutoUpdateService.TryParseOwnerRepo("zaidwork/Qutb", out var o1, out var r1);
        var p2 = GitHubAutoUpdateService.TryParseOwnerRepo("https://github.com/zaidwork/Qutb.git", out var o2, out var r2);
        var p3 = GitHubAutoUpdateService.TryParseOwnerRepo("https://evil.com/zaidwork/Qutb", out _, out _);
        var p4 = GitHubAutoUpdateService.TryParseOwnerRepo("../etc/passwd", out _, out _);
        assert(
            p1 && o1 == "zaidwork" && r1 == "Qutb" &&
            p2 && o2 == "zaidwork" && r2 == "Qutb" &&
            !p3 && !p4,
            "U03 TryParseOwnerRepo parses owner/repo and GitHub URLs while rejecting non-GitHub or traversal inputs",
            null);

        // U04: Constant-time SHA-256 verification & BOM-safe SHA256SUMS parsing
        var sampleHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("qutb-release-v3.1.0"))).ToLowerInvariant();
        var shaSumsWithBom = $"\uFEFF{sampleHash}  Qutb-win-x64-v3.1.0.zip\r\n";
        var extractedHash = GitHubAutoUpdateService.ExtractSha256ForFile(shaSumsWithBom, "Qutb-win-x64-v3.1.0.zip");
        var wrongHash = new string('0', 64);
        assert(
            extractedHash == sampleHash &&
            GitHubAutoUpdateService.VerifySha256ConstantTime(sampleHash.ToUpperInvariant(), extractedHash) &&
            !GitHubAutoUpdateService.VerifySha256ConstantTime(wrongHash, extractedHash) &&
            !GitHubAutoUpdateService.VerifySha256ConstantTime("not-hex", extractedHash),
            "U04 Constant-time SHA-256 verification and UTF-8 BOM-resilient checksum parsing succeed cleanly",
            $"extracted={extractedHash}");

        var root = Path.Combine(Path.GetTempPath(), $"AgencyUpdaterTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            // U05: Safe ZIP extraction blocks Zip Slip & Zip Bomb while allowing valid nested payloads
            var slipZip = Path.Combine(root, "slip.zip");
            using (var fs = File.Create(slipZip))
            using (var za = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var entry = za.CreateEntry("../../pwned.txt");
                using var ew = new StreamWriter(entry.Open());
                ew.Write("evil");
            }
            bool blockedZipSlip = false;
            try
            {
                GitHubAutoUpdateService.ExtractZipSafely(slipZip, Path.Combine(root, "slip_out"));
            }
            catch (InvalidOperationException)
            {
                blockedZipSlip = true;
            }

            var bombZip = Path.Combine(root, "bomb.zip");
            using (var fs = File.Create(bombZip))
            using (var za = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var entry = za.CreateEntry("big.bin");
                using var es = entry.Open();
                es.Write(new byte[4096]);
            }
            bool blockedZipBomb = false;
            try
            {
                GitHubAutoUpdateService.ExtractZipSafely(bombZip, Path.Combine(root, "bomb_out"), maxTotalBytes: 1024);
            }
            catch (InvalidOperationException)
            {
                blockedZipBomb = true;
            }

            var goodZip = Path.Combine(root, "good.zip");
            using (var fs = File.Create(goodZip))
            using (var za = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var e1 = za.CreateEntry("CalculatorApp.exe");
                using (var bw = new BinaryWriter(e1.Open())) bw.Write(Encoding.UTF8.GetBytes("MZ-FAKE-CALC-V4"));
                var e2 = za.CreateEntry("assets/theme.json");
                using var sw = new StreamWriter(e2.Open());
                sw.Write("{\"mode\":\"scientific\"}");
            }
            var goodOut = Path.Combine(root, "good_out");
            GitHubAutoUpdateService.ExtractZipSafely(goodZip, goodOut);

            assert(
                blockedZipSlip && blockedZipBomb &&
                File.Exists(Path.Combine(goodOut, "CalculatorApp.exe")) &&
                File.Exists(Path.Combine(goodOut, "assets", "theme.json")),
                "U05 ExtractZipSafely blocks Zip Slip and Zip Bomb guards while extracting valid packages",
                $"slip={blockedZipSlip}, bomb={blockedZipBomb}");

            // U06 + U07: Mocked HTTPS GitHub Release check, BOM manifest, pre-update encrypted DB backup, SHA check, & full-replacement staging
            var dataDir = Path.Combine(root, "data");
            var shadowDir = Path.Combine(root, "shadow");
            var appDir = Path.Combine(root, "app_v3");
            Directory.CreateDirectory(dataDir);
            Directory.CreateDirectory(shadowDir);
            Directory.CreateDirectory(appDir);
            File.WriteAllText(Path.Combine(appDir, "AgencyManager.Desktop.exe"), "OLD-V3-BIN");
            File.WriteAllText(Path.Combine(appDir, "legacy_module.dll"), "OLD-DLL");

            var sec = new SecurityService(dataDir, shadowDir);
            var dbPath = Path.Combine(dataDir, "agency_system.db");
            var dbOpts = new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={dbPath}").Options;
            using (var db = new AppDbContext(dbOpts))
            {
                DbInitializer.Initialize(db, sec, seedDemoData: true);
            }
            var storageOpts = new SecurityStorageOptions
            {
                PrimaryDirectory = dataDir,
                ShadowDirectory = shadowDir,
                SqliteDbPath = dbPath
            };
            var auditSvc = new SecurityAuditService(storageOpts);

            var payloadBytes = File.ReadAllBytes(goodZip);
            var payloadSha = Convert.ToHexString(SHA256.HashData(payloadBytes)).ToLowerInvariant();
            var zipUrl = "https://github.com/zaidwork/Qutb/releases/download/v4.0.0/Qutb-win-x64-v4.0.0.zip";
            var manifestUrl = "https://github.com/zaidwork/Qutb/releases/download/v4.0.0/update-manifest.json";

            var handler = new MockGitHubHttpHandler();
            handler.MapText(
                "https://api.github.com/repos/zaidwork/Qutb/releases/latest",
                JsonSerializer.Serialize(new
                {
                    tag_name = "v4.0.0",
                    name = "Qutb v4.0.0 — Full Calculator Transformation",
                    body = "تحويل كامل للتطبيق إلى آلة حاسبة علمية مع الحفاظ على البيانات!",
                    html_url = "https://github.com/zaidwork/Qutb/releases/tag/v4.0.0",
                    assets = new object[]
                    {
                        new { name = "Qutb-win-x64-v4.0.0.zip", browser_download_url = zipUrl, size = payloadBytes.Length },
                        new { name = "update-manifest.json", browser_download_url = manifestUrl, size = 320 }
                    }
                }));
            // Prefix UTF-8 BOM intentionally to test BOM resilience!
            handler.MapText(
                manifestUrl,
                "\uFEFF" + JsonSerializer.Serialize(new
                {
                    version = "4.0.0",
                    tag = "v4.0.0",
                    package_file = "Qutb-win-x64-v4.0.0.zip",
                    sha256 = payloadSha,
                    package_type = "zip",
                    entry_executable = "CalculatorApp.exe",
                    mandatory = true
                }),
                finalUri: "https://objects.githubusercontent.com/assets/update-manifest.json");
            handler.MapBytes(
                zipUrl,
                payloadBytes,
                finalUri: "https://objects.githubusercontent.com/assets/Qutb-win-x64-v4.0.0.zip");

            // Check 404 repo (before any release is published) on official repo using empty mock handler
            using (var emptyHttp = new HttpClient(new MockGitHubHttpHandler()))
            using (var svc404 = new GitHubAutoUpdateService(sec, storageOpts, auditSvc, emptyHttp))
            {
                var check404 = svc404.CheckForUpdatesAsync("zaidwork", "Qutb", "3.0.0").GetAwaiter().GetResult();
                assert(check404.Ok && !check404.UpdateAvailable, "U06a Empty official GitHub repo (HTTP 404) returns clean up-to-date status without crashing", check404.Message);
            }

            // U11: Security hardening — untrusted repos blocked, never fire OnUpdateAvailable, and PowerShell packageType injection neutralized
            {
                bool firedForUntrusted = false;
                using var secUpdater = new GitHubAutoUpdateService(sec, storageOpts, auditSvc, new HttpClient(handler));
                secUpdater.OnUpdateAvailable += _ => firedForUntrusted = true;
                var untrustedRes = secUpdater.CheckForUpdatesAsync("evil/hijack-repo", currentVersionOverride: "3.0.0").GetAwaiter().GetResult();
                var injectedScript = GitHubAutoUpdateService.BuildAtomicUpdaterScript(
                    1234, appDir, Path.Combine(root, "bk"), "zip$(calc)", appDir, Path.Combine(root, "a.exe"), "AgencyManager.Desktop.exe", Path.Combine(root, "u.log"));
                assert(
                    !untrustedRes.Ok && !untrustedRes.UpdateAvailable && !firedForUntrusted &&
                    !injectedScript.Contains("$(calc)") && injectedScript.Contains("$pkgType = 'zip'"),
                    "U11 AutoUpdater pins official zaidwork/Qutb repo, suppresses OnUpdateAvailable for untrusted repos, and blocks PowerShell packageType injection",
                    $"ok={untrustedRes.Ok}, fired={firedForUntrusted}");
            }

            using var updater = new GitHubAutoUpdateService(sec, storageOpts, auditSvc, new HttpClient(handler));
            var check = updater.CheckForUpdatesAsync("zaidwork/Qutb", currentVersionOverride: "3.0.0").GetAwaiter().GetResult();
            assert(
                check.Ok && check.UpdateAvailable &&
                check.LatestVersion == "4.0.0" &&
                check.ExpectedSha256 == payloadSha &&
                check.EntryExecutable == "CalculatorApp.exe" &&
                check.IsMandatory,
                "U06b CheckForUpdatesAsync parses GitHub Release + BOM manifest + custom EntryExecutable accurately",
                check.Message);

            // Reject tampered SHA-256 and delete poisoned package
            var tamperedCheck = check with { ExpectedSha256 = new string('a', 64) };
            var tamperedStage = updater.DownloadAndStageUpdateAsync(tamperedCheck, targetAppDirOverride: appDir).GetAwaiter().GetResult();
            assert(
                !tamperedStage.Success && tamperedStage.Message.Contains("SHA-256"),
                "U07a DownloadAndStageUpdateAsync rejects SHA-256 mismatch and refuses staging",
                tamperedStage.Message);

            // Stage genuine full-replacement update
            var events = new List<UpdateProgressInfo>();
            var staged = updater.DownloadAndStageUpdateAsync(
                check,
                targetAppDirOverride: appDir,
                progress: new Progress<UpdateProgressInfo>(p => events.Add(p))).GetAwaiter().GetResult();

            assert(
                staged.Success &&
                !string.IsNullOrWhiteSpace(staged.BackupFilePath) && File.Exists(staged.BackupFilePath) &&
                !string.IsNullOrWhiteSpace(staged.ExtractedDir) && File.Exists(Path.Combine(staged.ExtractedDir!, "CalculatorApp.exe")) &&
                !string.IsNullOrWhiteSpace(staged.UpdaterScriptPath) && File.Exists(staged.UpdaterScriptPath),
                "U07b DownloadAndStageUpdateAsync creates encrypted pre-update .agb backup, verifies SHA-256, extracts payload, and generates apply_update.ps1",
                staged.Message);

            // U08: Verify generated apply_update.ps1 AND installer/publish-release.ps1 syntax via PowerShell AST parser
            var psText = File.ReadAllText(staged.UpdaterScriptPath!);
            var repoRoot = FindRepoRoot(AppContext.BaseDirectory);
            var pubScriptPath = Path.Combine(repoRoot, "installer", "publish-release.ps1");
            var parsePsi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoLogo -NoProfile -NonInteractive -InputFormat None -Command \"$errs = $null; $null = [System.Management.Automation.Language.Parser]::ParseFile('{staged.UpdaterScriptPath!.Replace("'", "''")}', [ref]$null, [ref]$errs); if ($errs.Count -gt 0) {{ $errs | ForEach-Object {{ Write-Error $_.Message }}; exit 2 }}; $errs2 = $null; $null = [System.Management.Automation.Language.Parser]::ParseFile('{pubScriptPath.Replace("'", "''")}', [ref]$null, [ref]$errs2); if ($errs2.Count -gt 0) {{ $errs2 | ForEach-Object {{ Write-Error $_.Message }}; exit 3 }}; Write-Output 'AST_OK'\"",
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var parseProc = System.Diagnostics.Process.Start(parsePsi)!;
            parseProc.StandardInput.Close();
            var stdoutTask = parseProc.StandardOutput.ReadToEndAsync();
            var stderrTask = parseProc.StandardError.ReadToEndAsync();
            var exited = parseProc.WaitForExit(15000);
            if (!exited)
            {
                try { parseProc.Kill(entireProcessTree: true); } catch { }
            }
            var parseOut = exited ? stdoutTask.GetAwaiter().GetResult() : string.Empty;
            var parseErr = exited ? stderrTask.GetAwaiter().GetResult() : "Timed out after 15s";
            assert(
                exited && parseProc.ExitCode == 0 && parseOut.Contains("AST_OK") &&
                psText.Contains("Triggering Automatic Rollback") &&
                psText.Contains("CalculatorApp.exe") &&
                psText.Contains(".db") &&
                psText.Contains(".agb"),
                "U08 Generated apply_update.ps1 & publish-release.ps1 parse cleanly (0 AST syntax errors) with Auto-Rollback & DB protection",
                $"exited={exited}, exit={(exited ? parseProc.ExitCode : -1)}, out={parseOut.Trim()}, err={parseErr.Trim()}");

            // U09: Zaid tool check_system_updates works for Admin and blocks non-Admin
            using var zDb = new AppDbContext(dbOpts);
            var zExec = new ZaidToolExecutor(zDb, new PdfReportService(), new AgencyDocumentInfo(), sec, storageOptions: storageOpts, auditSvc: auditSvc, updateSvc: updater);
            var nonAdminRes = zExec.ExecuteToolCallAsync("check_system_updates", JsonDocument.Parse("""{"repo":"zaidwork/Qutb"}""").RootElement, RoleType.Developer).GetAwaiter().GetResult();
            var adminRes = zExec.ExecuteToolCallAsync("check_system_updates", JsonDocument.Parse("""{"repo":"zaidwork/Qutb"}""").RootElement, RoleType.Admin).GetAwaiter().GetResult();
            assert(
                !nonAdminRes.Executed && adminRes.Executed && adminRes.Message.Contains("4.0.0"),
                "U09 Zaid check_system_updates tool honors Admin RBAC and returns live version availability",
                $"adminMsg={adminRes.Message}");

            // U10: End-to-end UI, CI/CD workflow, and script presence + default repo verification
            var mainLayout = File.Exists(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Layout", "MainLayout.razor"))
                ? File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Layout", "MainLayout.razor"))
                : "";
            var settingsView = File.Exists(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "SettingsView.razor"))
                ? File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "SettingsView.razor"))
                : "";
            var workflowYml = File.Exists(Path.Combine(repoRoot, ".github", "workflows", "release-qutb.yml"))
                ? File.ReadAllText(Path.Combine(repoRoot, ".github", "workflows", "release-qutb.yml"))
                : "";
            var pubScript = File.Exists(pubScriptPath) ? File.ReadAllText(pubScriptPath) : "";

            assert(
                AppVersionInfo.DefaultGitHubOwner == "zaidwork" &&
                AppVersionInfo.DefaultGitHubRepo == "Qutb" &&
                mainLayout.Contains("ApplyUpdateNowAsync") &&
                mainLayout.Contains("update-modal-card") &&
                settingsView.Contains("CheckUpdatesAsync") &&
                settingsView.Contains("ApplySettingsUpdateAsync") &&
                workflowYml.Contains("update-manifest.json") &&
                pubScript.Contains("update-manifest.json"),
                "U10 UI Update Modal, Settings Updates Hub, GitHub Actions workflow, and release packager script are all wired for zaidwork/Qutb",
                $"root={repoRoot}");
        }
        finally
        {
            try
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
            catch { }
        }
    }

    private static string FindRepoRoot(string startDir)
    {
        var dir = new DirectoryInfo(startDir);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AgencyManager.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
