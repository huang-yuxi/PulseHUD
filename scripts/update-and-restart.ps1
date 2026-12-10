<#
.SYNOPSIS
    Stops any running PulseHUD instance, rebuilds the canonical Release binary
    (used by the Windows Startup task), and relaunches PulseHUD.
#>
[CmdletBinding()]
param(
    [switch]$Peek
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path $PSScriptRoot -Parent
$dotnet = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }

Write-Host "Stopping running PulseHUD..." -ForegroundColor Cyan
Stop-Process -Name "PulseHUD" -Force -ErrorAction SilentlyContinue
Stop-Process -Name "PulseHUD.StressWorker" -Force -ErrorAction SilentlyContinue
Stop-Process -Name "PresentMon" -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500

Write-Host "Building PulseHUD Release..." -ForegroundColor Cyan
& $dotnet build (Join-Path $repoRoot "PulseHUD.sln") -c Release --no-restore
if ($LASTEXITCODE -ne 0) {
    & $dotnet build (Join-Path $repoRoot "PulseHUD.sln") -c Release
    if ($LASTEXITCODE -ne 0) { throw "Build failed." }
}

$exe = Join-Path $repoRoot "src\PulseHUD.App\bin\Release\net10.0-windows\PulseHUD.exe"
$argsList = if ($Peek) { @("--peek") } else { @() }

Write-Host "Launching $exe..." -ForegroundColor Green
Start-Process -FilePath $exe -ArgumentList $argsList -WorkingDirectory (Split-Path $exe -Parent)
