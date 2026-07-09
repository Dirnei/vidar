using Vidar.Communication.Samsung;

namespace Vidar.Communication.Samsung.Tests;

public class SamsungCommandBuilderTests
{
    static readonly string[] Apps = { "3201907018807", "111299001912" }; // Netflix, YouTube

    [Fact]
    public void VolumeUp_builds_click_frame()
    {
        var f = SamsungCommandBuilder.Build("volume_up", 0, Apps)!;
        Assert.Equal(SamsungFrameKind.RemoteKey, f.Kind);
        Assert.Contains("\"DataOfCmd\":\"KEY_VOLUP\"", f.Json);
        Assert.Contains("\"Cmd\":\"Click\"", f.Json);
        Assert.Contains("\"TypeOfRemote\":\"SendRemoteKey\"", f.Json);
    }

    [Fact]
    public void PowerOn_true_requests_wake_on_lan()
    {
        var f = SamsungCommandBuilder.Build("power", true, Apps)!;
        Assert.Equal(SamsungFrameKind.WakeOnLan, f.Kind);
    }

    [Fact]
    public void PowerOff_false_sends_key_power()
    {
        var f = SamsungCommandBuilder.Build("power", false, Apps)!;
        Assert.Equal(SamsungFrameKind.RemoteKey, f.Kind);
        Assert.Contains("KEY_POWER", f.Json);
    }

    [Fact]
    public void AppLaunch_index_maps_to_appId()
    {
        var f = SamsungCommandBuilder.Build("app_launch", 1, Apps)!; // index 1 -> YouTube
        Assert.Equal(SamsungFrameKind.AppLaunch, f.Kind);
        Assert.Contains("\"appId\":\"111299001912\"", f.Json);
        Assert.Contains("ed.apps.launch", f.Json);
    }

    [Fact]
    public void Unknown_capability_returns_null() =>
        Assert.Null(SamsungCommandBuilder.Build("nonsense", 0, Apps));

    [Fact]
    public void AppLaunch_out_of_range_returns_null() =>
        Assert.Null(SamsungCommandBuilder.Build("app_launch", 9, Apps));
}
