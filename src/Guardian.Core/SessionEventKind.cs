namespace Guardian.Core;

/// <summary>Things that happen to a Windows session, plus a few service lifecycle markers.</summary>
public enum SessionEventKind
{
    Logon,
    Logoff,
    Lock,
    Unlock,
    ConsoleConnect,
    ConsoleDisconnect,
    RemoteConnect,
    RemoteDisconnect,
    /// <summary>Session already existed when the service started (e.g. after a service restart).</summary>
    Present,
    ServiceStart,
    ServiceStop,
    SystemShutdown,
}

/// <summary>A user identified by SID (stable) and a display name (can change, e.g. Microsoft account renames).</summary>
public sealed record UserRef(string Sid, string Name);

public sealed record SessionEvent(
    DateTimeOffset AtUtc,
    SessionEventKind Kind,
    int? SessionId,
    UserRef? User,
    bool Managed);
