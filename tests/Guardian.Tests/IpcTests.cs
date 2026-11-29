using Guardian.Core;
using Guardian.Ipc;

namespace Guardian.Tests;

public class IpcTests
{
    [Fact]
    public void Request_and_payload_round_trip()
    {
        var settings = ProfileSettings.CreateDefault("UTC");
        var req = new AdminRequest(AdminCommands.SaveProfile, IpcJson.ToElement(new SaveProfileArgs(1, settings)));
        var back = IpcJson.Deserialize<AdminRequest>(IpcJson.Serialize(req))!;
        Assert.Equal(AdminCommands.SaveProfile, back.Cmd);
        var args = back.Args.As<SaveProfileArgs>()!;
        Assert.Equal(1, args.Id);
        Assert.Equal(settings.ToJson(), args.Settings.ToJson());
    }

    [Fact]
    public void Error_response_has_no_data()
    {
        var r = IpcJson.Deserialize<AdminResponse>(IpcJson.Serialize(new AdminResponse(false, "nope")))!;
        Assert.False(r.Ok);
        Assert.Equal("nope", r.Error);
        Assert.Null(r.Data.As<PingResult>());
    }
}
