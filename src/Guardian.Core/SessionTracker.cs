namespace Guardian.Core;

/// <summary>State of one Windows session as the service understands it.</summary>
public sealed class TrackedSession
{
    public required int SessionId { get; init; }
    public UserRef? User { get; set; }
    public DateTimeOffset SinceUtc { get; set; }
    public bool IsLocked { get; set; }
    public bool IsConnected { get; set; } = true;
}

/// <summary>
/// Turns raw session notifications into a consistent picture. Windows does not always tell us who a
/// session belongs to (for example at logoff the user token is already gone), so the tracker remembers
/// the user from the logon and fills it in on later events.
/// </summary>
public sealed class SessionTracker
{
    private readonly Dictionary<int, TrackedSession> _sessions = new();
    private readonly object _gate = new();

    public IReadOnlyList<TrackedSession> Snapshot()
    {
        lock (_gate)
            return _sessions.Values.OrderBy(s => s.SessionId).Select(Clone).ToList();
    }

    public UserRef? UserOf(int sessionId)
    {
        lock (_gate)
            return _sessions.TryGetValue(sessionId, out var s) ? s.User : null;
    }

    /// <summary>Applies an event and returns the user it belongs to (possibly resolved from earlier events).</summary>
    public UserRef? Apply(SessionEventKind kind, int sessionId, UserRef? user, DateTimeOffset atUtc)
    {
        lock (_gate)
        {
            _sessions.TryGetValue(sessionId, out var s);

            if (kind == SessionEventKind.Logoff)
            {
                _sessions.Remove(sessionId);
                return user ?? s?.User;
            }

            if (s is null)
            {
                s = new TrackedSession { SessionId = sessionId, SinceUtc = atUtc };
                _sessions[sessionId] = s;
            }

            // A fresh logon in a reused session id replaces whoever we thought was there.
            if (kind == SessionEventKind.Logon)
            {
                s.SinceUtc = atUtc;
                s.IsLocked = false;
                s.IsConnected = true;
                s.User = user;
            }
            else if (user is not null)
            {
                s.User = user;
            }

            switch (kind)
            {
                case SessionEventKind.Lock: s.IsLocked = true; break;
                case SessionEventKind.Unlock: s.IsLocked = false; break;
                case SessionEventKind.ConsoleConnect:
                case SessionEventKind.RemoteConnect: s.IsConnected = true; break;
                case SessionEventKind.ConsoleDisconnect:
                case SessionEventKind.RemoteDisconnect: s.IsConnected = false; break;
            }
            return s.User;
        }
    }

    private static TrackedSession Clone(TrackedSession s) => new()
    {
        SessionId = s.SessionId, User = s.User, SinceUtc = s.SinceUtc,
        IsLocked = s.IsLocked, IsConnected = s.IsConnected,
    };
}
