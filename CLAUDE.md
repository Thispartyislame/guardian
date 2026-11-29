# Guardian: handoff notes

Windows 11 parental control. C#/.NET 8. Design and phase plan: `ARCHITECTURE.md`. Manual tests: `TESTING.md`.

## Settled decisions (don't re-choose)
- PC is **Windows Home**: no AppLocker/gpedit. Use service-side process killing; LSA API instead of secpol.
- Default **blocklist**; kid uses **Chrome**; category filter = Cloudflare for Families via Chrome's forced DoH.
- Retention 90 days. The kid's account is a Microsoft account; another managed user will come later, so
  everything is per-SID with a profile per managed user.
- Limits not decided: generic defaults in `ProfileSettings.CreateDefault()`, editable in the console.
- Stack: WPF console, PowerShell installer, SQLite (Microsoft.Data.Sqlite), Serilog file log.

## Conventions
- `Guardian.Core` has no Windows APIs; put logic there and unit-test it (`tests/Guardian.Tests`, xUnit).
- The service is the only DB writer. The console reads the DB read-only and writes via the admin pipe.
- Schema changes: append to `Guardian.Data/Migrations.cs`, never edit existing entries.
- Any system change (registry, privileges, logon hours, WFP) must be journaled so `--revert-all` can undo
  it. Registry: always go through `RegistryChanges`. New kinds need a revert handler.
- The agent is untrusted: enforcement decisions are made in the service.
- Explain non-obvious Windows choices in comments (the owner is a hobbyist, not a Windows internals expert).

## Building in a Linux container
Ubuntu's `dotnet-sdk-8.0` package lacks the WPF targets. Copy
`sdk/*/Sdks/Microsoft.NET.Sdk.WindowsDesktop` from Microsoft's SDK .deb
(packages.microsoft.com/ubuntu/22.04/prod) into `/usr/lib/dotnet/sdk/<ver>/Sdks/`.
`builds.dotnet.microsoft.com` may be blocked. Windows-only code compiles but can't run here.

## Status
- Phase 1 done (built and unit-tested on Linux, not yet run on Windows): service, session logging,
  admin pipe, console (Overview, Accounts, Screen time editor, Sign-in log, Alerts, Settings),
  installer/uninstaller, change journal, CI build.
- Next: Phase 2. Starting session lock state at service start is not read yet (assumed unlocked); read it
  with `WTSQuerySessionInformation(WTSSessionInfoEx)` in Phase 2.
