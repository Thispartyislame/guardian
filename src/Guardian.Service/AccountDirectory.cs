using System.Security.Principal;
using Guardian.Core;
using Guardian.Data;
using Guardian.Service.Native;
using Microsoft.Win32;

namespace Guardian.Service;

/// <summary>
/// Lists the user accounts on this PC. We read the profile list (HKLM\...\ProfileList), which has one entry
/// per account that has signed in at least once, including Microsoft accounts, so no email address is
/// needed: you just pick the account. A brand-new account only appears after its first sign-in.
/// </summary>
public sealed class AccountDirectory(GuardianDb db, ILogger<AccountDirectory> log)
{
    private const string ProfileListKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";

    public IReadOnlyList<LocalAccount> List()
    {
        HashSet<string> admins;
        try { admins = NetApi.AdministratorMemberSids(); }
        catch (Exception ex)
        {
            log.LogError(ex, "Could not read Administrators group; treating every account as admin (fail safe)");
            admins = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "*" };
        }

        var managed = db.GetManagedUsers().Select(m => m.Sid).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<LocalAccount>();
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var list = hklm.OpenSubKey(ProfileListKey);
        foreach (var sid in list?.GetSubKeyNames() ?? Array.Empty<string>())
        {
            if (!sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) || sid.EndsWith(".bak")) continue;
            using var key = list!.OpenSubKey(sid);
            var path = key?.GetValue("ProfileImagePath") as string;
            result.Add(new LocalAccount(sid, NameOf(sid, path), path,
                admins.Contains("*") || admins.Contains(sid), managed.Contains(sid)));
        }
        return result.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string NameOf(string sid, string? profilePath)
    {
        try { return new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value; }
        catch (Exception) { return profilePath is null ? sid : Path.GetFileName(profilePath); }
    }
}
