# Builds the Windows installer on the Windows PC (same result as publish.sh on the Mac):
#   1. runs all tests (engine + Windows-only),
#   2. publishes Sika.exe for win-x64 (self-contained: no .NET install needed to run it),
#   3. packs it with Velopack into windows\dist\Releases (Sika-win-Setup.exe + update files).
#
# The version comes from version.env (README -> Versioning); the package version is
# <MARKETING_VERSION>-build.<CURRENT_PROJECT_VERSION> so every build counts as newer for updates.
#
# Usage (PowerShell, from anywhere):  windows\scripts\publish.ps1 [-SkipTests]
# Needs: the .NET 10 SDK, and once:   dotnet tool install -g vpk --version 0.0.1298

param([switch]$SkipTests)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
Set-Location $root
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_ROLL_FORWARD = 'Major'   # vpk 0.0.1298 targets .NET 9; run it on 10

$envText = Get-Content version.env -Raw
$version = [regex]::Match($envText, 'MARKETING_VERSION=([0-9.]+)').Groups[1].Value
$build = [regex]::Match($envText, 'CURRENT_PROJECT_VERSION=([0-9]+)').Groups[1].Value
$packVersion = "$version-build.$build"
$out = 'windows\dist'
$publish = "$out\publish"

if (-not $SkipTests) {
    Write-Host '> tests'
    dotnet test windows\Sika.Windows.slnx --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'tests failed' }
}

Write-Host "> publish Sika $version ($build) for win-x64"
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish windows\src\Sika.App -c Release -r win-x64 --self-contained -o $publish --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }

Write-Host "> pack $packVersion"
New-Item -ItemType Directory -Force $out | Out-Null
# Release notes: the [Unreleased] section (or this build's section) of CHANGELOG.md.
$notes = "$out\release-notes.md"
$on = $false
$lines = foreach ($line in Get-Content CHANGELOG.md -Encoding UTF8) {
    if ($line -like '## `[*') {
        if ($on) { break }
        if ($line -like '## `[Unreleased`]*' -or $line -like "## ``[$version+$build``]*") { $on = $true; continue }
    }
    if ($on) { $line }
}
$lines | Set-Content $notes -Encoding UTF8

vpk pack --packId Sika --packVersion $packVersion --packDir $publish --mainExe Sika.exe `
    --packTitle Sika --packAuthors Sika --icon windows\src\Sika.App\Assets\Sika.ico `
    --releaseNotes $notes --outputDir "$out\Releases" --shortcuts StartMenuRoot
if ($LASTEXITCODE -ne 0) { throw 'vpk pack failed' }

Write-Host ''
Write-Host "Done: $out\Releases"
Get-ChildItem "$out\Releases" | ForEach-Object { $_.Name }
Write-Host ''
Write-Host 'Install: run Sika-win-Setup.exe (SmartScreen: More info -> Run anyway).'
Write-Host "Update:  Settings -> About -> Updates -> $root\$out\Releases -> Check for Updates."
