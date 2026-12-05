<#
.SYNOPSIS
  Builds, tests, publishes and self-tests NR2003 Season Manager for Windows x64.

.DESCRIPTION
  1. dotnet test (all unit/integration tests)
  2. dotnet publish -> dist/win-x64/NR2003SeasonManager.exe (self-contained, single file, compressed)
  3. Generates Assets/NumberFonts: one transparent PNG per number font (team cutouts + generated art)
  4. Runs the exe in --smoke mode (seeds synthetic demo seasons, opens every screen) and checks its report
  5. Optionally captures screenshots at 1366x768 and 1920x1080 (--screenshots)
  6. Writes SHA256SUMS.txt + release-info.json and zips everything to dist/NR2003SeasonManager-win-x64.zip

.EXAMPLE
  pwsh ./build-release.ps1
  pwsh ./build-release.ps1 -Screenshots -SkipTests
#>
[CmdletBinding()]
param(
    [switch]$SkipTests,
    [switch]$SkipSelfTest,
    [switch]$Screenshots,
    [switch]$SkipNumberArt,
    [int]$SelfTestTimeoutSeconds = 600
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = $PSScriptRoot
$dist = Join-Path $root 'dist'
$out = Join-Path $dist 'win-x64'
$exeName = 'NR2003SeasonManager.exe'
$exe = Join-Path $out $exeName

function Step($text) { Write-Host "`n==> $text" -ForegroundColor Cyan }
function Invoke-Checked([string]$file, [string[]]$arguments) {
    & $file @arguments
    if ($LASTEXITCODE -ne 0) { throw "$file $($arguments -join ' ') failed with exit code $LASTEXITCODE" }
}

Step 'Environment'
Invoke-Checked 'dotnet' @('--version')
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force -Path $out | Out-Null

if (-not $SkipTests) {
    Step 'Tests'
    Invoke-Checked 'dotnet' @('test', (Join-Path $root 'tests/NR2003.SeasonManager.Tests'), '-c', 'Release', '--logger', 'trx;LogFileName=tests.trx', '--results-directory', (Join-Path $dist 'test-results'))
}

Step 'Publish (self-contained single-file win-x64)'
Invoke-Checked 'dotnet' @('publish', (Join-Path $root 'src/NR2003.SeasonManager.App'), '-c', 'Release', '-r', 'win-x64', '-o', $out, '-p:ContinuousIntegrationBuild=true')
if (-not (Test-Path $exe)) { throw "Publish did not produce $exe" }

if (-not $SkipNumberArt) {
    Step 'Number fonts (Assets/NumberFonts: one transparent PNG per number font)'
    Invoke-Checked 'dotnet' @('run', '--project', (Join-Path $root 'src/NR2003.SeasonManager.DataTools'), '-c', 'Release', '--',
        'numbers', '--out', (Join-Path $out 'Assets/NumberFonts'), '--fonts-csv', (Join-Path $root 'data/numbers/nascar_number_fonts_2006-2026.csv'))
}

Step 'Documentation'
foreach ($f in 'README.md', 'RULES_AND_SOURCES.md', 'THIRD_PARTY_NOTICES.md', 'licenses') {
    $p = Join-Path $root $f
    if (Test-Path $p) { Copy-Item $p $out -Recurse }
}

function Invoke-SelfTest([string[]]$arguments, [string]$label) {
    $report = Join-Path $dist "selftest-$label.json"
    $data = Join-Path $dist "selftest-data-$label"
    foreach ($x in $report, $data) { if (Test-Path $x) { Remove-Item $x -Recurse -Force } }
    $env:NR2003SM_SELFTEST_REPORT = $report
    try {
        $p = Start-Process -FilePath $exe -ArgumentList ($arguments + @('--data', "`"$data`"")) -PassThru
        if (-not $p.WaitForExit($SelfTestTimeoutSeconds * 1000)) { $p.Kill(); $code = -1; Write-Warning "Self-test '$label' timed out after $SelfTestTimeoutSeconds s" }
        else { $code = $p.ExitCode }
    }
    finally { Remove-Item Env:NR2003SM_SELFTEST_REPORT -ErrorAction SilentlyContinue }
    if (Test-Path $report) { Get-Content $report | Write-Host }
    else { Write-Warning "No self-test report written for '$label'" }
    if ($code -ne 0) {
        $log = Join-Path $data 'Logs/app.log'
        if (Test-Path $log) { Write-Host "---- app.log ----"; Get-Content $log -Tail 200 | Write-Host }
        else { Write-Warning "No app log at $log" }
        Write-Host "---- Windows event log (.NET Runtime / Application Error) ----"
        Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = '.NET Runtime', 'Application Error' } -MaxEvents 4 -ErrorAction SilentlyContinue |
            ForEach-Object { Write-Host "[$($_.TimeCreated)] $($_.ProviderName)"; Write-Host $_.Message }
        throw "Self-test '$label' failed with exit code $code"
    }
    Write-Host "Self-test '$label' passed." -ForegroundColor Green
}

if (-not $SkipSelfTest) {
    Step 'Launch self-test (--smoke)'
    Invoke-SelfTest @('--smoke') 'smoke'
    if ($Screenshots) {
        Step 'Screenshots (1366x768 and 1920x1080)'
        $shots = Join-Path $dist 'screenshots'
        if (Test-Path $shots) { Remove-Item $shots -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $shots | Out-Null
        Invoke-SelfTest @('--screenshots', "`"$shots`"") 'screenshots'
    }
}

Step 'Checksums and release info'
$exeItem = Get-Item $exe
$hash = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $exeName" | Set-Content -Encoding ascii (Join-Path $out 'SHA256SUMS.txt')
$numberArt = Join-Path $out 'Assets/NumberFonts'
$info = [ordered]@{
    product        = 'NR2003 Season Manager'
    version        = (Get-Item $exe).VersionInfo.ProductVersion
    builtUtc       = (Get-Date).ToUniversalTime().ToString('o')
    commit         = $(try { (git -C $root rev-parse HEAD) } catch { '' })
    exe            = $exeName
    exeBytes       = $exeItem.Length
    exeMegabytes   = [math]::Round($exeItem.Length / 1MB, 1)
    sha256         = $hash
    seriesLogos    = @(Get-ChildItem (Join-Path $out 'SeriesLogos') -Filter *.png -ErrorAction SilentlyContinue).Count
    numberFontFiles = $(if (Test-Path $numberArt) { @(Get-ChildItem $numberArt -Recurse -Filter *.png).Count } else { 0 })
    selfTest       = $(if ($SkipSelfTest) { 'skipped' } else { 'passed' })
}
$info | ConvertTo-Json | Set-Content -Encoding utf8 (Join-Path $dist 'release-info.json')
$info | Format-List | Out-String | Write-Host

Step 'Zip'
$zip = Join-Path $dist 'NR2003SeasonManager-win-x64.zip'
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip -CompressionLevel Optimal
$zipHash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
"$zipHash  NR2003SeasonManager-win-x64.zip" | Set-Content -Encoding ascii (Join-Path $dist 'NR2003SeasonManager-win-x64.zip.sha256')
Write-Host "`nDone: $exe ($($info.exeMegabytes) MB, sha256 $hash)`n      $zip" -ForegroundColor Green
