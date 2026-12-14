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

## Multi-agent setup (orchestrator + specialists)
The main session is the orchestrator: it talks to the owner, runs the workflows, checks the result,
and commits. The work is done by specialists defined in `.claude/agents/`:

| Agent | Owns |
|---|---|
| `core-data` | `Guardian.Core`, `Guardian.Data`, `Guardian.Ipc`, `tests/` |
| `windows-service` | `Guardian.Service`, Win32 interop |
| `console-wpf` | `Guardian.Console` (and the future agent's UI) |
| `installer-docs` | `installer/`, CI, README/ARCHITECTURE/TESTING, CLAUDE.md status |
| `reviewer` | read-only bug review |

Saved workflows in `.claude/workflows/` (ask Claude to "run the build-phase workflow"):
- `build-phase` with `{ phase: "2" }`: plan → specialists implement in dependency order
  (core-data → windows-service → console-wpf → installer-docs; sequential because they share one
  working tree) → nested `review` → one fixer applies confirmed findings. Leaves changes uncommitted.
  `{ reviewOnly: true, focus: "..." }` skips straight to review + fix.
- `review` with optional `{ focus, areas }`: one reviewer per area (service, ipc-console, core-data,
  installer-docs), then a skeptic per area tries to refute each finding. Returns confirmed / uncertain /
  refuted; edits nothing.

Agent definitions in `.claude/agents/` load when a session starts; in the session that creates or edits
them, the workflows fall back to default agents told to follow the same file. A full `build-phase` run
uses about 14 agents. After it, the orchestrator reads the diff, runs
`dotnet build` + `dotnet test` itself, updates Status below, and commits.

## Building in a Linux container
Ubuntu's `dotnet-sdk-8.0` package lacks the WPF targets. Copy
`sdk/*/Sdks/Microsoft.NET.Sdk.WindowsDesktop` from Microsoft's SDK .deb
(packages.microsoft.com/ubuntu/22.04/prod) into `/usr/lib/dotnet/sdk/<ver>/Sdks/`.
`builds.dotnet.microsoft.com` may be blocked. Windows-only code compiles but can't run here.

## Status
- Phase 1 done (built and unit-tested on Linux, not yet run on Windows): service, session logging,
  admin pipe, console (Overview, Accounts, Screen time editor, Sign-in log, Alerts, Settings),
  installer/uninstaller, change journal, CI build.
- Phase 1 reviewed by the `review` workflow (19 confirmed findings, all fixed): hive loading for
  HKEY_USERS changes, crash-restart for failed background loops, pipe-name squatting, data-folder
  owner/link checks, installer upgrade rollback, uninstall refusing to drop the journal, console stale
  states, all-day windows (00:00-00:00), LIKE escaping, newer-schema alert.
- Next: Phase 2. Starting session lock state at service start is not read yet (assumed unlocked); read it
  with `WTSQuerySessionInformation(WTSSessionInfoEx)` in Phase 2.
