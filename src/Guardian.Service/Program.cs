using Guardian.Core;
using Guardian.Data;
using Guardian.Service;
using Microsoft.Extensions.Hosting.WindowsServices;
using Serilog;
using Serilog.Events;

// Guardian.Service.exe               run as the Windows service (started by the Service Control Manager)
// Guardian.Service.exe --console     run in a terminal for development (run it elevated)
// Guardian.Service.exe --revert-all  undo every system change Guardian made (used by Uninstall.ps1)

var interactive = args.Contains("--console") || args.Contains("--revert-all");

// Lock down the data folder before anything (including the log) is written into it.
string? aclFix = null;
Exception? aclError = null;
try { aclFix = DataDirectoryGuard.EnsureSecure(GuardianPaths.DataDirectory); }
catch (Exception ex) { aclError = ex; }

var logConfig = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .WriteTo.File(Path.Combine(GuardianPaths.LogDirectory, "service-.log"),
        rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}");
if (interactive) logConfig = logConfig.WriteTo.Console();
Log.Logger = logConfig.CreateLogger();

try
{
    if (aclError is not null) Log.Error(aclError, "Could not secure {Dir}", GuardianPaths.DataDirectory);

    if (args.Contains("--revert-all"))
    {
        using var db = GuardianDb.Open(GuardianPaths.DatabasePath);
        var failures = new RegistryChanges(db, new Serilog.Extensions.Logging.SerilogLoggerFactory(Log.Logger)
            .CreateLogger("Revert")).RevertAll();
        Log.Information("Revert finished with {Failures} failure(s)", failures);
        return failures == 0 ? 0 : 1;
    }

    var builder = Host.CreateApplicationBuilder(args);
    builder.Services.AddSerilog();
    builder.Services.AddWindowsService(o => o.ServiceName = GuardianPaths.ServiceName);
    if (WindowsServiceHelpers.IsWindowsService())
        builder.Services.AddSingleton<IHostLifetime, GuardianServiceLifetime>();

    builder.Services.AddSingleton(_ => GuardianDb.Open(GuardianPaths.DatabasePath));
    builder.Services.AddSingleton<ServiceInfo>();
    builder.Services.AddSingleton<SessionTracker>();
    builder.Services.AddSingleton<Alerts>();
    builder.Services.AddSingleton<AccountDirectory>();
    builder.Services.AddSingleton<SessionMonitor>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<SessionMonitor>());
    builder.Services.AddHostedService<AdminPipeServer>();
    builder.Services.AddHostedService<RetentionWorker>();

    var host = builder.Build();
    var info = host.Services.GetRequiredService<ServiceInfo>();
    Log.Information("Guardian service {Version} starting (interactive={Interactive})", info.Version, interactive);
    if (aclFix is not null)
        host.Services.GetRequiredService<Alerts>().Warning("data-acl",
            $"The data folder's permissions were wrong ({aclFix}) and have been reset to SYSTEM + Administrators.");

    await host.RunAsync();
    return 0;
}
catch (Exception ex)
{
    Log.Fatal(ex, "Guardian service crashed");
    return 1; // non-zero exit makes the Service Control Manager apply its restart-on-failure actions
}
finally
{
    Log.CloseAndFlush();
}
