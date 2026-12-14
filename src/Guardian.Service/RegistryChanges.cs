using Guardian.Core;
using Guardian.Data;
using Guardian.Service.Native;
using Microsoft.Win32;

namespace Guardian.Service;

/// <summary>
/// The only way Guardian writes to the registry. Each change is journaled with the previous value before
/// it's made, so "Guardian.Service.exe --revert-all" (run by Uninstall.ps1) can put everything back.
/// Paths under HKEY_USERS\&lt;SID&gt; work whether or not that user is signed in (see UserHive).
/// Used from Phase 2 on; Phase 1 only ships the mechanism.
/// </summary>
public sealed class RegistryChanges(GuardianDb db, ILogger log)
{
    // One change at a time, process-wide: two callers loading and unloading the same user's hive at once
    // would unload it under each other.
    private static readonly object Gate = new();

    /// <param name="keyPath">Full path, e.g. HKEY_USERS\S-1-5-21-...\Software\Policies\Google\Chrome</param>
    public void Set(string keyPath, string name, object value, RegistryValueKind kind)
    {
        lock (Gate) SetCore(keyPath, name, value, kind);
    }

    private void SetCore(string keyPath, string name, object value, RegistryValueKind kind)
    {
        var path = RegistryPath.Parse(keyPath);
        using var hive = path.UserSid is null ? null : UserHive.Acquire(path.UserSid, log);
        using (var root = OpenRoot(path))
        {
            // Create missing keys one level at a time. Journal first: if the create then fails, reverting a
            // key that doesn't exist is a no-op, whereas a key created without a journal entry would never be removed.
            foreach (var partial in path.KeysToEnsure())
            {
                using (var existing = root.OpenSubKey(partial))
                    if (existing is not null) continue;
                db.AddJournal(JournalKinds.RegistryKey, $@"{path.Hive}\{partial}", null, false, null, null, null);
                using (var created = root.CreateSubKey(partial))
                    if (created is null) throw new IOException($@"Could not create {path.Hive}\{partial}");
            }

            using var key = root.OpenSubKey(path.SubKey, writable: true) ?? throw new IOException($"Cannot open {keyPath}");
            var newText = RegistryValueCodec.Encode(kind.ToString(), value);
            var prev = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            var prevKind = prev is null ? (RegistryValueKind?)null : key.GetValueKind(name);
            if (prev is not null && prevKind == kind && RegistryValueCodec.Encode(kind.ToString(), prev) == newText)
                return;

            // Only the first change to a value records the true original; later ones would record Guardian's own value.
            var alreadyJournaled = db.GetJournal().Any(e => e.RevertedUtc is null && e.Kind == JournalKinds.RegistryValue
                && e.Target.Equals(keyPath, StringComparison.OrdinalIgnoreCase)
                && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
            if (!alreadyJournaled)
                db.AddJournal(JournalKinds.RegistryValue, keyPath, name, prev is not null, prevKind?.ToString(),
                    prev is null ? null : RegistryValueCodec.Encode(prevKind!.Value.ToString(), prev), newText);

            key.SetValue(name, value, kind);
            log.LogInformation("Registry set {Key}\\{Name} = {Value}", keyPath, name, newText);
        }
    }

    /// <summary>
    /// Undo every journaled change, newest first. Returns the number of failures. A failed entry stays
    /// unreverted in the journal, so running this again retries it.
    /// </summary>
    public int RevertAll()
    {
        var failures = 0;
        foreach (var e in ChangeJournal.RevertPlan(db.GetJournal()))
        {
            try
            {
                lock (Gate) Revert(e);
                db.MarkReverted(e);
                log.LogInformation("Reverted {Kind} {Target} {Name}", e.Kind, e.Target, e.Name);
            }
            catch (Exception ex)
            {
                failures++;
                log.LogError(ex, "Could not revert {Kind} {Target} {Name}", e.Kind, e.Target, e.Name);
            }
        }
        return failures;
    }

    private void Revert(JournalEntry e)
    {
        var path = RegistryPath.Parse(e.Target);
        // Load the user's hive if they're signed out. If it can't be loaded this throws, so the entry
        // is not wrongly marked as reverted. If the account itself is gone there is nothing left to undo.
        UserHive? hive = null;
        if (path.UserSid is not null)
        {
            try { hive = UserHive.Acquire(path.UserSid, log); }
            catch (HiveGoneException ex)
            {
                log.LogWarning("Nothing to revert for {Target}\\{Name}: {Reason}", e.Target, e.Name, ex.Message);
                return;
            }
        }
        using var _ = hive;
        using var root = OpenRoot(path);
        switch (e.Kind)
        {
            case JournalKinds.RegistryValue:
            {
                using var key = root.OpenSubKey(path.SubKey, writable: true);
                if (key is null) return; // hive is present and the key really is gone
                if (e.PreviousExisted && e.PreviousType is { } t && e.PreviousValue is { } v)
                    key.SetValue(e.Name ?? "", RegistryValueCodec.Decode(t, v), Enum.Parse<RegistryValueKind>(t));
                else
                    key.DeleteValue(e.Name ?? "", throwOnMissingValue: false);
                break;
            }
            case JournalKinds.RegistryKey:
            {
                bool empty;
                using (var key = root.OpenSubKey(path.SubKey))
                {
                    if (key is null) return;
                    empty = key.ValueCount == 0 && key.SubKeyCount == 0;
                }
                if (empty) root.DeleteSubKey(path.SubKey, throwOnMissingSubKey: false);
                break; // not empty: someone else put things there, leave it
            }
            default:
                throw new NotSupportedException($"Don't know how to revert '{e.Kind}'.");
        }
    }

    private static RegistryKey OpenRoot(RegistryPath p) => RegistryKey.OpenBaseKey(
        p.Hive == "HKEY_USERS" ? RegistryHive.Users : RegistryHive.LocalMachine, RegistryView.Registry64);
}
