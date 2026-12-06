using System.Text.Json;

namespace Vidar.Communication.Govee.Tests;

// The answers are the ones recorded from the real H60B0 (design.md).
public class GoveeLanMessagesTests
{
    private const string ScanAnswer =
        """{"msg":{"cmd":"scan","data":{"ip":"192.168.1.70","device":"15:9F:CA:54:01:C6:5A:7E","sku":"H60B0","bleVersionHard":"3.01.01","bleVersionSoft":"1.04.12","wifiVersionHard":"1.00.10","wifiVersionSoft":"1.06.24"}}}""";

    private const string StatusAnswer =
        """{"msg":{"cmd":"devStatus","data":{"onOff":1,"brightness":21,"color":{"r":255,"g":178,"b":54},"colorTemInKelvin":0}}}""";

    private static JsonElement Data(string json, string expectedCmd)
    {
        Assert.True(GoveeLanMessages.TryRead(json, out var cmd, out var data));
        Assert.Equal(expectedCmd, cmd);
        return data;
    }

    [Fact]
    public void Scan_is_the_documented_message() =>
        Assert.Equal("""{"msg":{"cmd":"scan","data":{"account_topic":"reserve"}}}""", GoveeLanMessages.Scan());

    [Fact]
    public void DevStatus_has_empty_data() =>
        Assert.Equal("""{"msg":{"cmd":"devStatus","data":{}}}""", GoveeLanMessages.DevStatus());

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void Turn_sends_one_or_zero(bool on, int value) =>
        Assert.Equal("""{"msg":{"cmd":"turn","data":{"value":""" + value + "}}}", GoveeLanMessages.Turn(on));

    [Theory]
    [InlineData(40, 40)]
    [InlineData(0, 1)]
    [InlineData(250, 100)]
    public void Brightness_stays_within_1_and_100(int asked, int sent) =>
        Assert.Equal("""{"msg":{"cmd":"brightness","data":{"value":""" + sent + "}}}", GoveeLanMessages.Brightness(asked));

    [Fact]
    public void Color_is_sent_with_colour_temperature_zero() =>
        Assert.Equal("""{"msg":{"cmd":"colorwc","data":{"color":{"r":255,"g":178,"b":54},"colorTemInKelvin":0}}}""",
            GoveeLanMessages.Color(255, 178, 54));

    [Fact]
    public void ColorTemperature_is_sent_with_a_black_colour() =>
        Assert.Equal("""{"msg":{"cmd":"colorwc","data":{"color":{"r":0,"g":0,"b":0},"colorTemInKelvin":4000}}}""",
            GoveeLanMessages.ColorTemperature(4000));

    [Fact]
    public void ParseScan_reads_the_recorded_answer()
    {
        var scan = GoveeLanMessages.ParseScan(Data(ScanAnswer, "scan"))!;

        Assert.Equal("192.168.1.70", scan.Ip);
        Assert.Equal("15:9F:CA:54:01:C6:5A:7E", scan.Device);
        Assert.Equal("H60B0", scan.Sku);
        Assert.Equal("1.06.24", scan.WifiVersionSoft);
        Assert.Equal("1.00.10", scan.WifiVersionHard);
    }

    [Fact]
    public void ParseScan_without_a_lamp_id_is_nothing() =>
        Assert.Null(GoveeLanMessages.ParseScan(Data("""{"msg":{"cmd":"scan","data":{"ip":"192.168.1.70"}}}""", "scan")));

    [Fact]
    public void ParseStatus_reads_the_recorded_answer()
    {
        var status = GoveeLanMessages.ParseStatus(Data(StatusAnswer, "devStatus"))!;

        Assert.Equal(new GoveeLanStatus(true, 21, 255, 178, 54, 0), status);
    }

    [Fact]
    public void ParseStatus_reads_a_colour_temperature()
    {
        var status = GoveeLanMessages.ParseStatus(Data(
            """{"msg":{"cmd":"devStatus","data":{"onOff":0,"brightness":21,"color":{"r":0,"g":0,"b":0},"colorTemInKelvin":4000}}}""",
            "devStatus"))!;

        Assert.False(status.On);
        Assert.Equal(21, status.Brightness);
        Assert.Equal(4000, status.Kelvin);
    }

    [Fact]
    public void Unknown_fields_are_tolerated()
    {
        var status = GoveeLanMessages.ParseStatus(Data(
            """{"msg":{"cmd":"devStatus","data":{"onOff":1,"brightness":5,"color":{"r":1,"g":2,"b":3,"w":9},"colorTemInKelvin":0,"pt":"uwABCgMA","mode":{"x":1}},"extra":true},"v":2}""",
            "devStatus"))!;

        Assert.Equal(new GoveeLanStatus(true, 5, 1, 2, 3, 0), status);
    }

    [Fact]
    public void ParseStatus_without_onOff_is_nothing() =>
        Assert.Null(GoveeLanMessages.ParseStatus(Data("""{"msg":{"cmd":"devStatus","data":{"brightness":5}}}""", "devStatus")));

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("""{"msg":"text"}""")]
    [InlineData("""{"msg":{"data":{}}}""")]
    public void TryRead_rejects_what_is_not_a_message(string json) =>
        Assert.False(GoveeLanMessages.TryRead(json, out _, out _));
}
