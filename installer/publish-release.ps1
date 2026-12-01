<#
.SYNOPSIS
    تجهيز حزمة تحديث ذرّي كاملة (ZIP + SHA-256 + update-manifest.json) جاهزة للنشر على GitHub Releases (zaidwork/Qutb).
.EXAMPLE
    .\installer\publish-release.ps1 -Version "3.1.0" -Notes "إضافة ميزات وتطوير شامل"
.EXAMPLE
    .\installer\publish-release.ps1 -Version "4.0.0" -CustomPayloadDir ".\my-calc-app" -EntryExecutable "MyCalc.exe" -Notes "تحويل كامل إلى برنامج جديد!"
#>
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,

    [string]$Notes = "تحديث ذرّي جديد لنظام Qutb / Vivid Pulse.",

    [string]$EntryExecutable = "AgencyManager.Desktop.exe",

    [string]$CustomPayloadDir = "",

    [switch]$Mandatory,

    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$tag = "v$Version"
$outDir = Join-Path $repoRoot "release\$tag"
$publishDir = Join-Path $outDir "_publish_staging"

New-Item -ItemType Directory -Path $outDir -Force | Out-Null
if (Test-Path $publishDir) { Remove-Item -Path $publishDir -Recurse -Force }

if ([string]::IsNullOrWhiteSpace($CustomPayloadDir)) {
    if (-not $SkipTests) {
        Write-Host "[1/4] تشغيل اختبارات التحقق والأمان (SecurityVerifySuite)..." -ForegroundColor Cyan
        dotnet run --project (Join-Path $repoRoot "scratch\SecurityVerifySuite\SecurityVerifySuite.csproj") -c Release
        if ($LASTEXITCODE -ne 0) { throw "فشلت اختبارات التحقق! تم إيقاف بناء الإصدار." }
    }

    Write-Host "[2/4] بناء ونشر تطبيق سطح المكتب (win-x64 Self-Contained v$Version)..." -ForegroundColor Cyan
    dotnet publish (Join-Path $repoRoot "src\AgencyManager.Desktop\AgencyManager.Desktop.csproj") `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:Version=$Version `
        -p:AssemblyVersion="$Version.0" `
        -p:FileVersion="$Version.0" `
        -o $publishDir
    if ($LASTEXITCODE -ne 0) { throw "فشل dotnet publish." }
    $sourcePayload = $publishDir
} else {
    $resolvedCustom = Resolve-Path $CustomPayloadDir
    Write-Host "[1/2] تجهيز حزمة مخصصة كاملة (Full Replacement Payload) من: $resolvedCustom" -ForegroundColor Yellow
    $sourcePayload = $resolvedCustom.Path
}

if (-not (Test-Path (Join-Path $sourcePayload $EntryExecutable))) {
    throw "الملف التنفيذي '$EntryExecutable' غير موجود داخل مجلد الحزمة: $sourcePayload"
}

Write-Host "[3/4] ضغط الحزمة وحساب بصمة SHA-256..." -ForegroundColor Cyan
$zipName = "Qutb-win-x64-$tag.zip"
$zipPath = Join-Path $outDir $zipName
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path (Join-Path $sourcePayload "*") -DestinationPath $zipPath -CompressionLevel Optimal -Force

$utf8NoBom = New-Object System.Text.UTF8Encoding $false
$sha256 = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$shaFile = Join-Path $outDir "$zipName.sha256"
[System.IO.File]::WriteAllText($shaFile, "$sha256  $zipName`r`n", $utf8NoBom)

Write-Host "[4/4] توليد update-manifest.json..." -ForegroundColor Cyan
$manifest = [ordered]@{
    version          = $Version
    tag              = $tag
    release_notes    = $Notes
    package_file     = $zipName
    sha256           = $sha256
    package_type     = "zip"
    entry_executable = $EntryExecutable
    mandatory        = [bool]$Mandatory
    published_at_utc = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
}
$manifestPath = Join-Path $outDir "update-manifest.json"
[System.IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 4), $utf8NoBom)

if (Test-Path $publishDir) { Remove-Item -Path $publishDir -Recurse -Force }

Write-Host ""
Write-Host "✅ تم تجهيز حزمة الإصدار $tag بنجاح داخل: $outDir" -ForegroundColor Green
Write-Host "   - $zipName"
Write-Host "   - $zipName.sha256 ($sha256)"
Write-Host "   - update-manifest.json"
Write-Host ""
Write-Host "للنشر على GitHub (zaidwork/Qutb):" -ForegroundColor Yellow
Write-Host "  الطريقة الآلية (CI/CD): git tag $tag && git push qutb main --tags"
Write-Host "  أو الرفع اليدوي: ارفع الملفات الثلاثة في GitHub -> Releases -> Draft a new release ($tag)"
