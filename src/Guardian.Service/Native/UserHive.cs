using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Guardian.Service.Native;

/// <summary>
/// Makes a user's registry hive available at HKEY_USERS\&lt;SID&gt; for the duration of a change.
/// Windows only keeps a user's hive (C:\Users\name\NTUSER.DAT) loaded while they're signed in. To change or
/// revert their policies while they're signed out we load the file ourselves (RegLoadKey, which needs the
/// Backup and Restore privileges that SYSTEM and elevated admins hold) and unload it straight after, so
/// it isn't locked when they next sign in.
/// </summary>
internal sealed class UserHive : IDisposable
{
    private static readonly IntPtr HKEY_USERS = new(unchecked((int)0x80000003));
    private readonly string _sid;
    private readonly ILogger _log;
    private bool _loaded;

    private UserHive(string sid, bool loaded, ILogger log) { _sid = sid; _loaded = loaded; _log = log; }

    /// <summary>Throws if the hive is neither loaded nor loadable, so callers never mistake "not loaded" for "absent".</summary>
    public static UserHive Acquire(string sid, ILogger log)
    {
        using (var hku = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64))
        using (var existing = hku.OpenSubKey(sid))
            if (existing is not null) return new UserHive(sid, false, log);

        string? profile;
        using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        using (var key = hklm.OpenSubKey($@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid}"))
            profile = key?.GetValue("ProfileImagePath") as string;
        if (string.IsNullOrEmpty(profile))
            throw new HiveGoneException($"No profile is registered for {sid} (the account was probably removed).");
        var file = Path.Combine(Environment.ExpandEnvironmentVariables(profile), "NTUSER.DAT");
        if (!File.Exists(file)) throw new HiveGoneException($"The registry hive for {sid} ({file}) no longer exists.");

        Privileges.Enable("SeBackupPrivilege", "SeRestorePrivilege");
        var rc = RegLoadKey(HKEY_USERS, sid, file);
        if (rc != 0) throw new Win32Exception(rc, $"Could not load the registry hive of {sid} from {file}");
        log.LogInformation("Loaded registry hive of {Sid}", sid);
        return new UserHive(sid, true, log);
    }

    public void Dispose()
    {
        if (!_loaded) return;
        // RegUnLoadKey fails while any handle into the hive is open; callers dispose theirs first,
        // but give finalizable handles a chance too before giving up.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var rc = RegUnLoadKey(HKEY_USERS, _sid);
            if (rc == 0) { _loaded = false; _log.LogInformation("Unloaded registry hive of {Sid}", _sid); return; }
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Thread.Sleep(200);
        }
        _log.LogError("Could not unload the registry hive of {Sid}; the user may get a temporary profile until the PC restarts", _sid);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegLoadKeyW")]
    private static extern int RegLoadKey(IntPtr hKey, string subKey, string file);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegUnLoadKeyW")]
    private static extern int RegUnLoadKey(IntPtr hKey, string subKey);
}

/// <summary>The user's profile (and with it their registry hive) no longer exists, e.g. the account was removed.</summary>
internal sealed class HiveGoneException(string message) : IOException(message);

/// <summary>Turns on privileges the process token holds but has disabled by default.</summary>
internal static class Privileges
{
    private const uint TOKEN_ADJUST_PRIVILEGES = 0x20, TOKEN_QUERY = 0x8, SE_PRIVILEGE_ENABLED = 0x2;
    private const int ERROR_NOT_ALL_ASSIGNED = 1300;

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID { public uint Low; public int High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES { public int Count; public LUID Luid; public uint Attributes; }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "LookupPrivilegeValueW")]
    private static extern bool LookupPrivilegeValue(string? system, string name, out LUID luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES state,
        int bufferLength, IntPtr previous, IntPtr returnLength);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    public static void Enable(params string[] names)
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out var token))
            throw new Win32Exception();
        try
        {
            foreach (var name in names)
            {
                if (!LookupPrivilegeValue(null, name, out var luid)) throw new Win32Exception();
                var tp = new TOKEN_PRIVILEGES { Count = 1, Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };
                // AdjustTokenPrivileges "succeeds" even when the token doesn't hold the privilege; the real
                // answer is in GetLastError.
                if (!AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)
                    || Marshal.GetLastWin32Error() == ERROR_NOT_ALL_ASSIGNED)
                    throw new Win32Exception(ERROR_NOT_ALL_ASSIGNED, $"This process doesn't hold {name} (run elevated or as the service).");
            }
        }
        finally { CloseHandle(token); }
    }
}
