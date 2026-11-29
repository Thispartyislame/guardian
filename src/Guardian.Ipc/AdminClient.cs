using System.IO.Pipes;
using System.Text;

namespace Guardian.Ipc;

/// <summary>Console-side client. One connection per request keeps it simple and robust to service restarts.</summary>
public sealed class AdminClient
{
    private readonly string _pipeName;
    private readonly Action<NamedPipeClientStream>? _verifyServer;

    /// <param name="verifyServer">Called after connecting; throw to refuse a server (e.g. one not run by the service).</param>
    public AdminClient(Action<NamedPipeClientStream>? verifyServer = null, string pipeName = PipeNames.Admin)
    {
        _pipeName = pipeName;
        _verifyServer = verifyServer;
    }

    public async Task<AdminResponse> SendAsync(string cmd, object? args = null, CancellationToken ct = default)
    {
        await using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await pipe.ConnectAsync(3000, timeout.Token);
        _verifyServer?.Invoke(pipe);

        var req = new AdminRequest(cmd, args is null ? null : IpcJson.ToElement(args));
        var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
        var reader = new StreamReader(pipe, Encoding.UTF8);
        await writer.WriteLineAsync(IpcJson.Serialize(req).AsMemory(), timeout.Token);
        var line = await reader.ReadLineAsync(timeout.Token)
                   ?? throw new IOException("The Guardian service closed the connection.");
        return IpcJson.Deserialize<AdminResponse>(line) ?? throw new IOException("Empty response from service.");
    }

    public async Task<T> CallAsync<T>(string cmd, object? args = null, CancellationToken ct = default)
    {
        var r = await SendAsync(cmd, args, ct);
        if (!r.Ok) throw new InvalidOperationException(r.Error ?? "The service refused the request.");
        return r.Data.As<T>()!;
    }

    public async Task CallAsync(string cmd, object? args = null, CancellationToken ct = default)
    {
        var r = await SendAsync(cmd, args, ct);
        if (!r.Ok) throw new InvalidOperationException(r.Error ?? "The service refused the request.");
    }
}
