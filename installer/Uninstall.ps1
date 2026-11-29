<#
.SYNOPSIS
  Removes Guardian and reverts every system change it made. Run from an elevated PowerShell:
    powershell -ExecutionPolicy Bypass -File "C:\Program Files\Guardian\Uninstall.ps1"
  Add -RemoveData to also delete C:\ProgramData\Guardian (logs, settings, history).
#>
#Requires -RunAsAdministrator
[CmdletBinding()]
param([switch]$RemoveData)
$ErrorActionPreference = 'Stop'

$Name       = 'Guardian'
$InstallDir = Join-Path $env:ProgramFiles 'Guardian'
$DataDir    = Join-Path $env:ProgramData 'Guardian'
$ServiceExe = Join-Path $InstallDir 'Service\Guardian.Service.exe'

Set-Location $env:TEMP   # don't sit inside the folder we're about to delete

# 1. Stop the service first so it can't re-apply anything while we revert.
$svc = Get-Service $Name -ErrorAction SilentlyContinue
if ($svc -and $svc.Status -ne 'Stopped') {
    Write-Host '== Stopping service' -ForegroundColor Cyan
    Stop-Service $Name -Force
    $svc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
}

# 2. Replay the change journal backwards (registry/policy changes made by later phases).
if (Test-Path $ServiceExe) {
    Write-Host '== Reverting system changes' -ForegroundColor Cyan
    & $ServiceExe --revert-all | Out-Host
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "Some changes could not be reverted; see $DataDir\logs. Uninstall will continue; fix those by hand."
    }
} else {
    Write-Warning "$ServiceExe is missing, so journaled changes can't be reverted automatically."
}

# 3. Remove the service.
if ($svc) {
    Write-Host '== Removing service' -ForegroundColor Cyan
    sc.exe delete $Name | Out-Host
}

# 4. Remove program files and the shortcut.
if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Guardian Console.lnk'
if (Test-Path $lnk) { Remove-Item $lnk -Force }

# 5. Data.
if ($RemoveData) {
    if (Test-Path $DataDir) { Remove-Item $DataDir -Recurse -Force }
    Write-Host 'Data folder deleted.'
} else {
    Write-Host "Kept your data in $DataDir (only admins can read it). Re-run with -RemoveData to delete it."
}
Write-Host "`nGuardian has been removed." -ForegroundColor Green
