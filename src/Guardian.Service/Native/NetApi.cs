using System.Runtime.InteropServices;
using System.Security.Principal;

namespace Guardian.Service.Native;

internal static class NetApi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LOCALGROUP_MEMBERS_INFO_0 { public IntPtr Sid; }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetLocalGroupGetMembers(string? server, string group, int level, out IntPtr buffer,
        int prefMaxLen, out int entriesRead, out int totalEntries, ref IntPtr resumeHandle);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);

    /// <summary>
    /// SIDs that are direct members of the local Administrators group. The group's name depends on the
    /// Windows display language, so we look it up from its fixed SID (S-1-5-32-544) first.
    /// </summary>
    public static HashSet<string> AdministratorMemberSids()
    {
        var groupName = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)
            .Translate(typeof(NTAccount)).Value.Split('\\').Last();
        var resume = IntPtr.Zero;
        var rc = NetLocalGroupGetMembers(null, groupName, 0, out var buffer, -1, out var read, out _, ref resume);
        if (rc != 0) throw new System.ComponentModel.Win32Exception(rc);
        try
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var size = Marshal.SizeOf<LOCALGROUP_MEMBERS_INFO_0>();
            for (var i = 0; i < read; i++)
            {
                var info = Marshal.PtrToStructure<LOCALGROUP_MEMBERS_INFO_0>(buffer + i * size);
                result.Add(new SecurityIdentifier(info.Sid).Value);
            }
            return result;
        }
        finally { NetApiBufferFree(buffer); }
    }
}
