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
    public void ParseDeviceInfo_garbage_returns_null() =>
        Assert.Null(SamsungRestClient.ParseDeviceInfo("not json"));
}
