using System.ServiceProcess;
using Guardian.Core;
using Guardian.Data;
using Guardian.Service.Native;

namespace Guardian.Service;

/// <summary>
/// Records sign-in, sign-out, lock and unlock for every account (yours too, which helps spot someone using
/// your account), and keeps the live session picture that later phases use for screen time.
/// Notifications come from the Service Control Manager (see GuardianServiceLifetime).
/// </summary>
public sealed class SessionMonitor(GuardianDb db, SessionTracker tracker, ILogger<SessionMonitor> log) : IHostedService
{
    public Task StartAsync(CancellationToken ct)
    {
        Record(SessionEventKind.ServiceStart, null, null);
        IReadOnlyList<Wts.SessionEntry> sessions;
        try { sessions = Wts.EnumerateSessions(); }
        catch (Exception ex) { log.LogError(ex, "Could not enumerate existing sessions"); return Task.CompletedTask; }

        foreach (var s in sessions)
        {
            if (s.SessionId == 0) continue; // services
            // One unreadable session must not stop us recording the others.
            var user = SafeUser(s.SessionId);
            if (user is null) continue; // sign-in screen, RDP listener...
            Record(SessionEventKind.Present, s.SessionId, user);
            if (s.State == Wts.ConnectState.Disconnected)
                tracker.Apply(SessionEventKind.ConsoleDisconnect, s.SessionId, user, DateTimeOffset.UtcNow);
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        Record(SessionEventKind.ServiceStop, null, null);
        return Task.CompletedTask;
    }

    public void OnSessionChange(SessionChangeReason reason, int sessionId)
    {
        SessionEventKind? kind = reason switch
        {
            SessionChangeReason.SessionLogon => SessionEventKind.Logon,
            SessionChangeReason.SessionLogoff => SessionEventKind.Logoff,
            SessionChangeReason.SessionLock => SessionEventKind.Lock,
            SessionChangeReason.SessionUnlock => SessionEventKind.Unlock,
            SessionChangeReason.ConsoleConnect => SessionEventKind.ConsoleConnect,
            SessionChangeReason.ConsoleDisconnect => SessionEventKind.ConsoleDisconnect,
            SessionChangeReason.RemoteConnect => SessionEventKind.RemoteConnect,
            SessionChangeReason.RemoteDisconnect => SessionEventKind.RemoteDisconnect,
            _ => null,
        };
        if (kind is null) return;
        // At logoff the token is already gone; the tracker remembers who it was.
        var user = kind == SessionEventKind.Logoff ? null : SafeUser(sessionId);
        Record(kind.Value, sessionId, user);
    }

    public void OnShutdown() => Record(SessionEventKind.SystemShutdown, null, null);

    private UserRef? SafeUser(int sessionId)
    {
        try { return Wts.GetSessionUser(sessionId); }
        catch (Exception ex) { log.LogWarning(ex, "Could not resolve user of session {Session}", sessionId); return null; }
    }

    private void Record(SessionEventKind kind, int? sessionId, UserRef? user)
    {
        try
        {
            var now = DateTimeOffset.UtcNow;
            var resolved = sessionId is { } id ? tracker.Apply(kind, id, user, now) : user;
            var managed = resolved is not null && db.IsManaged(resolved.Sid);
            db.AddSessionEvent(new SessionEvent(now, kind, sessionId, resolved, managed));
            log.LogInformation("Session event {Kind} session={Session} user={User} managed={Managed}",
                kind, sessionId, resolved?.Name, managed);
        }
        catch (Exception ex) { log.LogError(ex, "Failed to record session event {Kind}", kind); }
    }
}
