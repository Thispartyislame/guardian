<#
.SYNOPSIS
  Installs or upgrades Guardian. Run from an elevated (Administrator) PowerShell, from the folder
  produced by Build.ps1:   powershell -ExecutionPolicy Bypass -File .\Install.ps1

.DESCRIPTION
  What this changes on the PC (all of it is undone by Uninstall.ps1):
   1. Creates a System Restore point (if System Protection is on), as a safety net.
   2. Copies the program to C:\Program Files\Guardian. Program Files is read-only for standard users,
      so nobody but an admin can replace Guardian's executables.
   3. Creates C:\ProgramData\Guardian, owned by Administrators, with inheritance turned off and only
      SYSTEM and Administrators allowed. (ProgramData normally lets every user read, and create folders
      they then own.) A pre-existing folder that a non-admin owns or that contains links is moved aside.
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

function Get-OwnerSid([string]$Path) {
    try { (Get-Acl -LiteralPath $Path).GetOwner([Security.Principal.SecurityIdentifier]).Value } catch { $null }
}

# True if $Path contains a junction/symlink anywhere below it. Doesn't descend into links, and treats
# "can't look" (e.g. permissions that lock admins out) as suspicious.
function Test-HasReparsePoint([string]$Path) {
    try {
        foreach ($e in Get-ChildItem -LiteralPath $Path -Force -ErrorAction Stop) {
            if ($e.Attributes -band [IO.FileAttributes]::ReparsePoint) { return $true }
            if ($e.PSIsContainer -and (Test-HasReparsePoint $e.FullName)) { return $true }
        }
        return $false
    } catch { return $true }
}

foreach ($f in 'Service\Guardian.Service.exe', 'Console\Guardian.Console.exe') {
    if (-not (Test-Path (Join-Path $Source $f))) { throw "Can't find $f under $Source. Run Build.ps1 first and install from .\dist." }
}
if (Get-Process Guardian.Console -ErrorAction SilentlyContinue) {
    throw 'Guardian Console is open. Close it, then run the installer again (its files are in use).'
}

# --- 3 (first, so the install transcript can go there) ---
Write-Host '== Securing data folder' -ForegroundColor Cyan
if (Test-Path -LiteralPath $DataDir) {
    # Anyone can create folders in ProgramData, and the creator owns them (and an owner can always change
    # permissions back). Only reuse the folder if an admin/system account owns it and it has no links.
    $me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $trustedOwners = @('S-1-5-18', 'S-1-5-32-544', $me)
    $item = Get-Item -LiteralPath $DataDir -Force
    $owner = Get-OwnerSid $DataDir
    if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or ($trustedOwners -notcontains $owner) -or (Test-HasReparsePoint $DataDir)) {
        $aside = 'Guardian.untrusted-{0:yyyyMMdd-HHmmss}' -f (Get-Date)
        Write-Warning "$DataDir was not created by an administrator (owner: $owner) or contains links. Moving it to $aside and starting fresh. You can delete it."
        Rename-Item -LiteralPath $DataDir -NewName $aside
    }
}
New-Item -ItemType Directory -Force $DataDir | Out-Null
# Owner: Administrators, for the folder and everything in it (an owner can always rewrite permissions).
Invoke-Checked icacls.exe @($DataDir, '/setowner', '*S-1-5-32-544', '/T', '/C', '/Q')
# /inheritance:r  = stop inheriting ProgramData's "Users can read/create" entries
# /grant:r        = replace any explicit entries for these SIDs with Full control, inherited by subfolders (CI) and files (OI)
# *S-1-5-18 = SYSTEM, *S-1-5-32-544 = Administrators (SIDs work in every Windows language)
Invoke-Checked icacls.exe @($DataDir, '/inheritance:r', '/grant:r', '*S-1-5-18:(OI)(CI)F', '*S-1-5-32-544:(OI)(CI)F')
if (Get-ChildItem -LiteralPath $DataDir -Force) {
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
        # "Stopped" is reported before the process has fully exited and released its files, so also wait for the process.
        $svcPid = (Get-CimInstance Win32_Service -Filter "Name='$Name'").ProcessId
        Stop-Service $Name -Force
        $existing.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
        if ($svcPid) { Wait-Process -Id $svcPid -Timeout 30 -ErrorAction SilentlyContinue }
    }

    # --- 2 ---
    # Copy into "<name>.new" first and swap folders only when the copy is complete, so a failed copy
    # never leaves Guardian without its program files.
    Write-Host "== Copying files to $InstallDir" -ForegroundColor Cyan
    New-Item -ItemType Directory -Force $InstallDir | Out-Null
    try {
        foreach ($sub in 'Service', 'Console') {
            $dest = Join-Path $InstallDir $sub
            $new = "$dest.new"; $old = "$dest.old"
            foreach ($p in $new, $old) { if (Test-Path $p) { Remove-Item $p -Recurse -Force } }
            Copy-Item (Join-Path $Source $sub) $new -Recurse -Force
            if (Test-Path $dest) { Rename-Item $dest (Split-Path $old -Leaf) }
            Rename-Item $new (Split-Path $dest -Leaf)
        }
        Copy-Item (Join-Path $Source 'Uninstall.ps1') $InstallDir -Force
    } catch {
        Write-Warning 'Copying the new version failed; putting the previous version back.'
        foreach ($sub in 'Service', 'Console') {
            $dest = Join-Path $InstallDir $sub
            if (-not (Test-Path $dest) -and (Test-Path "$dest.old")) { Rename-Item "$dest.old" $sub }
        }
        if ($existing) { Start-Service $Name -ErrorAction SilentlyContinue }
        throw
    }
    foreach ($sub in 'Service', 'Console') {
        Remove-Item (Join-Path $InstallDir "$sub.old") -Recurse -Force -ErrorAction SilentlyContinue
    }
    # Files from a browser-downloaded zip carry a "downloaded from the internet" mark, which makes
    # SmartScreen warn every time the console starts. They're ours, so remove the mark.
    Get-ChildItem $InstallDir -Recurse -File | Unblock-File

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
