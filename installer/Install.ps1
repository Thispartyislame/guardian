<#
.SYNOPSIS
  Installs or upgrades Guardian. Run from an elevated (Administrator) PowerShell, from the folder
  produced by Build.ps1:   powershell -ExecutionPolicy Bypass -File .\Install.ps1

.DESCRIPTION
  What this changes on the PC (all of it is undone by Uninstall.ps1):
   1. Creates a System Restore point (if System Protection is on), as a safety net.
   2. Copies the program to C:\Program Files\Guardian. Program Files is read-only for standard users,
      so nobody but an admin can replace Guardian's executables.
   3. Creates C:\ProgramData\Guardian with inheritance turned off and only SYSTEM and Administrators
      allowed. (ProgramData normally lets every user read, and create files.)
   4. Registers the "Guardian" Windows service: runs as LocalSystem, starts automatically at boot,
      restarts itself if it crashes, and has a permission list that lets only admins stop or change it.
  Later phases journal any registry or policy changes they make in the database, and Uninstall.ps1
  replays that journal to put them back.
#>
#Requires -RunAsAdministrator
[CmdletBinding()]
param([string]$Source = $PSScriptRoot)
$ErrorActionPreference = 'Stop'

$Name       = 'Guardian'
$InstallDir = Join-Path $env:ProgramFiles 'Guardian'
$DataDir    = Join-Path $env:ProgramData 'Guardian'
$ServiceExe = Join-Path $InstallDir 'Service\Guardian.Service.exe'
$ConsoleExe = Join-Path $InstallDir 'Console\Guardian.Console.exe'

function Invoke-Checked([string]$Exe, [string[]]$Arguments) {
    & $Exe @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$Exe $($Arguments -join ' ') failed (exit code $LASTEXITCODE)" }
}

foreach ($f in 'Service\Guardian.Service.exe', 'Console\Guardian.Console.exe') {
    if (-not (Test-Path (Join-Path $Source $f))) { throw "Can't find $f under $Source. Run Build.ps1 first and install from .\dist." }
}

# --- 3 (first, so the install transcript can go there) ---
Write-Host '== Securing data folder' -ForegroundColor Cyan
New-Item -ItemType Directory -Force $DataDir | Out-Null
# /inheritance:r  = stop inheriting ProgramData's "Users can read/create" entries
# /grant:r        = replace any explicit entries for these SIDs with Full control, inherited by subfolders (CI) and files (OI)
# *S-1-5-18 = SYSTEM, *S-1-5-32-544 = Administrators (SIDs work in every Windows language)
Invoke-Checked icacls.exe @($DataDir, '/inheritance:r', '/grant:r', '*S-1-5-18:(OI)(CI)F', '*S-1-5-32-544:(OI)(CI)F')
if (Get-ChildItem $DataDir -Force) {
    Invoke-Checked icacls.exe @("$DataDir\*", '/reset', '/T', '/C', '/Q')   # children: inherit the folder's ACL only
}
$logDir = Join-Path $DataDir 'logs'
New-Item -ItemType Directory -Force $logDir | Out-Null
Start-Transcript -Path (Join-Path $logDir ("install-{0:yyyyMMdd-HHmmss}.log" -f (Get-Date))) | Out-Null

try {
    # --- 1 ---
    Write-Host '== Creating a System Restore point' -ForegroundColor Cyan
    try { Checkpoint-Computer -Description 'Before installing Guardian' -RestorePointType APPLICATION_INSTALL }
    catch { Write-Warning "No restore point created ($($_.Exception.Message)). Continuing." }

    # --- stop an existing copy (upgrade) ---
    $existing = Get-Service $Name -ErrorAction SilentlyContinue
    if ($existing -and $existing.Status -ne 'Stopped') {
        Write-Host '== Stopping existing service' -ForegroundColor Cyan
        Stop-Service $Name -Force
        $existing.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
    }

    # --- 2 ---
    Write-Host "== Copying files to $InstallDir" -ForegroundColor Cyan
    New-Item -ItemType Directory -Force $InstallDir | Out-Null
    foreach ($sub in 'Service', 'Console') {
        $dest = Join-Path $InstallDir $sub
        if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
        Copy-Item (Join-Path $Source $sub) $InstallDir -Recurse -Force
    }
    Copy-Item (Join-Path $Source 'Uninstall.ps1') $InstallDir -Force

    # --- 4 ---
    Write-Host '== Registering the Guardian service' -ForegroundColor Cyan
    if (-not $existing) {
        # New-Service keeps the quotes around the path. An unquoted path with spaces is a classic
        # Windows hole (Windows would try C:\Program.exe first).
        New-Service -Name $Name -BinaryPathName "`"$ServiceExe`"" -DisplayName 'Guardian' `
            -Description 'Parental controls: screen time, website rules and activity logging.' `
            -StartupType Automatic | Out-Null
    } else {
        Set-Service -Name $Name -StartupType Automatic
    }
    # Restart after 5 s, 5 s, then 30 s if it crashes; reset the failure count after a day.
    Invoke-Checked sc.exe @('failure', $Name, 'reset=', '86400', 'actions=', 'restart/5000/restart/5000/restart/30000')
    # Also treat "exited with an error code" as a failure, not just crashes.
    Invoke-Checked sc.exe @('failureflag', $Name, '1')
    # Service permissions (SDDL):
    #   SY (SYSTEM) and BA (Administrators): start, stop, configure
    #   IU (interactive users, i.e. anyone signed in) and SU (service logons): query status only
    # This is Windows' usual default, set explicitly so it can be verified and can't drift.
    Invoke-Checked sc.exe @('sdset', $Name, 'D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)')

    $imagePath = (Get-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Services\$Name").ImagePath
    if (-not $imagePath.StartsWith('"')) { throw "Service path is not quoted: $imagePath" }

    Write-Host '== Starting the service' -ForegroundColor Cyan
    Start-Service $Name
    (Get-Service $Name).WaitForStatus('Running', [TimeSpan]::FromSeconds(30))

    # Start menu shortcut, for the admin running this installer only.
    $lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Guardian Console.lnk'
    $shell = New-Object -ComObject WScript.Shell
    $s = $shell.CreateShortcut($lnk); $s.TargetPath = $ConsoleExe; $s.Description = 'Guardian admin console'; $s.Save()

    Write-Host "`nGuardian is installed and running." -ForegroundColor Green
    Write-Host "  Console:      Start menu > Guardian Console (or $ConsoleExe)"
    Write-Host "  Service log:  $logDir"
    Write-Host '  Next: open the console, go to Accounts, and choose the account to manage.'
}
finally {
    Stop-Transcript | Out-Null
}
