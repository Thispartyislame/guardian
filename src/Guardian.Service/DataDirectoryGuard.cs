using System.Security.AccessControl;
using System.Security.Principal;

namespace Guardian.Service;

/// <summary>
/// Keeps C:\ProgramData\Guardian private to SYSTEM and Administrators.
/// ProgramData normally lets every user read files and create new folders, and whoever creates a folder
/// owns it. The owner of anything can always change its permissions, whatever they currently say. So
/// besides the ACL we check:
///  - the owner of the folder and everything in it (must be SYSTEM, Administrators or an admin account);
///  - links (junctions/symlinks), which a user could have planted before install to redirect where the
///    service writes as SYSTEM. Guardian never creates links, so any link found is removed.
/// Runs at every service start; Install.ps1 does the same checks before first use.
/// </summary>
internal static class DataDirectoryGuard
{
    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    /// <param name="adminMembers">SIDs in the local Administrators group (an admin's own SID may own install logs).</param>
    /// <returns>What was wrong and has been fixed; empty if everything was already right.</returns>
    public static IReadOnlyList<string> EnsureSecure(string path, ISet<string> adminMembers)
    {
        var problems = new List<string>();

        if (IsLink(path))
        {
            Directory.Delete(path); // removes the link itself, not what it points to
            problems.Add($"{path} was a link; removed and recreated");
        }
        var dir = Directory.CreateDirectory(path);

        var current = dir.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        if (DescribeRoot(current) is { } rootProblem)
        {
            var secure = new DirectorySecurity();
            secure.SetOwner(Admins);
            secure.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (var sid in new[] { System, Admins })
                secure.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
                    AccessControlType.Allow));
            dir.SetAccessControl(secure);
            problems.Add(rootProblem);
        }

        // Walk the contents without following links.
        var pending = new Stack<DirectoryInfo>();
        pending.Push(dir);
        while (pending.Count > 0)
        {
            foreach (var entry in pending.Pop().EnumerateFileSystemInfos())
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    if (entry is DirectoryInfo d) d.Delete(); else entry.Delete();
                    problems.Add($"removed link {entry.FullName}");
                    continue;
                }
                if (FixChild(entry, adminMembers) is { } childProblem) problems.Add(childProblem);
                if (entry is DirectoryInfo sub) pending.Push(sub);
            }
        }
        return problems;
    }

    private static bool IsLink(string path)
    {
        var info = new DirectoryInfo(path);
        return info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    private static string? DescribeRoot(DirectorySecurity sec)
    {
        var owner = sec.GetOwner(typeof(SecurityIdentifier));
        if (owner is null || !(owner.Equals(System) || owner.Equals(Admins)))
            return $"the folder was owned by {owner?.Value ?? "nobody"}";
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

    /// <summary>A file or folder inside must be admin-owned and only inherit the folder's permissions.</summary>
    private static string? FixChild(FileSystemInfo entry, ISet<string> adminMembers)
    {
        FileSystemSecurity sec = entry is DirectoryInfo d
            ? d.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner)
            : ((FileInfo)entry).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);

        var owner = sec.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        var ownerOk = owner is not null && (owner.Equals(System) || owner.Equals(Admins) || adminMembers.Contains(owner.Value));
        var explicitOthers = sec.GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Any(r => r.AccessControlType == AccessControlType.Allow
                      && !r.IdentityReference.Equals(System) && !r.IdentityReference.Equals(Admins));
        if (ownerOk && !sec.AreAccessRulesProtected && !explicitOthers) return null;

        // Admin owner, no explicit entries, inherit everything from the folder.
        FileSystemSecurity fixedSec = entry is DirectoryInfo ? new DirectorySecurity() : new FileSecurity();
        fixedSec.SetOwner(Admins);
        fixedSec.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
        if (entry is DirectoryInfo dir) dir.SetAccessControl((DirectorySecurity)fixedSec);
        else ((FileInfo)entry).SetAccessControl((FileSecurity)fixedSec);
        return $"{entry.FullName} had owner {owner?.Value ?? "none"} or its own permissions; reset";
    }
}
