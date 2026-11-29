using System.ServiceProcess;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;

namespace Guardian.Service;

/// <summary>
/// The standard .NET Windows-service host doesn't pass on session notifications. Subclassing it lets the
/// Service Control Manager call OnSessionChange whenever anyone signs in, signs out, locks or unlocks.
/// </summary>
public sealed class GuardianServiceLifetime : WindowsServiceLifetime
{
    private readonly SessionMonitor _monitor;

    public GuardianServiceLifetime(IHostEnvironment environment, IHostApplicationLifetime applicationLifetime,
        ILoggerFactory loggerFactory, IOptions<HostOptions> hostOptions,
        IOptions<WindowsServiceLifetimeOptions> serviceOptions, SessionMonitor monitor)
        : base(environment, applicationLifetime, loggerFactory, hostOptions, serviceOptions)
    {
        _monitor = monitor;
        CanHandleSessionChangeEvent = true;
        CanShutdown = true;
    }

    protected override void OnSessionChange(SessionChangeDescription change)
    {
        _monitor.OnSessionChange(change.Reason, change.SessionId);
        base.OnSessionChange(change);
    }

    protected override void OnShutdown()
    {
        _monitor.OnShutdown();
        base.OnShutdown();
    }
}
