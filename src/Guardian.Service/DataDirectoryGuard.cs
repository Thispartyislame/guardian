using System.Security.AccessControl;
using System.Security.Principal;

namespace Guardian.Service;

/// <summary>
/// Keeps C:\ProgramData\Guardian readable and writable by SYSTEM and Administrators only.
/// By default ProgramData lets every user read files and create new ones, which would let a standard user
/// read the logs or plant files; so we turn off inheritance and set an explicit two-entry ACL.
/// </summary>
internal static class DataDirectoryGuard
{
    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    /// <returns>null if the ACL was already right, otherwise a description of what was fixed.</returns>
    public static string? EnsureSecure(string path)
    {
        var dir = Directory.CreateDirectory(path);
        var current = dir.GetAccessControl(AccessControlSections.Access);
        var problem = Describe(current);
        if (problem is null) return null;

        var secure = new DirectorySecurity();
        secure.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[] { System, Admins })
            secure.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
                AccessControlType.Allow));
        dir.SetAccessControl(secure);
        return problem;
    }

    private static string? Describe(DirectorySecurity sec)
    {
        if (!sec.AreAccessRulesProtected) return "inheritance from ProgramData was on";
        var rules = sec.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
        var extra = rules.Where(r => r.AccessControlType == AccessControlType.Allow
                                     && !r.IdentityReference.Equals(System) && !r.IdentityReference.Equals(Admins))
                         .Select(r => r.IdentityReference.Value).Distinct().ToList();
        if (extra.Count > 0) return "unexpected access for " + string.Join(", ", extra);
        foreach (var sid in new[] { System, Admins })
            if (!rules.Any(r => r.IdentityReference.Equals(sid) && r.AccessControlType == AccessControlType.Allow
                                && r.FileSystemRights.HasFlag(FileSystemRights.FullControl)))
                return $"{sid.Value} was missing full control";
        return null;
    }
}
