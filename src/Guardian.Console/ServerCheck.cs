using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Guardian.Core;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Guardian.AdminConsole;

/// <summary>
/// Makes sure the process at the other end of the admin pipe is really the Guardian service, not a
/// look-alike someone started to capture console commands ("pipe squatting"). The real service runs in
/// session 0 from the path registered with the Service Control Manager (under Program Files, which
/// standard users can't write to).
/// </summary>
internal static class ServerCheck
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private const uint ProcessQueryLimitedInformation = 0x1000;

    public static void Verify(NamedPipeClientStream pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid)) throw new Win32Exception();
        if (!ProcessIdToSessionId(pid, out var session)) throw new Win32Exception();
        if (session != 0)
            throw new UnauthorizedAccessException($"The admin pipe is served by process {pid} in session {session}, not by the Guardian service. Possible tampering.");

        var expected = RegisteredServicePath();
        if (expected is null) return; // dev mode: service not installed
        var actual = ImagePath(pid);
        if (!string.Equals(Path.GetFullPath(actual), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException($"The admin pipe is served by {actual}, not {expected}. Possible tampering.");
    }

    private static string? RegisteredServicePath()
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{GuardianPaths.ServiceName}");
        var raw = key?.GetValue("ImagePath") as string;
        if (string.IsNullOrWhiteSpace(raw)) return null;
        raw = Environment.ExpandEnvironmentVariables(raw.Trim());
        if (raw.StartsWith('"')) return raw[1..raw.IndexOf('"', 1)];
        var exe = raw.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe < 0 ? raw : raw[..(exe + 4)];
    }

    private static string ImagePath(uint pid)
    {
        var h = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (h == IntPtr.Zero) throw new Win32Exception();
        try
        {
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            if (!QueryFullProcessImageName(h, 0, sb, ref size)) throw new Win32Exception();
            return sb.ToString(0, size);
        }
        finally { CloseHandle(h); }
    }
}
