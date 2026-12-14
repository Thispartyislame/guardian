# Manual test checklist

Run these on the real PC (or a spare one) after each phase. Tick as you go. "Admin" = your account,
"Kid" = the managed account.

**Before Phase 1:** make sure you can sign in to your admin account and know its password. If you have
a spare PC or a VirtualBox VM, try it there first (Home has no Hyper-V). `Install.ps1` also creates a
System Restore point when System Protection is on.

## Phase 1: install, service, console, sign-in logging

### Install
If you downloaded the zip from GitHub, Windows may show "Windows protected your PC" (SmartScreen) for the unsigned files. Choose *More info → Run anyway*. If Smart App Control is on, it can block them outright; it can only be turned off in Windows Security, and not back on without resetting Windows, so decide that before you start.
- [ ] Elevated PowerShell in `dist\`: `powershell -ExecutionPolicy Bypass -File .\Install.ps1` finishes with "Guardian is installed and running".
- [ ] `Get-Service Guardian` shows **Running**, StartType **Automatic**.
- [ ] `sc.exe qc Guardian` shows `BINARY_PATH_NAME` **in quotes** and `SERVICE_START_NAME : LocalSystem`.
- [ ] `sc.exe qfailure Guardian` lists three RESTART actions.
- [ ] `icacls C:\ProgramData\Guardian` shows only `NT AUTHORITY\SYSTEM:(OI)(CI)(F)` and `BUILTIN\Administrators:(OI)(CI)(F)`.
- [ ] `C:\ProgramData\Guardian\logs\service-<today>.log` exists and has a "Guardian service … starting" line.

### Console
- [ ] Start menu → Guardian Console shows a UAC prompt; after Yes the Overview says "Guardian service is running".
- [ ] Your session is listed under Signed-in sessions.
- [ ] **Accounts:** Kid's account is listed (if not: sign in as Kid once, sign out, Refresh). Your account shows Administrator = ✔.
- [ ] Select your own account → Manage → refused with the "administrator" message.
- [ ] Select Kid → Manage → Managed = ✔. Alerts tab shows "… is now managed".
- [ ] Elevated: `Stop-Service Guardian` while the console is open → within about 10 s the Overview says "not reachable", the sessions list empties, and the status bar says "retrying". `Start-Service Guardian` → it reconnects by itself.
- [ ] **Screen time:** shows 120 for Mon–Fri, 240 for Sat/Sun, `07:00-21:00`, `15, 5, 1`, `120`, your time zone. Change Monday to 90 → Save → Reload → still 90.
- [ ] Enter `abc` for a day, or `25:00-26:00` for hours → Save gives a clear error and nothing is saved.
- [ ] **Settings:** retention shows 90. Set 30 → Save → close and reopen the console → 30. Set it back to 90.

### As Kid (sign in to Kid's account, or switch user)
- [ ] Run `C:\Program Files\Guardian\Console\Guardian.Console.exe` → UAC asks for an **admin password**; Cancel → nothing opens.
- [ ] `sc.exe stop Guardian` → **Access is denied** (error 5).
- [ ] Task Manager → Services → Guardian → right-click Stop → fails / greyed out.
- [ ] `dir C:\ProgramData\Guardian` → **Access is denied**.
- [ ] In cmd: `echo x > "C:\Program Files\Guardian\x.txt"` and `echo x > "C:\Program Files\Guardian\Service\x.dll"` → both **Access is denied**.
- [ ] Lock (Win+L), unlock, sign out.

### Back as Admin: sign-in log
- [ ] **Sign-in log** tab, today: Kid's Logon, Lock, Unlock, Logoff appear with Managed = ✔ and the right times.
- [ ] Your own switch-user events appear with Managed = ☐.
- [ ] "Managed accounts only" hides yours; search box `logoff` filters.

### Resilience
- [ ] Screen time tab: enter `00:00-00:00` for allowed hours → Save works (it means all day).
- [ ] Elevated: `taskkill /f /im Guardian.Service.exe` → within about 5 s `Get-Service Guardian` is Running again (restart-on-failure). The log shows a new start.
- [ ] Reboot → service Running; log has SystemShutdown/ServiceStop before the reboot and ServiceStart + Present after.
- [ ] Elevated: `icacls C:\ProgramData\Guardian /grant *S-1-5-32-545:R` (grants Users read), then `Restart-Service Guardian` → Alerts tab shows a "data-acl" warning, and `icacls` is back to the two entries.

### Tampering with the data folder
- [ ] (Do this before the first install, or after `Uninstall.ps1 -RemoveData`.) As Kid: `mkdir C:\ProgramData\Guardian`. Then install as Admin → the installer warns the folder "was not created by an administrator" and moves it to `C:\ProgramData\Guardian.untrusted-…`. `icacls C:\ProgramData\Guardian` shows only the SYSTEM and Administrators entries, and `(Get-Acl C:\ProgramData\Guardian).Owner` is `BUILTIN\Administrators`. Delete the `.untrusted-…` folder.
- [ ] Elevated: `cmd /c mklink /J C:\ProgramData\Guardian\evil C:\Windows\Temp`, then `Restart-Service Guardian` → Alerts shows "removed link …\evil", and the link is gone (`C:\Windows\Temp` is untouched).

### Upgrade and uninstall
- [ ] With Guardian Console open, run `Install.ps1` → it refuses and asks you to close the console. Nothing changes; the service keeps running.
- [ ] Run `Install.ps1` again from a newer `dist` → succeeds; managed account and settings are still there; no `Service.old`/`Service.new` folders are left in `C:\Program Files\Guardian`.
- [ ] `powershell -ExecutionPolicy Bypass -File "C:\Program Files\Guardian\Uninstall.ps1"` → prints "Uninstall log: …", service gone (`Get-Service Guardian` errors), `C:\Program Files\Guardian` gone, data kept.
- [ ] Reinstall → previous settings and log are still there. Uninstall again with `-RemoveData` → `C:\ProgramData\Guardian` gone.
