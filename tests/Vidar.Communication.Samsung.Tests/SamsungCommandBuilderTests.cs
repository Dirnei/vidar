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
    public void PowerOn_when_asleep_requests_wake_on_lan()
    {
        var f = SamsungCommandBuilder.Build("power", true, Apps, tvAwake: false)!;
        Assert.Equal(SamsungFrameKind.WakeOnLan, f.Kind);
    }

    [Fact]
    public void PowerOn_when_awake_sends_key_power_to_leave_art_mode()
    {
        // A Frame in Art Mode reads as OFF but is fully awake: Wake-on-LAN is meaningless there,
        // and only KEY_POWER over the live socket brings the picture back.
        var f = SamsungCommandBuilder.Build("power", true, Apps, tvAwake: true)!;
        Assert.Equal(SamsungFrameKind.RemoteKey, f.Kind);
        Assert.Contains("KEY_POWER", f.Json);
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
        // Carries the bare app id: launching goes over REST, not the socket. The ed.apps.launch
        // WebSocket event is ignored by 2022+ Tizen models (verified against a 2023 Frame).
        var f = SamsungCommandBuilder.Build("app_launch", 1, Apps)!; // index 1 -> YouTube
        Assert.Equal(SamsungFrameKind.AppLaunch, f.Kind);
        Assert.Equal("111299001912", f.AppId);
    }

    [Fact]
    public void Unknown_capability_returns_null() =>
        Assert.Null(SamsungCommandBuilder.Build("nonsense", 0, Apps));

    [Fact]
    public void AppLaunch_out_of_range_returns_null() =>
        Assert.Null(SamsungCommandBuilder.Build("app_launch", 9, Apps));
}
