using System.Text.RegularExpressions;

namespace Guardian.Core;

/// <summary>
/// A parsed full registry path such as HKEY_USERS\S-1-5-21-...\Software\Policies\Google\Chrome.
/// Paths under HKEY_USERS\&lt;SID&gt; belong to one user's hive (their NTUSER.DAT), which Windows only
/// keeps loaded while that user is signed in, so callers must load it first when it isn't.
/// </summary>
public sealed record RegistryPath(string Hive, string SubKey, string? UserSid)
{
    private static readonly Regex Sid = new(@"^S-1-5-21(-\d+)+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Path inside the user's hive (without the SID), or the full subkey for HKLM.</summary>
    public string SubKeyInHive => UserSid is null ? SubKey
        : SubKey.Length == UserSid.Length ? "" : SubKey[(UserSid.Length + 1)..];

    public static RegistryPath Parse(string path)
    {
        var i = path.IndexOf('\\');
        if (i <= 0 || i == path.Length - 1) throw new ArgumentException($"Not a full registry path: {path}");
        var hive = path[..i].ToUpperInvariant() switch
        {
            "HKEY_LOCAL_MACHINE" or "HKLM" => "HKEY_LOCAL_MACHINE",
            "HKEY_USERS" or "HKU" => "HKEY_USERS",
            _ => throw new ArgumentException($"Guardian only writes HKLM or HKEY_USERS, not {path[..i]}"),
        };
        var sub = path[(i + 1)..].Trim('\\');
        string? sid = null;
        if (hive == "HKEY_USERS")
        {
            var first = sub.Split('\\')[0];
            if (!Sid.IsMatch(first))
                throw new ArgumentException($"HKEY_USERS paths must start with a user SID: {path}");
            sid = first;
        }
        return new RegistryPath(hive, sub, sid);
    }

    /// <summary>
    /// Intermediate keys to create, shallowest first. Never includes the hive root or, for HKEY_USERS,
    /// the SID key itself (that is the loaded hive, which only Windows can create).
    /// </summary>
    public IReadOnlyList<string> KeysToEnsure()
    {
        var parts = SubKey.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var start = UserSid is null ? 1 : 2;
        var list = new List<string>();
        for (var n = start; n <= parts.Length; n++) list.Add(string.Join('\\', parts.Take(n)));
        return list;
    }
}
