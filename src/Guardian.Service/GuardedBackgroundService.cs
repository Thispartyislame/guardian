namespace Guardian.Service;

/// <summary>
/// Base for Guardian's background loops. If one fails unexpectedly, the default .NET behavior is to stop
/// the host cleanly, which reports "stopped, exit code 0" to Windows. Windows then does NOT apply the
/// restart-on-failure actions and Guardian would stay off until the next reboot. Exiting the process with
/// code 1 instead looks like a crash, so the Service Control Manager restarts it (Microsoft's documented
/// pattern for BackgroundService-based Windows services).
/// </summary>
public abstract class GuardedBackgroundService(ILogger logger) : BackgroundService
{
    protected abstract Task RunAsync(CancellationToken stoppingToken);

    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RunAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // normal shutdown
        }
        catch (Exception ex)
        {
            logger.LogCritical(ex, "{Service} failed; exiting with code 1 so Windows restarts Guardian", GetType().Name);
            Serilog.Log.CloseAndFlush();
            Environment.Exit(1);
        }
    }
}
