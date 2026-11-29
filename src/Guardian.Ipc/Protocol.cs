using System.Text.Json;
using System.Text.Json.Serialization;
using Guardian.Core;

namespace Guardian.Ipc;

public static class PipeNames
{
    /// <summary>Admin Console -> service. ACL: SYSTEM + Administrators.</summary>
    public const string Admin = "guardian-admin";
}

/// <summary>Admin pipe commands. Each request and response is one line of JSON.</summary>
public static class AdminCommands
{
    public const string Ping = "ping";
    public const string Status = "status";
    public const string ListAccounts = "accounts.list";
    public const string SetManaged = "accounts.setManaged";
    public const string GetProfile = "profile.get";
    public const string SaveProfile = "profile.save";
    public const string GetSettings = "settings.get";
    public const string SaveSettings = "settings.save";
}

public sealed record AdminRequest(string Cmd, JsonElement? Args = null);

public sealed record AdminResponse(bool Ok, string? Error = null, JsonElement? Data = null);

// ---- payloads ----
public sealed record PingResult(string Version, DateTimeOffset StartedUtc);

public sealed record SessionInfoDto(int SessionId, string? Sid, string? UserName, bool Managed, bool IsLocked,
    bool IsConnected, DateTimeOffset SinceUtc);

public sealed record StatusResult(string Version, DateTimeOffset StartedUtc, IReadOnlyList<SessionInfoDto> Sessions,
    int ManagedUserCount, int UnreadAlerts);

public sealed record SetManagedArgs(string Sid, bool Managed);

public sealed record ProfileArgs(long Id);

public sealed record SaveProfileArgs(long Id, ProfileSettings Settings);

public sealed record SettingsDto(int RetentionDays);

public static class IpcJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static JsonElement ToElement<T>(T value) => JsonSerializer.SerializeToElement(value, Options);

    public static T? As<T>(this JsonElement? e) => e is { } v ? v.Deserialize<T>(Options) : default;

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}

public sealed record ProfileDto(long Id, string Name, ProfileSettings Settings);
