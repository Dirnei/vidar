using System.Text.Json;
using Vidar.Core.Capabilities;

namespace Vidar.Communication.Shelly.Tests;

// Written from the branches of the host's former DiscoverController.DiscoverShelly, which
// ShellyProbe replaces: the same documents must yield the same devices, capabilities and metadata.
public sealed class ShellyProbeTests
{
    private const string Host = "192.168.1.42";

    private static List<ShellyProbeResult> Probe(string shelly, string? status = null, string? nameSource = null)
    {
        using var shellyDoc = JsonDocument.Parse(shelly);
        using var statusDoc = status is null ? null : JsonDocument.Parse(status);
        using var nameDoc = nameSource is null ? null : JsonDocument.Parse(nameSource);
        return ShellyProbe.Map(Host, shellyDoc.RootElement, statusDoc?.RootElement, nameDoc?.RootElement);
    }

    private static string[] Keys(ShellyProbeResult result) => result.Capabilities.Select(c => c.Key).ToArray();

    private static CapabilityDescriptor Cap(ShellyProbeResult result, string key) =>
        result.Capabilities.Single(c => c.Key == key);

    [Fact]
    public void Generation_DefaultsToOne_WhenGenIsMissing()
    {
        using var gen1 = JsonDocument.Parse("""{"type":"SHSW-1","mac":"AABBCCDDEEFF"}""");
        using var gen2 = JsonDocument.Parse("""{"gen":2,"mac":"AABBCCDDEEFF"}""");

        Assert.Equal(1, ShellyProbe.Generation(gen1.RootElement));
        Assert.Equal(2, ShellyProbe.Generation(gen2.RootElement));
    }

    [Fact]
    public void Gen1Relay_IsSwitchWithPowerAndEnergy()
    {
        var device = Assert.Single(Probe(
            """{"type":"SHSW-1","mac":"AABBCCDDEEFF","fw":"v1.14","num_outputs":1,"num_meters":1}""",
            """{"relays":[{"ison":false}]}"""));

        Assert.Equal(new[] { "switch", "power", "energy" }, Keys(device));
        Assert.True(Cap(device, "switch").Commandable);
        Assert.Equal(UnitType.OnOff, Cap(device, "switch").Unit);
        Assert.Equal(UnitType.Watts, Cap(device, "power").Unit);
        Assert.Equal(UnitType.KilowattHours, Cap(device, "energy").Unit);
        Assert.Equal("1", device.Metadata["generation"]);
        Assert.Equal("SHSW-1", device.Metadata["type"]);
        Assert.Equal("v1.14", device.Metadata["firmware"]);
    }

    // A dimmer reports num_outputs like a relay; the /status lights array marks it as a light and
    // suppresses the switch mapping. Its meter still adds power (but no energy).
    [Fact]
    public void Gen1Dimmer_IsLightWithPower_NotSwitch()
    {
        var device = Assert.Single(Probe(
            """{"type":"SHDM-2","mac":"AABBCCDDEEFF","num_outputs":1,"num_meters":1}""",
            """{"lights":[{"ison":true,"brightness":50}],"tmp":{"tC":40.1}}"""));

        Assert.Equal(new[] { "light", "power", "temperature" }, Keys(device));
        Assert.True(Cap(device, "light").Commandable);
        Assert.Equal(UnitType.Celsius, Cap(device, "temperature").Unit);
    }

    [Fact]
    public void Gen1Roller_IsCover_NotSwitch_WithMeterPower()
    {
        var device = Assert.Single(Probe(
            """{"type":"SHSW-25","mac":"AABBCCDDEEFF","num_outputs":2,"num_rollers":1,"num_meters":2}""",
            """{"rollers":[{"state":"stop"}],"temperature":41.2}"""));

        Assert.Equal(new[] { "cover", "power", "temperature" }, Keys(device));
        var cover = Cap(device, "cover");
        Assert.True(cover.Commandable);
        Assert.Equal(UnitType.Percent, cover.Unit);
        Assert.Equal(0, cover.Min);
        Assert.Equal(100, cover.Max);
    }

    [Fact]
    public void Gen1MeterOnly_IsPowerOnly()
    {
        var device = Assert.Single(Probe(
            """{"type":"SHEM","mac":"AABBCCDDEEFF","num_outputs":0,"num_meters":1}""",
            """{"emeters":[{"power":12.5}]}"""));

        Assert.Equal(new[] { "power" }, Keys(device));
    }

    [Fact]
    public void Gen1HumiditySensor_AddsTemperatureAndHumidity()
    {
        var device = Assert.Single(Probe(
            """{"type":"SHHT-1","mac":"AABBCCDDEEFF"}""",
            """{"tmp":{"tC":21.5},"hum":{"value":48}}"""));

        Assert.Equal(new[] { "temperature", "humidity" }, Keys(device));
        Assert.Equal(UnitType.Percent, Cap(device, "humidity").Unit);
    }

    [Fact]
    public void Gen1_WithoutStatus_UsesShellyDocumentOnly()
    {
        var device = Assert.Single(Probe("""{"type":"SHSW-1","mac":"AABBCCDDEEFF","num_outputs":1}"""));

        Assert.Equal(new[] { "switch", "power", "energy" }, Keys(device));
    }

    [Fact]
    public void Gen2Switch_IsSwitchWithPowerAndEnergy()
    {
        var device = Assert.Single(Probe(
            """{"gen":2,"mac":"A8032ABCDEF0","model":"SNSW-001P16EU","fw":"1.0.8"}""",
            """{"switch:0":{"output":true,"apower":12.3},"temperature:0":{"tC":30}}"""));

        Assert.Equal(new[] { "switch", "power", "energy", "temperature" }, Keys(device));
        Assert.Equal(UnitType.KilowattHours, Cap(device, "energy").Unit);
        Assert.Equal("2", device.Metadata["generation"]);
        Assert.Equal("SNSW-001P16EU", device.Metadata["model"]);
        Assert.Equal("1.0.8", device.Metadata["firmware"]);
    }

    [Fact]
    public void Gen2LightWithPower_IsLightPowerEnergy()
    {
        var device = Assert.Single(Probe(
            """{"gen":2,"mac":"A8032ABCDEF0"}""",
            """{"light:0":{"output":true,"brightness":80,"apower":7.5}}"""));

        Assert.Equal(new[] { "light", "power", "energy" }, Keys(device));
        Assert.True(Cap(device, "light").Commandable);
    }

    [Fact]
    public void Gen2LightWithoutPower_IsLightOnly()
    {
        var device = Assert.Single(Probe(
            """{"gen":2,"mac":"A8032ABCDEF0"}""",
            """{"light:0":{"output":true,"brightness":80}}"""));

        Assert.Equal(new[] { "light" }, Keys(device));
    }

    [Fact]
    public void Gen2Pm1_IsPowerAndEnergy()
    {
        var device = Assert.Single(Probe(
            """{"gen":2,"mac":"A8032ABCDEF0"}""",
            """{"pm1:0":{"apower":120.0}}"""));

        Assert.Equal(new[] { "power", "energy" }, Keys(device));
        Assert.False(Cap(device, "power").Commandable);
    }

    [Fact]
    public void Gen2SwitchWithPm1_DoesNotDuplicatePower()
    {
        var device = Assert.Single(Probe(
            """{"gen":2,"mac":"A8032ABCDEF0"}""",
            """{"switch:0":{"output":true},"pm1:0":{"apower":1.0}}"""));

        Assert.Equal(new[] { "switch", "power", "energy" }, Keys(device));
    }

    [Fact]
    public void Gen2SingleCoverWithPower_IsOneDeviceWithCoverPowerEnergy()
    {
        var device = Assert.Single(Probe(
            """{"gen":2,"mac":"2CBCBBB0F278"}""",
            """{"cover:0":{"state":"open","apower":0.0}}"""));

        Assert.Equal("2CBCBBB0F278", device.NativeId);
        Assert.Equal(new[] { "cover", "power", "energy" }, Keys(device));
        Assert.False(device.Metadata.ContainsKey("channel"));
        var cover = Cap(device, "cover");
        Assert.Equal(0, cover.Min);
        Assert.Equal(100, cover.Max);
    }

    [Fact]
    public void Gen2SingleCoverWithoutPower_IsCoverOnly()
    {
        var device = Assert.Single(Probe(
            """{"gen":2,"mac":"2CBCBBB0F278"}""",
            """{"cover:0":{"state":"open"}}"""));

        Assert.Equal(new[] { "cover" }, Keys(device));
    }

    // A multi-channel cover is one Vidar device per channel, addressed "MAC-<channel>".
    [Fact]
    public void Gen2DualCover_IsTwoDevices_WithChannelIdsAndNames()
    {
        var devices = Probe(
            """{"gen":2,"mac":"2CBCBBB0F278","model":"SPSH-002PE16EU"}""",
            """{"cover:0":{"state":"open","apower":0.0},"cover:1":{"state":"closed"}}""");

        Assert.Equal(2, devices.Count);

        Assert.Equal("2CBCBBB0F278-0", devices[0].NativeId);
        Assert.Equal("0", devices[0].Metadata["channel"]);
        Assert.Equal("Cover 1", devices[0].Metadata["name"]);
        Assert.Equal(new[] { "cover", "power", "energy" }, Keys(devices[0]));

        Assert.Equal("2CBCBBB0F278-1", devices[1].NativeId);
        Assert.Equal("1", devices[1].Metadata["channel"]);
        Assert.Equal("Cover 2", devices[1].Metadata["name"]);
        Assert.Equal(new[] { "cover" }, Keys(devices[1]));

        // Shared metadata is copied to each channel, not shared by reference.
        Assert.Equal("SPSH-002PE16EU", devices[1].Metadata["model"]);
        Assert.Equal(Host, devices[1].Metadata["host"]);
        Assert.NotSame(devices[0].Metadata, devices[1].Metadata);
    }

    [Fact]
    public void Gen2DualCover_NamedDevice_NumbersTheChannelNames()
    {
        var devices = Probe(
            """{"gen":2,"mac":"2CBCBBB0F278"}""",
            """{"cover:0":{},"cover:1":{}}""",
            """{"name":"Living Room"}""");

        Assert.Equal("Living Room 1", devices[0].Metadata["name"]);
        Assert.Equal("Living Room 2", devices[1].Metadata["name"]);
    }

    [Fact]
    public void NamedDevice_PutsNameInMetadata()
    {
        var device = Assert.Single(Probe(
            """{"gen":2,"mac":"A8032ABCDEF0"}""",
            """{"switch:0":{}}""",
            """{"name":"Kitchen Plug","id":"shellyplus1pm-a8032abcdef0"}"""));

        Assert.Equal("Kitchen Plug", device.Metadata["name"]);
    }

    [Theory]
    [InlineData("""{"name":null}""")]
    [InlineData("""{"name":"   "}""")]
    [InlineData("""{"name":5}""")]
    [InlineData("""{}""")]
    public void UnnamedDevice_HasNoNameInMetadata(string nameSource)
    {
        var device = Assert.Single(Probe("""{"gen":2,"mac":"A8032ABCDEF0"}""", """{"switch:0":{}}""", nameSource));

        Assert.False(device.Metadata.ContainsKey("name"));
    }

    [Fact]
    public void Mac_IsTheNativeId_AndHostIsKeptInMetadata()
    {
        var device = Assert.Single(Probe("""{"gen":2,"mac":"A8032ABCDEF0"}""", """{"switch:0":{}}"""));

        Assert.Equal("A8032ABCDEF0", device.NativeId);
        Assert.Equal(Host, device.Metadata["host"]);
    }

    [Fact]
    public void WithoutMac_HostIsTheNativeId()
    {
        var device = Assert.Single(Probe("""{"gen":2}""", """{"switch:0":{}}"""));

        Assert.Equal(Host, device.NativeId);
    }

    // The host fell through to the Gen1 mapping when a Gen2 device's status could not be read;
    // the device is still published (with whatever /shelly alone reveals).
    [Fact]
    public void Gen2_WithoutStatus_StillYieldsOneDevice()
    {
        var device = Assert.Single(Probe("""{"gen":2,"mac":"A8032ABCDEF0"}"""));

        Assert.Equal("A8032ABCDEF0", device.NativeId);
        Assert.Empty(device.Capabilities);
    }
}
