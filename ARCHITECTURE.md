# Guardian architecture

## Decisions for this PC

| Question | Answer | Consequence |
|---|---|---|
| Windows edition | **Home** | No AppLocker or Group Policy editor. Unapproved programs are stopped by the service killing them on launch (Phase 3). `secpol.msc` changes are done via the LSA API instead. |
| Filter mode default | **Blocklist** | Allowlist stays available per profile. |
| Browser | **Chrome** | Chrome policies in his registry hive. Edge, Firefox and other browsers get blocked for him. |
| Category filter | **Cloudflare for Families** | His Chrome is forced to DNS-over-HTTPS via `family.cloudflare-dns.com` (malware + adult content). No account; your browsing is unaffected. |
| Retention | **90 days** | Setting in the console. |
| Accounts | His is a Microsoft account; another managed user may be added later | Accounts are identified by SID and picked from a list, so no email is needed. Each managed account points at a profile; all use "Default" for now. |
| Limits | Not decided | Placeholder defaults: 2h weekdays, 4h weekends, allowed 07:00–21:00, warnings at 15/5/1 min, 2 min sign-out grace. Editable in the console. |

## Components

```
  ┌─────────────── his session ───────────────┐      ┌──────────── your session ─────────────┐
  │  Guardian.Agent (Phase 2)                 │      │  Guardian.Console (WPF, elevated)      │
  │  tray: warnings, foreground app, shots    │      │  reads DB read-only, sends commands    │
  └──────────────┬────────────────────────────┘      └──────────────┬─────────────────────────┘
                 │ \\.\pipe\guardian-agent (Phase 2)                │ \\.\pipe\guardian-admin
                 │ ACL: SYSTEM + his SID                            │ ACL: SYSTEM + Administrators, deny network
  ┌──────────────┴─────────────── session 0 ────────────────────────┴─────────────────────────┐
  │  Guardian.Service (LocalSystem)                                                            │
  │  SessionMonitor · AdminPipeServer · RetentionWorker · RegistryChanges (journaled)          │
  │  later: ScreenTime · BrowserPolicy · ProcessGuard · Watchdog · WFP                         │
  └──────────────┬─────────────────────────────────────────────────────────────────────────────┘
                 │
     C:\ProgramData\Guardian\guardian.db (SQLite, WAL)  +  logs\service-*.log (Serilog)
```

| Project | Target | Role |
|---|---|---|
| `Guardian.Core` | net8.0 | Rules, schedules, session tracking, journal ordering. No Windows APIs, so it's unit-tested anywhere. |
| `Guardian.Data` | net8.0 | SQLite schema (append-only migrations, `PRAGMA user_version`) and queries. |
| `Guardian.Ipc` | net8.0 | JSON-line pipe protocol and client. |
| `Guardian.Service` | net8.0-windows | The enforcer. The only database writer. |
| `Guardian.Console` | net8.0-windows, WPF | Admin UI. `requireAdministrator` manifest + runtime admin check. |
| `Guardian.Agent` | Phase 2 | Sensor and notifications only. It **never** makes enforcement decisions. |

**Principle:** enforcement lives in the service and in OS settings that a standard user can't change.
The agent runs as him, so anything it reports is treated as untrusted, best-effort data.

## Windows mechanisms (and why)

**Session events.** The Service Control Manager tells a service about every sign-in, sign-out, lock,
unlock and fast-user-switch if it opts in (`CanHandleSessionChangeEvent`). .NET's generic host doesn't
pass these on, so `GuardianServiceLifetime` subclasses `WindowsServiceLifetime` to receive them. The
user is resolved from the session's token (`WTSQueryUserToken` → SID), which only LocalSystem may do.
At sign-out the token is already gone, so `SessionTracker` remembers who signed in. Your sessions are
logged too, which shows if someone signs in as you.

**Data folder ACL.** ProgramData normally lets every user read and create files. The installer turns
inheritance off and grants only SYSTEM and Administrators. The service re-checks this at every start,
fixes it if it has drifted, and raises an alert.

**Admin pipe.** Its ACL allows SYSTEM and Administrators and denies network logons. Under UAC, an
admin's non-elevated programs carry Administrators as "deny only", so only an elevated console can
connect. The console also checks that the pipe server is in session 0 and is the executable registered
for the Guardian service. That defeats "pipe squatting", where another process grabs the name first.
The service creates the first instance with `FirstPipeInstance` and alerts if it can't.

**Service hardening.** It runs as LocalSystem with automatic start and restart-on-failure (5 s / 5 s / 30 s).
The service permissions (SDDL) let interactive users query its status only, so only admins can stop it.
The image path is quoted (unquoted paths with spaces are a known privilege-escalation hole).

**Change journal.** Every registry change goes through `RegistryChanges`, which records the previous
value (or "didn't exist", for values and keys) before writing. `Guardian.Service.exe --revert-all`
replays it newest-first, restoring only the original value when something was changed more than once.

## Plan for later phases

**Phase 2, screen time.**
- The service ticks every second and adds elapsed time (capped at 2 s per tick) only while his session is
  connected and unlocked, measured on a monotonic clock (`Stopwatch`). Changing the clock gains nothing,
  and sleep doesn't count.
- Used time is saved per day every 30 s, so a reboot doesn't reset it.
- Day boundaries and allowed hours use the profile's fixed time zone. Standard users can't change the
  clock (only Administrators and LOCAL SERVICE hold that right), but they *can* change the time zone,
  so the installer also removes the "Change the time zone" right from Users with `LsaRemoveAccountRights`.
  That change is journaled.
- Locking uses `WTSDisconnectSession`, which drops a console session to the lock screen from the
  service; `LockWorkStation` only works from inside the session. Sign-out after the grace period uses
  `WTSLogoffSession`.
- The agent is launched into his session with `CreateProcessAsUser`. The service waits on its process
  handle, relaunches it, and locks the session after 3 failures in a minute.
- Optional native backstop: Windows logon hours (`net user … /times:`), journaled.

**Phase 3, websites (Chrome).** Policies go in `HKEY_USERS\<his SID>\Software\Policies\Google\Chrome`.
Standard users can read that key but not write to it. The service loads his hive if he isn't signed in.
- `URLBlocklist` / `URLAllowlist`
- `IncognitoModeAvailability=1`
- `BrowserGuestModeEnabled=0`, `BrowserAddPersonEnabled=0`
- `ExtensionInstallBlocklist=["*"]` (plus an allowlist)
- `AllowDeletingBrowserHistory=0`
- `ProxyMode=direct`
- `DnsOverHttpsMode=secure` + `DnsOverHttpsTemplates` = Cloudflare Families
- `ForceGoogleSafeSearch=1`, `ForceYouTubeRestrict`

Each policy will be verified on `chrome://policy`, because Chrome ignores some policies on PCs that
aren't domain-joined. On Home, unapproved browsers and any executable run from a user-writable folder
are killed on launch by the service and logged. "Allow for X minutes" is a timed rule. Blocked attempts
are caught from Chrome's "is blocked" page title.

**Phase 4, activity.**
- The agent samples the foreground window every 5 s and uses idle detection.
- The service reads a copy of Chrome's `History` SQLite file.
- Dashboard and searchable log.
- Optional screenshots, off by default.

**Phase 5, hardening.**
- Watchdog re-applies drifted policy and alerts.
- WFP filters scoped to his SID block other DNS, DNS-over-TLS (port 853) and known DoH/VPN endpoints.
- Safe-mode registration (`SafeBoot\Minimal` and `\Network`).
- New-network-interface (VPN) detection.

**Phase 6.** Email summaries and a "request more time / unblock" flow.

## Bypass list (target state)

| Bypass | Handling | Phase |
|---|---|---|
| Kill agent/tray | Detect, relaunch, lock if it keeps failing | 2 |
| Stop/disable the service | Blocked (service permissions) | 1 ✔ |
| Read or edit Guardian's data | Blocked (folder ACL, re-checked at start) | 1 ✔ |
| Change the clock | Blocked for standard users; monotonic counting | 2 |
| Change the time zone | Right removed + fixed schedule zone | 2 |
| Reboot to reset time | Used time persisted | 2 |
| Safe mode (Shift+Restart from sign-in screen) | Service registered to run in safe mode | 5 |
| Incognito, guest, new profile, extensions, clearing history | Chrome policy | 3 |
| Other or portable browsers, Tor | Killed on launch (Home has no AppLocker); logged | 3 |
| DoH/DoT/custom DNS | Forced family DoH; WFP blocks the rest; adapters need admin | 3/5 |
| Windows proxy settings | `ProxyMode=direct` | 3 |
| Web proxies / remote browsers | Cloudflare category + blocklist; can't catch them all | 3 |
| VPN apps | Installs need admin; built-in VPN profiles detected and logged | 5 |
| hosts file, HKLM, policy keys | Admin only; watchdog re-applies | 5 |
| New accounts, Guest | Admin only | n/a |
| Using your account | Not solvable in software: strong password/PIN, lock when away | n/a |
| USB boot, BIOS, Reset this PC | BIOS password + BitLocker (yours) | n/a |
