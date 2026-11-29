# Guardian

Parental controls for a Windows 11 PC, run from an administrator account and applied to one or more
standard accounts: screen time, website rules, activity logging. No keylogging.

**Status:** Phase 1 of 6 is built: the service, installer, database and Admin Console, with sign-in/out and
lock/unlock logging. Screen time limits are stored and editable but **not enforced until Phase 2**. See
[ARCHITECTURE.md](ARCHITECTURE.md) for the design and the phase plan.

## Get a build

**Easiest:** every push builds on GitHub. Open the repo's **Actions** tab, pick the latest green
**build** run, and download **guardian-dist** under *Artifacts*. Unzip it anywhere.

**Or build it yourself** on Windows with the .NET 8 SDK (`winget install Microsoft.DotNet.SDK.8`):

```powershell
powershell -ExecutionPolicy Bypass -File .\installer\Build.ps1
```

That runs the unit tests and writes `.\dist\` (self-contained: the target PC doesn't need .NET).

## Install

From an **elevated** PowerShell (right-click → Run as administrator), inside the `dist` folder:

```powershell
powershell -ExecutionPolicy Bypass -File .\Install.ps1
```

Then open **Guardian Console** from the Start menu, go to **Accounts**, select your son's account and
press **Manage**. The account must have signed in to the PC at least once to appear. You don't need its
Microsoft-account email: Guardian identifies accounts by their Windows SID.

Re-running `Install.ps1` from a newer `dist` upgrades in place and keeps your data.

## Uninstall

```powershell
powershell -ExecutionPolicy Bypass -File "C:\Program Files\Guardian\Uninstall.ps1"
```

This stops the service, reverts every system change Guardian journaled, and removes the program. Your
data in `C:\ProgramData\Guardian` is kept unless you add `-RemoveData`.

## Where things are

| What | Where |
|---|---|
| Program | `C:\Program Files\Guardian\` (read-only for standard users) |
| Database, logs | `C:\ProgramData\Guardian\` (SYSTEM + Administrators only) |
| Service log | `C:\ProgramData\Guardian\logs\service-YYYYMMDD.log` (30 days kept) |
| Install transcripts | `C:\ProgramData\Guardian\logs\install-*.log` |

## Develop

```bash
dotnet test tests/Guardian.Tests   # works on Windows, Linux or macOS
dotnet build Guardian.sln          # Windows projects also compile on Linux/macOS (EnableWindowsTargeting)
```

To run the service in a terminal instead of as a Windows service (elevated prompt; stop the installed
service first so the admin pipe name is free):

```powershell
dotnet run --project src\Guardian.Service -- --console
```

Session notifications only arrive when it runs as a real service, so test sign-in logging with the installed copy.

See [TESTING.md](TESTING.md) for the manual test checklist.
