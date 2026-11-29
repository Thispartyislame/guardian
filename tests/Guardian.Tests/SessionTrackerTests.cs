using Guardian.Core;

namespace Guardian.Tests;

public class SessionTrackerTests
{
    private static readonly UserRef Kid = new("S-1-5-21-1-2-3-1001", "PC\\kid");
    private static readonly UserRef Parent = new("S-1-5-21-1-2-3-500", "PC\\parent");
    private static readonly DateTimeOffset T0 = new(2026, 11, 29, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Logon_lock_unlock_tracks_state()
    {
        var t = new SessionTracker();
        t.Apply(SessionEventKind.Logon, 2, Kid, T0);
        Assert.False(t.Snapshot().Single().IsLocked);

        t.Apply(SessionEventKind.Lock, 2, Kid, T0.AddMinutes(5));
        Assert.True(t.Snapshot().Single().IsLocked);

        t.Apply(SessionEventKind.Unlock, 2, Kid, T0.AddMinutes(9));
        var s = t.Snapshot().Single();
        Assert.False(s.IsLocked);
        Assert.Equal(T0, s.SinceUtc);
    }

    [Fact]
    public void Logoff_without_token_resolves_user_from_logon_and_removes_session()
    {
        var t = new SessionTracker();
        t.Apply(SessionEventKind.Logon, 3, Kid, T0);
        var who = t.Apply(SessionEventKind.Logoff, 3, null, T0.AddHours(1));
        Assert.Equal(Kid, who);
        Assert.Empty(t.Snapshot());
    }

    [Fact]
    public void Lock_without_user_keeps_known_user()
    {
        var t = new SessionTracker();
        t.Apply(SessionEventKind.Logon, 2, Kid, T0);
        Assert.Equal(Kid, t.Apply(SessionEventKind.Lock, 2, null, T0.AddMinutes(1)));
    }

    [Fact]
    public void New_logon_in_reused_session_id_replaces_user_and_state()
    {
        var t = new SessionTracker();
        t.Apply(SessionEventKind.Logon, 2, Kid, T0);
        t.Apply(SessionEventKind.Lock, 2, Kid, T0.AddMinutes(1));
        t.Apply(SessionEventKind.Logon, 2, Parent, T0.AddMinutes(2));
        var s = t.Snapshot().Single();
        Assert.Equal(Parent, s.User);
        Assert.False(s.IsLocked);
        Assert.Equal(T0.AddMinutes(2), s.SinceUtc);
    }

    [Fact]
    public void Fast_user_switching_keeps_two_sessions_and_tracks_connection()
    {
        var t = new SessionTracker();
        t.Apply(SessionEventKind.Logon, 1, Parent, T0);
        t.Apply(SessionEventKind.ConsoleDisconnect, 1, Parent, T0.AddMinutes(1));
        t.Apply(SessionEventKind.Logon, 2, Kid, T0.AddMinutes(1));
        var all = t.Snapshot();
        Assert.Equal(2, all.Count);
        Assert.False(all.Single(s => s.SessionId == 1).IsConnected);
        Assert.True(all.Single(s => s.SessionId == 2).IsConnected);
        Assert.Equal(Kid, t.UserOf(2));
    }

    [Fact]
    public void Logoff_of_unknown_session_returns_null()
    {
        var t = new SessionTracker();
        Assert.Null(t.Apply(SessionEventKind.Logoff, 9, null, T0));
    }

    [Fact]
    public void Snapshot_is_a_copy()
    {
        var t = new SessionTracker();
        t.Apply(SessionEventKind.Logon, 2, Kid, T0);
        t.Snapshot().Single().IsLocked = true;
        Assert.False(t.Snapshot().Single().IsLocked);
    }
}
