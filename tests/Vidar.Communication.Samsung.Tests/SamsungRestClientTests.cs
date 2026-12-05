using Vidar.Communication.Samsung;

namespace Vidar.Communication.Samsung.Tests;

public class SamsungRestClientTests
{
    [Fact]
    public void ParseDeviceInfo_reads_all_fields()
    {
        var json = File.ReadAllText("Fixtures/device-info.json");
        var info = SamsungRestClient.ParseDeviceInfo(json)!;
        Assert.Equal("uuid-1", info.Id);
        Assert.Equal("[TV] Living Room", info.Name);
        Assert.Equal("UE55TU7020", info.Model);
        Assert.Equal("AA:BB:CC:DD:EE:FF", info.Mac);
        Assert.True(info.PowerOn);
        Assert.True(info.TokenAuth);
    }

    [Fact]
    public void ParseDeviceInfo_standby_is_false()
    {
        var info = SamsungRestClient.ParseDeviceInfo(
            """{"device":{"id":"x","name":"n","modelName":"m","wifiMac":"AA:BB:CC:DD:EE:FF","PowerState":"standby"}}""")!;
        Assert.False(info.PowerOn);
    }

    [Fact]
    public void ParseDeviceInfo_missing_powerstate_is_null()
    {
        var info = SamsungRestClient.ParseDeviceInfo(
            """{"device":{"id":"x","name":"n","modelName":"m","wifiMac":"AA:BB:CC:DD:EE:FF"}}""")!;
        Assert.Null(info.PowerOn);
        Assert.False(info.TokenAuth);
    }

    [Fact]
    public void ParseDeviceInfo_reads_frame_tv_support()
    {
        // The Frame keeps PowerState "on" while showing art, so this flag decides whether
        // power needs the art-mode channel to be resolved correctly.
        var frame = SamsungRestClient.ParseDeviceInfo(
            """{"device":{"id":"x","name":"n","modelName":"QE32LS03CBUXXH","wifiMac":"AA:BB:CC:DD:EE:FF","PowerState":"on","FrameTVSupport":"true"}}""")!;
        Assert.True(frame.FrameTv);

        var plain = SamsungRestClient.ParseDeviceInfo(
            """{"device":{"id":"x","name":"n","modelName":"UE55TU7020","wifiMac":"AA:BB:CC:DD:EE:FF","PowerState":"on","FrameTVSupport":"false"}}""")!;
        Assert.False(plain.FrameTv);

        var absent = SamsungRestClient.ParseDeviceInfo(
            """{"device":{"id":"x","name":"n","modelName":"m","wifiMac":"AA:BB:CC:DD:EE:FF"}}""")!;
        Assert.False(absent.FrameTv);
    }

    [Theory]
    [InlineData("1920x1080", 1920, 1080)]
    [InlineData("3840x2160", 3840, 2160)]
    [InlineData("", 0, 0)]
    [InlineData("big", 0, 0)]
    [InlineData("0x0", 0, 0)]
    public void ParseDeviceInfo_reads_the_panel_resolution(string resolution, int width, int height)
    {
        var info = SamsungRestClient.ParseDeviceInfo(
            "{\"device\":{\"id\":\"x\",\"resolution\":\"" + resolution + "\"}}")!;

        Assert.Equal((width, height), (info.Width, info.Height));
    }

    [Fact]
    public void ParseDeviceInfo_without_resolution_reports_none()
    {
        var info = SamsungRestClient.ParseDeviceInfo("{\"device\":{\"id\":\"x\"}}")!;

        Assert.Equal((0, 0), (info.Width, info.Height));
    }

    [Fact]
    public void ParseDeviceInfo_garbage_returns_null() =>
        Assert.Null(SamsungRestClient.ParseDeviceInfo("not json"));

    [Fact]
    public void AppUrl_points_at_the_applications_endpoint()
    {
        // POST here launches; GET reports {"running":true,"visible":true}.
        Assert.Equal("http://10.1.31.153:8001/api/v2/applications/3201907018807",
            SamsungRestClient.AppUrl("10.1.31.153", "3201907018807"));
    }
}
