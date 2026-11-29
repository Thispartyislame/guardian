using Guardian.Core;
using Guardian.Data;
using Microsoft.Win32;

namespace Guardian.Service;

/// <summary>
/// The only way Guardian writes to the registry. Each change is journaled with the previous value before
/// it's made, so "Guardian.Service.exe --revert-all" (run by Uninstall.ps1) can put everything back.
/// Used from Phase 2 on; Phase 1 only ships the mechanism.
/// </summary>
public sealed class RegistryChanges(GuardianDb db, ILogger log)
{
    /// <param name="keyPath">Full path, e.g. HKEY_USERS\S-1-5-21-...\Software\Policies\Google\Chrome</param>
    public void Set(string keyPath, string name, object value, RegistryValueKind kind)
    {
        var (root, sub) = Split(keyPath);
        using var _ = root;
        EnsureKey(root, sub, keyPath);
        using var key = root.OpenSubKey(sub, writable: true) ?? throw new IOException($"Cannot open {keyPath}");

        var newText = RegistryValueCodec.Encode(kind.ToString(), value);
        var prev = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        var prevKind = prev is null ? (RegistryValueKind?)null : key.GetValueKind(name);
        if (prev is not null && prevKind == kind && RegistryValueCodec.Encode(kind.ToString(), prev) == newText)
            return;

        var alreadyJournaled = db.GetJournal().Any(e => e.RevertedUtc is null && e.Kind == JournalKinds.RegistryValue
            && e.Target.Equals(keyPath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
        if (!alreadyJournaled)
            db.AddJournal(JournalKinds.RegistryValue, keyPath, name, prev is not null, prevKind?.ToString(),
                prev is null ? null : RegistryValueCodec.Encode(prevKind!.Value.ToString(), prev), newText);

        key.SetValue(name, value, kind);
        log.LogInformation("Registry set {Key}\\{Name} = {Value}", keyPath, name, newText);
    }

    /// <summary>Creates missing keys one level at a time, journaling each one we create.</summary>
    private void EnsureKey(RegistryKey root, string sub, string fullPath)
    {
        var parts = sub.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var rootName = fullPath[..fullPath.IndexOf('\\')];
        for (var i = 1; i <= parts.Length; i++)
        {
            var partial = string.Join('\\', parts.Take(i));
            using var existing = root.OpenSubKey(partial);
            if (existing is not null) continue;
            db.AddJournal(JournalKinds.RegistryKey, rootName + "\\" + partial, null, false, null, null, null);
            root.CreateSubKey(partial)?.Dispose();
        }
    }

    /// <summary>Undo every journaled change, newest first. Returns the number of failures.</summary>
    public int RevertAll()
    {
        var failures = 0;
        foreach (var e in ChangeJournal.RevertPlan(db.GetJournal()))
        {
            try
            {
                Revert(e);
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

    private static void Revert(JournalEntry e)
    {
        var (root, sub) = Split(e.Target);
        using var _ = root;
        switch (e.Kind)
        {
            case JournalKinds.RegistryValue:
            {
                using var key = root.OpenSubKey(sub, writable: true);
                if (key is null) return; // already gone
                if (e.PreviousExisted && e.PreviousType is { } t && e.PreviousValue is { } v)
                    key.SetValue(e.Name ?? "", RegistryValueCodec.Decode(t, v), Enum.Parse<RegistryValueKind>(t));
                else
                    key.DeleteValue(e.Name ?? "", throwOnMissingValue: false);
                break;
            }
            case JournalKinds.RegistryKey:
            {
                using var key = root.OpenSubKey(sub);
                if (key is null) return;
                if (key.ValueCount == 0 && key.SubKeyCount == 0)
                    root.DeleteSubKey(sub, throwOnMissingSubKey: false);
                break; // not empty: someone else put things there, leave it
            }
            default:
                throw new NotSupportedException($"Don't know how to revert '{e.Kind}'.");
        }
    }

    private static (RegistryKey Root, string Sub) Split(string path)
    {
        var i = path.IndexOf('\\');
        if (i < 0) throw new ArgumentException($"Not a full registry path: {path}");
        var hive = path[..i].ToUpperInvariant() switch
        {
            "HKEY_LOCAL_MACHINE" or "HKLM" => RegistryHive.LocalMachine,
            "HKEY_USERS" or "HKU" => RegistryHive.Users,
            _ => throw new ArgumentException($"Guardian only writes HKLM or HKEY_USERS, not {path[..i]}"),
        };
        return (RegistryKey.OpenBaseKey(hive, RegistryView.Registry64), path[(i + 1)..]);
    }
}
