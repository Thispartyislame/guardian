namespace Guardian.Service;

public sealed class ServiceInfo
{
    public DateTimeOffset StartedUtc { get; } = DateTimeOffset.UtcNow;
    public string Version { get; } = typeof(ServiceInfo).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
