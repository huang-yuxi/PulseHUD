<#
.SYNOPSIS
    Registers or unregisters a Windows Scheduled Task so PulseHUD starts at logon
    with elevated privileges (no UAC prompt) for full PresentMon ETW + PawnIO CPU sensors.
#>
[CmdletBinding()]
param(
    [switch]$Uninstall,
    [string]$ExecutablePath = ""
)

$ErrorActionPreference = "Stop"
if ([string]::IsNullOrWhiteSpace($ExecutablePath)) {
    $ExecutablePath = Join-Path $PSScriptRoot "..\src\PulseHUD.App\bin\Release\net10.0-windows\PulseHUD.exe"
}
$taskName = "PulseHUD"

if ($Uninstall) {
    if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) {
        Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
        Write-Host "Removed scheduled task '$taskName'." -ForegroundColor Yellow
    } else {
        Write-Host "Scheduled task '$taskName' does not exist." -ForegroundColor Gray
    }
    exit 0
}

$resolvedExe = (Resolve-Path $ExecutablePath).Path
$action = New-ScheduledTaskAction -Execute $resolvedExe -WorkingDirectory (Split-Path $resolvedExe -Parent)
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
$principal = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet `
    -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit (New-TimeSpan -Seconds 0) `
    -RestartCount 3 `
    -RestartInterval (New-TimeSpan -Minutes 1)

Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
Write-Host "Registered elevated logon task '$taskName' -> $resolvedExe" -ForegroundColor Green
Write-Host "Tip: You can launch it immediately without UAC via: schtasks /run /tn PulseHUD" -ForegroundColor Cyan
