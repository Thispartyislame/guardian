using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Guardian.Core;
using Guardian.Data;
using Guardian.Ipc;

namespace Guardian.Service;

/// <summary>
/// The Admin Console's way in. The pipe's ACL grants SYSTEM and Administrators only, and denies network
/// logons. Because of UAC, an admin's normal (non-elevated) programs carry Administrators as "deny only",
/// so only an elevated console can connect: a second check on top of the console's own manifest.
/// </summary>
public sealed class AdminPipeServer(
    GuardianDb db, SessionTracker tracker, AccountDirectory accounts, ServiceInfo info, Alerts alerts,
    ILogger<AdminPipeServer> log) : GuardedBackgroundService(log)
{
    private int _activeHandlers;
    private bool _createFailing;

    /// <summary>
    /// Keeps one instance listening at all times, and creates the next one *before* handing a connected
    /// instance to its handler. If no instance of ours existed even briefly, any user could create a pipe
    /// with our name ("squatting") and our next create would fail.
    /// </summary>
    protected override async Task RunAsync(CancellationToken ct)
    {
        NamedPipeServerStream? listening = null;
        var backoff = TimeSpan.FromSeconds(2);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (listening is null)
                {
                    // FirstPipeInstance when we hold no instance: then a failure means someone else owns the name.
                    listening = TryCreate(firstInstance: Volatile.Read(ref _activeHandlers) == 0);
                    if (listening is null)
                    {
                        await Task.Delay(backoff, ct);
                        backoff = TimeSpan.FromSeconds(Math.Min(backoff.TotalSeconds * 2, 60));
                        continue;
                    }
                    backoff = TimeSpan.FromSeconds(2);
                }

                try
                {
                    await listening.WaitForConnectionAsync(ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    log.LogWarning(ex, "Admin pipe accept failed");
                    var failed = listening;
                    listening = TryCreate(firstInstance: false); // replacement first, then let go of the old one
                    await failed.DisposeAsync();
                    continue;
                }

                var connected = listening;
                listening = TryCreate(firstInstance: false);
                Interlocked.Increment(ref _activeHandlers);
                _ = Task.Run(async () =>
                {
                    try { await HandleAsync(connected, ct); }
                    finally { Interlocked.Decrement(ref _activeHandlers); }
                }, CancellationToken.None);
            }
        }
        finally
        {
            if (listening is not null) await listening.DisposeAsync();
        }
    }

    private NamedPipeServerStream? TryCreate(bool firstInstance)
    {
        try
        {
            var pipe = Create(firstInstance);
            if (!firstInstance && !OwnedByUs(pipe))
            {
                // All instances of a pipe share the first instance's security. If someone else created it
                // (during a moment when we held no instance), we've just joined *their* pipe.
                pipe.Dispose();
                throw new UnauthorizedAccessException("The admin pipe exists but wasn't created by Guardian.");
            }
            if (_createFailing)
            {
                _createFailing = false;
                alerts.Info("admin-pipe", "The admin pipe is available again.");
            }
            return pipe;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            log.LogWarning(ex, "Could not create the admin pipe");
            if (!_createFailing) // one alert per outage, not one every retry
            {
                _createFailing = true;
                alerts.Warning("admin-pipe",
                    $"Could not create the admin pipe; another process may own its name (possible tampering). Retrying. {ex.Message}");
            }
            return null;
        }
    }

    private static bool OwnedByUs(NamedPipeServerStream pipe)
    {
        var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
        // SYSTEM when running as the service; Administrators/the admin's SID only in --console dev mode.
        using var me = WindowsIdentity.GetCurrent();
        return owner is not null && (owner.Equals(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null))
                                     || owner.Equals(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null))
                                     || owner.Equals(me.User));
    }

    private static NamedPipeServerStream Create(bool firstInstance)
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow));

        var options = PipeOptions.Asynchronous | (firstInstance ? PipeOptions.FirstPipeInstance : PipeOptions.None);
        return NamedPipeServerStreamAcl.Create(PipeNames.Admin, PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, options, 0, 0, security);
    }

    private async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using var _ = pipe;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var reader = new StreamReader(pipe, Encoding.UTF8);
            var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
            var line = await reader.ReadLineAsync(timeout.Token);
            if (line is null) return;

            AdminResponse response;
            try
            {
                var req = IpcJson.Deserialize<AdminRequest>(line) ?? throw new ArgumentException("Empty request.");
                response = new AdminResponse(true, Data: Dispatch(req));
            }
            catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException or InvalidOperationException
                                           or System.Text.Json.JsonException)
            {
                response = new AdminResponse(false, ex.Message);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Admin command failed");
                response = new AdminResponse(false, "Internal error: " + ex.Message);
            }
            await writer.WriteLineAsync(IpcJson.Serialize(response).AsMemory(), timeout.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            log.LogDebug(ex, "Admin client went away");
        }
    }

    private System.Text.Json.JsonElement? Dispatch(AdminRequest req)
    {
        switch (req.Cmd)
        {
            case AdminCommands.Ping:
                return IpcJson.ToElement(new PingResult(info.Version, info.StartedUtc));

            case AdminCommands.Status:
            {
                var managed = db.GetManagedUsers().Select(m => m.Sid).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var sessions = tracker.Snapshot().Select(s => new SessionInfoDto(s.SessionId, s.User?.Sid, s.User?.Name,
                    s.User is not null && managed.Contains(s.User.Sid), s.IsLocked, s.IsConnected, s.SinceUtc)).ToList();
                var dayAgo = DateTimeOffset.UtcNow.AddDays(-1);
                var recentAlerts = db.GetAlerts(1000).Count(a => a.AtUtc > dayAgo && a.Severity != "info");
                return IpcJson.ToElement(new StatusResult(info.Version, info.StartedUtc, sessions, managed.Count, recentAlerts));
            }

            case AdminCommands.ListAccounts:
                return IpcJson.ToElement(accounts.List());

            case AdminCommands.SetManaged:
            {
                var args = req.Args.As<SetManagedArgs>() ?? throw new ArgumentException("Missing arguments.");
                var account = accounts.List().FirstOrDefault(a => string.Equals(a.Sid, args.Sid, StringComparison.OrdinalIgnoreCase))
                              ?? throw new KeyNotFoundException("No such account on this PC.");
                if (args.Managed && AccountRules.WhyCannotManage(account) is { } why)
                    throw new InvalidOperationException(why);
                db.SetManaged(account.Sid, account.Name, args.Managed);
                alerts.Info("console", $"{account.Name} is {(args.Managed ? "now" : "no longer")} managed.");
                return null;
            }

            case AdminCommands.GetProfile:
            {
                var id = req.Args.As<ProfileArgs>()?.Id ?? GuardianDb.DefaultProfileId;
                var p = db.GetProfile(id) ?? throw new KeyNotFoundException($"Profile {id} does not exist.");
                return IpcJson.ToElement(new ProfileDto(p.Id, p.Name, p.Settings));
            }

            case AdminCommands.SaveProfile:
            {
                var args = req.Args.As<SaveProfileArgs>() ?? throw new ArgumentException("Missing arguments.");
                db.SaveProfile(args.Id, args.Settings);
                log.LogInformation("Profile {Id} saved from console", args.Id);
                return null;
            }

            case AdminCommands.GetSettings:
                return IpcJson.ToElement(new SettingsDto(db.RetentionDays));

            case AdminCommands.SaveSettings:
            {
                var args = req.Args.As<SettingsDto>() ?? throw new ArgumentException("Missing arguments.");
                if (args.RetentionDays is < Retention.MinDays or > Retention.MaxDays)
                    throw new ArgumentException($"Retention must be {Retention.MinDays}-{Retention.MaxDays} days.");
                db.SetSetting(SettingKeys.RetentionDays, args.RetentionDays.ToString());
                log.LogInformation("Retention set to {Days} days", args.RetentionDays);
                return null;
            }

            default:
                throw new ArgumentException($"Unknown command '{req.Cmd}'.");
        }
    }
}
