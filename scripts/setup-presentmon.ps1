<#
.SYNOPSIS
    Downloads the official standalone Intel PresentMon v2 console executable from GitHub Releases.
#>
[CmdletBinding()]
param(
    [string]$DestinationDir = ""
)

$ErrorActionPreference = "Stop"
if ([string]::IsNullOrWhiteSpace($DestinationDir)) {
    $DestinationDir = Join-Path $PSScriptRoot "..\tools\presentmon"
}
New-Item -ItemType Directory -Path $DestinationDir -Force | Out-Null

Write-Host "Querying latest GameTechDev/PresentMon release from GitHub..." -ForegroundColor Cyan
$headers = @{ "User-Agent" = "PulseHUD-Setup" }
$release = Invoke-RestMethod -Uri "https://api.github.com/repos/GameTechDev/PresentMon/releases/latest" -Headers $headers

$asset = $release.assets | Where-Object { $_.name -match '^PresentMon-.*-x64\.exe$' } | Select-Object -First 1
if (-not $asset) {
    $asset = $release.assets | Where-Object { $_.name -match '^PresentMon-.*\.exe$' -and $_.name -notmatch 'arm64' } | Select-Object -First 1
}

if (-not $asset) {
    throw "Could not find a standalone PresentMon x64 .exe asset in release $($release.tag_name)."
}

$targetExe = Join-Path $DestinationDir "PresentMon.exe"
$versionFile = Join-Path $DestinationDir "version.txt"

Write-Host "Downloading $($asset.name) ($($release.tag_name))..." -ForegroundColor Cyan
Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $targetExe -Headers $headers
Set-Content -Path $versionFile -Value "$($release.tag_name) | $($asset.name)" -Encoding UTF8

Write-Host "Installed PresentMon to $targetExe ($($release.tag_name))" -ForegroundColor Green
