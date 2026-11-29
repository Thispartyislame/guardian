namespace Guardian.Core;

/// <summary>
/// Every system change Guardian makes (a registry value, a privilege, a firewall filter...) is written to
/// the journal first, together with what was there before. Uninstall replays the journal newest-first so
/// the PC ends up as it was. "Kind" tells the reverter which handler to use.
/// </summary>
public sealed record JournalEntry(
    long Id,
    DateTimeOffset AppliedUtc,
    string Kind,
    string Target,
    string? Name,
    bool PreviousExisted,
    string? PreviousType,
    string? PreviousValue,
    string? NewValue,
    DateTimeOffset? RevertedUtc);

public static class JournalKinds
{
    /// <summary>Target = full registry key path (e.g. HKEY_USERS\S-1-5-21-...\Software\Policies\Google\Chrome), Name = value name.</summary>
    public const string RegistryValue = "registry-value";

    /// <summary>A registry key Guardian created. Target = full key path. Reverted by deleting it if it is empty.</summary>
    public const string RegistryKey = "registry-key";
}

public static class ChangeJournal
{
    /// <summary>
    /// Order in which to undo entries: newest first, skipping ones already reverted. If the same value was
    /// changed several times, only the oldest entry holds the true original, so only that one is restored.
    /// </summary>
    public static IReadOnlyList<JournalEntry> RevertPlan(IEnumerable<JournalEntry> entries)
    {
        var pending = entries.Where(e => e.RevertedUtc is null).ToList();
        var originals = pending
            .GroupBy(e => (e.Kind, Target: e.Target.ToUpperInvariant(), Name: e.Name?.ToUpperInvariant()))
            .Select(g => g.OrderBy(e => e.Id).First());
        return originals.OrderByDescending(e => e.Id).ToList();
    }
}
