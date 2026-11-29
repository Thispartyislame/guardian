namespace Guardian.Core;

/// <summary>A local account as seen on this PC.</summary>
public sealed record LocalAccount(string Sid, string Name, string? ProfilePath, bool IsAdministrator, bool IsManaged);

public static class AccountRules
{
    /// <summary>
    /// Only ordinary local or Microsoft-account users (SIDs starting S-1-5-21-) that are not administrators
    /// can be managed. This is the guard that stops you from accidentally locking yourself out.
    /// </summary>
    public static string? WhyCannotManage(LocalAccount a)
    {
        if (!a.Sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase))
            return "Only normal user accounts can be managed.";
        if (a.IsAdministrator)
            return "This account is an administrator. Managed accounts must be standard users, or they could just turn Guardian off.";
        return null;
    }
}
