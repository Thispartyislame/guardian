using System.Runtime.InteropServices;
using System.Security.Principal;
using Guardian.Core;

namespace Guardian.Service.Native;

/// <summary>
/// Windows Terminal Services API. Every interactive sign-in on Windows (including the normal console one)
/// is a "session" with a number. Services live in session 0, which has no desktop; users get 1, 2, ...
/// </summary>
internal static class Wts
{
    public enum ConnectState { Active, Connected, ConnectQuery, Shadow, Disconnected, Idle, Listen, Reset, Down, Init }

    public sealed record SessionEntry(int SessionId, string StationName, ConnectState State);

    [StructLayout(LayoutKind.Sequential)]
    private struct WTS_SESSION_INFO
    {
        public int SessionId;
        public IntPtr pWinStationName;
        public ConnectState State;
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(int sessionId, out IntPtr token);

    [DllImport("wtsapi32.dll", SetLastError = true, EntryPoint = "WTSEnumerateSessionsW")]
    private static extern bool WTSEnumerateSessions(IntPtr server, int reserved, int version, out IntPtr info, out int count);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    public static IReadOnlyList<SessionEntry> EnumerateSessions()
    {
        if (!WTSEnumerateSessions(IntPtr.Zero, 0, 1, out var buffer, out var count))
            throw new System.ComponentModel.Win32Exception();
        try
        {
            var list = new List<SessionEntry>(count);
            var size = Marshal.SizeOf<WTS_SESSION_INFO>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WTS_SESSION_INFO>(buffer + i * size);
                list.Add(new SessionEntry(info.SessionId, Marshal.PtrToStringUni(info.pWinStationName) ?? "", info.State));
            }
            return list;
        }
        finally { WTSFreeMemory(buffer); }
    }

    /// <summary>
    /// Who is signed in to a session. Uses the session's user token (only LocalSystem may ask for it),
    /// which gives the SID directly; that works the same for local and Microsoft accounts.
    /// Returns null for sessions with nobody signed in.
    /// </summary>
    public static UserRef? GetSessionUser(int sessionId)
    {
        if (!WTSQueryUserToken(sessionId, out var token)) return null;
        try
        {
            using var identity = new WindowsIdentity(token);
            if (identity.User is not { } sid) return null;
            // The SID is what matters (managed accounts are keyed by it); the name is only for display,
            // and looking it up can fail, e.g. for a Microsoft account while offline.
            string name;
            try { name = identity.Name; }
            catch (Exception) { name = sid.Value; }
            return new UserRef(sid.Value, name);
        }
        finally { CloseHandle(token); }
    }
}
