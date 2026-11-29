using Guardian.Data;

namespace Guardian.Service;

/// <summary>Alerts are things you should see in the console (tamper attempts, enforcement failures).</summary>
public sealed class Alerts(GuardianDb db, ILogger<Alerts> log)
{
    public void Info(string source, string message) => Raise("info", source, message);
    public void Warning(string source, string message) => Raise("warning", source, message);

    public void Raise(string severity, string source, string message)
    {
        log.LogWarning("ALERT [{Severity}] {Source}: {Message}", severity, source, message);
        try { db.AddAlert(severity, source, message); }
        catch (Exception ex) { log.LogError(ex, "Could not store alert"); }
    }
}
