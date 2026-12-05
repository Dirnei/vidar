using System.Text.Json;
using Vidar.Core.Capabilities;
using Vidar.Core.Wire;

namespace Vidar.Communication.Zigbee2Mqtt.Tests;

public class ExposesMapperLightFieldsTests
{
    private static CapabilityDescriptor Light(string featuresJson)
    {
        var json = $$"""[{"type":"light","features":{{featuresJson}}}]""";
        return ExposesMapper.MapCapabilities(JsonDocument.Parse(json).RootElement).Single(c => c.Key == "light");
    }

    private const string State = """{"type":"binary","name":"state","access":7}""";
    private const string Brightness = """{"type":"numeric","name":"brightness","access":7,"value_min":0,"value_max":254}""";
    private const string ColorTemp = """{"type":"numeric","name":"color_temp","access":7,"value_min":153,"value_max":500}""";
    private const string ColorXy = """{"type":"composite","name":"color_xy","access":7,"features":[{"name":"x"},{"name":"y"}]}""";
    private const string ColorHs = """{"type":"composite","name":"color_hs","access":7,"features":[{"name":"hue"},{"name":"saturation"}]}""";

    private static void AssertCompositeLight(CapabilityDescriptor light)
    {
        Assert.Equal(CapabilityTypes.Light, light.Type);
        Assert.Equal(ValueKind.Composite, light.Kind);
        Assert.True(light.Commandable);
    }

    [Fact]
    public void OnOffLight_HasOnlyTheOnField()
    {
        var light = Light($"[{State}]");

        AssertCompositeLight(light);
        var on = Assert.Single(light.Fields!);
        Assert.Equal("on", on.Key);
        Assert.Equal(ValueKind.Boolean, on.Kind);
        Assert.True(on.Commandable);
    }

    [Fact]
    public void DimmableLight_HasOnAndBrightnessInPercent()
    {
        var light = Light($"[{State},{Brightness}]");

        AssertCompositeLight(light);
        Assert.Equal(new[] { "on", "brightness" }, light.Fields!.Select(f => f.Key));
        var brightness = light.Fields![1];
        Assert.Equal(ValueKind.Numeric, brightness.Kind);
        Assert.Equal(UnitType.Percent, brightness.Unit);
        // Vidar's percent range, not zigbee2mqtt's 0..254.
        Assert.Equal(0, brightness.Min);
        Assert.Equal(100, brightness.Max);
        Assert.True(brightness.Commandable);
    }

    [Fact]
    public void ColorTemperatureLight_DeclaresTheDevicesMiredRange_AndAReadOnlyColorMode()
    {
        var light = Light($"[{State},{Brightness},{ColorTemp}]");

        AssertCompositeLight(light);
        Assert.Equal(new[] { "on", "brightness", "color_temp", "color_mode" }, light.Fields!.Select(f => f.Key));
        var ct = light.Fields!.Single(f => f.Key == "color_temp");
        Assert.True(ct.Commandable);
        Assert.Equal(153, ct.Min);
        Assert.Equal(500, ct.Max);
        var mode = light.Fields!.Single(f => f.Key == "color_mode");
        Assert.False(mode.Commandable);
        Assert.Equal(ValueKind.String, mode.Kind);
    }

    [Fact]
    public void ColorLight_HasCommandableHueAndSaturation_AndReadOnlyXy()
    {
        var light = Light($"[{State},{Brightness},{ColorTemp},{ColorXy}]");

        AssertCompositeLight(light);
        Assert.Equal(new[] { "on", "brightness", "color_temp", "color_h", "color_s", "color_x", "color_y", "color_mode" },
            light.Fields!.Select(f => f.Key));

        var hue = light.Fields!.Single(f => f.Key == "color_h");
        Assert.True(hue.Commandable);
        Assert.Equal(0, hue.Min);
        Assert.Equal(360, hue.Max);
        var sat = light.Fields!.Single(f => f.Key == "color_s");
        Assert.True(sat.Commandable);
        Assert.Equal(100, sat.Max);
        Assert.False(light.Fields!.Single(f => f.Key == "color_x").Commandable);
        Assert.False(light.Fields!.Single(f => f.Key == "color_y").Commandable);
    }

    [Fact]
    public void HueSaturationOnlyLight_HasNoXyFields()
    {
        var light = Light($"[{State},{ColorHs}]");

        Assert.Equal(new[] { "on", "color_h", "color_s", "color_mode" }, light.Fields!.Select(f => f.Key));
    }

    [Fact]
    public void LightWithoutAFeatureList_LeavesTheFieldsToThePlatformDefault()
    {
        var caps = ExposesMapper.MapCapabilities(JsonDocument.Parse("""[{"type":"light"}]""").RootElement);

        var light = caps.Single(c => c.Key == "light");
        Assert.Null(light.Fields);
        Assert.Equal(new[] { "on", "brightness" }, CapabilityUpgrade.Upgrade(light).Fields!.Select(f => f.Key));
    }

    [Fact]
    public void LightFeatureMetadata_IsStillExtracted()
    {
        var json = $$"""[{"type":"light","features":[{{State}},{{Brightness}},{{ColorTemp}}]}]""";

        var features = ExposesMapper.ExtractLightFeatures(JsonDocument.Parse(json).RootElement);

        Assert.Equal(new HashSet<string> { "state", "brightness", "color_temp" }, features);
    }

    [Fact]
    public void LightFieldCommands_PassValidation_ForExactlyTheDeclaredFields()
    {
        var caps = CapabilityUpgrade.UpgradeAll(new[] { Light($"[{State},{Brightness}]") });

        Assert.True(CommandValidator.Check(caps, "light", new Dictionary<string, object> { ["on"] = true }).Ok);
        Assert.True(CommandValidator.Check(caps, "light", new Dictionary<string, object> { ["brightness"] = 40.0 }).Ok);
        Assert.Equal(CommandValidator.UnknownField,
            CommandValidator.Check(caps, "light", new Dictionary<string, object> { ["color_temp"] = 300.0 }).Code);
    }

    [Fact]
    public void Update_IsACompositeCommandedThroughItsStateField()
    {
        var json = """[{"type":"update","features":[{"type":"binary","name":"update_available","access":1}]}]""";
        var update = ExposesMapper.MapCapabilities(JsonDocument.Parse(json).RootElement).Single(c => c.Key == "update");

        Assert.Equal(CapabilityTypes.Update, update.Type);
        Assert.Equal(ValueKind.Composite, update.Kind);
        Assert.Equal(new[] { "state", "installed_version", "latest_version", "progress" }, update.Fields!.Select(f => f.Key));
        Assert.Equal(new[] { "state" }, update.Fields!.Where(f => f.Commandable).Select(f => f.Key));

        // What the device page sends to start an OTA update.
        var check = CommandValidator.Check(new[] { update }, "update", new Dictionary<string, object> { ["state"] = "update" });
        Assert.True(check.Ok, check.Message);
    }

    [Fact]
    public void Action_WithKnownValues_IsAnEnumButton()
    {
        var json = """[{"type":"enum","name":"action","access":1,"values":["on","off","brightness_move_up"]}]""";
        var action = ExposesMapper.MapCapabilities(JsonDocument.Parse(json).RootElement).Single(c => c.Key == "action");

        Assert.Equal(CapabilityTypes.Button, action.Type);
        Assert.Equal(ValueKind.Enum, action.Kind);
        Assert.Equal(new[] { "on", "off", "brightness_move_up" }, action.Values);
        Assert.False(action.Commandable);
    }

    [Fact]
    public void Action_WithoutValues_StaysText()
    {
        var json = """[{"type":"enum","name":"action","access":1}]""";
        var action = ExposesMapper.MapCapabilities(JsonDocument.Parse(json).RootElement).Single(c => c.Key == "action");

        Assert.Null(action.Kind);
        Assert.Equal(ValueKind.String, CapabilityUpgrade.Upgrade(action).Kind);
        Assert.Equal(CapabilityTypes.Button, CapabilityUpgrade.Upgrade(action).Type);
    }
}

public class Zigbee2MqttLightPayloadTests
{
    private static JsonElement Build(params (string Key, object Value)[] fields)
    {
        var payload = Zigbee2MqttLightPayload.Build(CapabilityValue.From(fields.ToDictionary(f => f.Key, f => f.Value)));
        Assert.NotNull(payload);
        return JsonDocument.Parse(payload!).RootElement;
    }

    [Theory]
    [InlineData(true, "ON")]
    [InlineData(false, "OFF")]
    public void On_BecomesState(bool on, string expected)
    {
        var json = Build(("on", on));

        Assert.Equal(expected, json.GetProperty("state").GetString());
        Assert.Single(json.EnumerateObject());
    }

    [Theory]
    [InlineData(100.0, 254)]
    [InlineData(50.0, 127)]
    [InlineData(0.0, 0)]
    public void Brightness_IsScaledFromPercentTo254(double percent, int expected)
    {
        var json = Build(("brightness", percent));

        Assert.Equal(expected, json.GetProperty("brightness").GetInt32());
        Assert.Single(json.EnumerateObject());
    }

    [Fact]
    public void Brightness_AcceptsALong() =>
        Assert.Equal(254, Build(("brightness", 100L)).GetProperty("brightness").GetInt32());

    [Fact]
    public void ColorTemp_IsPassedThroughInMired()
    {
        var json = Build(("color_temp", 370.0));

        Assert.Equal(370, json.GetProperty("color_temp").GetInt32());
        Assert.Single(json.EnumerateObject());
    }

    [Fact]
    public void HueAndSaturation_BecomeTheNestedZigbeeColor()
    {
        var json = Build(("color_h", 120.0), ("color_s", 80.0));

        var color = json.GetProperty("color");
        Assert.Equal(120, color.GetProperty("hue").GetDouble());
        Assert.Equal(80, color.GetProperty("saturation").GetDouble());
        Assert.Single(json.EnumerateObject());
    }

    [Fact]
    public void SeveralFields_GoIntoOnePayload()
    {
        var json = Build(("on", true), ("brightness", 100.0), ("color_temp", 250.0));

        Assert.Equal("ON", json.GetProperty("state").GetString());
        Assert.Equal(254, json.GetProperty("brightness").GetInt32());
        Assert.Equal(250, json.GetProperty("color_temp").GetInt32());
    }

    [Fact]
    public void NoKnownField_BuildsNothing()
    {
        var fields = CapabilityValue.From(new Dictionary<string, object> { ["bogus"] = 1.0 });

        Assert.False(Zigbee2MqttLightPayload.IsFieldCommand(fields));
        Assert.Null(Zigbee2MqttLightPayload.Build(fields));
    }
}
