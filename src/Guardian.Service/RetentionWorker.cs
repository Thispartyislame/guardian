using Guardian.Core;
using Guardian.Data;

namespace Guardian.Service;

/// <summary>Deletes logged data older than the retention period (default 90 days). Runs every 6 hours.</summary>
public sealed class RetentionWorker(GuardianDb db, ILogger<RetentionWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), ct);
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var days = db.RetentionDays;
                    var r = db.Purge(Retention.CutoffUtc(DateTimeOffset.UtcNow, days));
                    if (r.SessionEvents + r.Alerts > 0)
                        log.LogInformation("Retention ({Days} days): deleted {Events} session events, {Alerts} alerts",
                            days, r.SessionEvents, r.Alerts);
                }
                catch (Exception ex) { log.LogError(ex, "Retention purge failed"); }
                await Task.Delay(TimeSpan.FromHours(6), ct);
            }
        }
        catch (OperationCanceledException) { }
    }
}
