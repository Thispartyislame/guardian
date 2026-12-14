<#
.SYNOPSIS
  Removes Guardian and reverts every system change it made. Run from an elevated PowerShell:
    powershell -ExecutionPolicy Bypass -File "C:\Program Files\Guardian\Uninstall.ps1"
  -RemoveData  also delete C:\ProgramData\Guardian (logs, settings, history).
  -Force       remove Guardian even if some changes could not be reverted (they then stay on the PC).
               Can't be combined with -RemoveData after a failed revert: the data holds the only record
               of those changes, so it is always kept.
.DESCRIPTION
  If any change can't be reverted, the uninstall stops and leaves Guardian installed (and running), because
  Guardian.Service.exe and the change journal in the database are the only way to undo those changes.
  Fix the cause shown in the log, then run this again.
#>
#Requires -RunAsAdministrator
[CmdletBinding()]
param([switch]$RemoveData, [switch]$Force)
$ErrorActionPreference = 'Stop'

$Name       = 'Guardian'
$InstallDir = Join-Path $env:ProgramFiles 'Guardian'
$DataDir    = Join-Path $env:ProgramData 'Guardian'
$ServiceExe = Join-Path $InstallDir 'Service\Guardian.Service.exe'

Set-Location $env:TEMP   # don't sit inside the folder we're about to delete
$transcript = Join-Path $env:TEMP ('guardian-uninstall-{0:yyyyMMdd-HHmmss}.log' -f (Get-Date))
Start-Transcript -Path $transcript | Out-Null
try {
    if (Get-Process Guardian.Console -ErrorAction SilentlyContinue) {
        throw 'Guardian Console is open. Close it, then run Uninstall again.'
    }

    # 1. Stop the service first so it can't re-apply anything while we revert.
    $svc = Get-Service $Name -ErrorAction SilentlyContinue
    if ($svc -and $svc.Status -ne 'Stopped') {
        Write-Host '== Stopping service' -ForegroundColor Cyan
        $svcPid = (Get-CimInstance Win32_Service -Filter "Name='$Name'").ProcessId
        Stop-Service $Name -Force
        $svc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
        if ($svcPid) { Wait-Process -Id $svcPid -Timeout 30 -ErrorAction SilentlyContinue }
    }

    # 2. Replay the change journal backwards (registry/policy changes made by later phases).
    $revertOk = $false
    if (Test-Path $ServiceExe) {
        Write-Host '== Reverting system changes' -ForegroundColor Cyan
        & $ServiceExe --revert-all | Out-Host
        $revertOk = ($LASTEXITCODE -eq 0)
    } else {
        Write-Warning "$ServiceExe is missing, so journaled changes can't be reverted automatically."
    }
    if (-not $revertOk) {
        if ($RemoveData) {
            if ($svc) { Start-Service $Name -ErrorAction SilentlyContinue }
            throw "Not deleting data: some changes weren't reverted, and the journal in $DataDir\guardian.db is the only record of them. Fix the cause (see $DataDir\logs) and run Uninstall again. To remove the program anyway and keep the data, run it with -Force and without -RemoveData."
        }
        if (-not $Force) {
            if ($svc) { Start-Service $Name -ErrorAction SilentlyContinue }   # keep protecting until it's really removed
            throw "Some changes could not be reverted; Guardian was left installed. See $DataDir\logs (often: sign the managed account out first), then run Uninstall again. Use -Force to remove Guardian anyway and leave those changes in place."
        }
        Write-Warning 'Continuing because of -Force: changes that were not reverted stay on this PC.'
    }

    # 3. Remove the service. 1072 = already marked for deletion (it goes when the last handle closes).
    if ($svc) {
        Write-Host '== Removing service' -ForegroundColor Cyan
        sc.exe delete $Name | Out-Host
        if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -ne 1072) { throw "sc.exe delete failed (exit code $LASTEXITCODE)" }
    }

    # 4. Remove program files and the shortcut (all-users; older versions put it in the installing admin's own menu).
    if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
    foreach ($folder in 'CommonPrograms', 'Programs') {
        $lnk = Join-Path ([Environment]::GetFolderPath($folder)) 'Guardian Console.lnk'
        if (Test-Path $lnk) { Remove-Item $lnk -Force }
    }

    # 5. Data.
    if ($RemoveData) {
        if (Test-Path $DataDir) { Remove-Item $DataDir -Recurse -Force }
        Write-Host 'Data folder deleted.'
    } else {
        Write-Host "Kept your data in $DataDir (only admins can read it). Re-run with -RemoveData to delete it."
    }
    Write-Host "`nGuardian has been removed." -ForegroundColor Green
}
finally {
    Stop-Transcript | Out-Null
    Write-Host "Uninstall log: $transcript"
}
