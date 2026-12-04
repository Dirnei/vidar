using Vidar.Communication.Loxone;
using Vidar.Core.Capabilities;
using Xunit;

public class LoxoneCapabilityModelTests
{
    private static LoxoneControl Control(string type, params LoxoneMood[] moods) => new("u", "Name", type, "r1", moods);

    private static Dictionary<string, CapabilityDescriptor> Caps(string type, params LoxoneMood[] moods) =>
        LoxoneControlMapper.Map(Control(type, moods)).ToDictionary(c => c.Key);

    [Theory]
    [InlineData("Dimmer")]
    [InlineData("LightControllerV2")]
    [InlineData("ColorPickerRGBW")]
    [InlineData("ColorPickerTunableWhite")]
    public void Light_is_a_composite_with_on_and_brightness(string type)
    {
        var light = Caps(type)["light"];

        Assert.Equal(CapabilityTypes.Light, light.Type);
        Assert.Equal(ValueKind.Composite, light.Kind);
        Assert.Equal(new[] { "on", "brightness" }, light.Fields!.Select(f => f.Key));
        Assert.All(light.Fields!, f => Assert.True(f.Commandable));
        Assert.IsType<List<CapabilityField>>(light.Fields);
    }

    [Fact]
    public void Moods_are_a_scene()
    {
        var mode = Caps("LightControllerV2", new LoxoneMood(1, "Off"), new LoxoneMood(778, "All On"))["mode"];

        Assert.Equal(CapabilityTypes.Scene, mode.Type);
        Assert.Equal(2, mode.Options!.Count);
    }

    [Fact]
    public void Colour_siblings_keep_their_keys_and_get_light_types()
    {
        var rgbw = Caps("ColorPickerRGBW");
        Assert.Equal(CapabilityTypes.LightColor, rgbw["light_color"].Type);
        Assert.Equal(CapabilityTypes.LightWhite, rgbw["light_white"].Type);

        var tunable = Caps("ColorPickerTunableWhite");
        Assert.Equal(CapabilityTypes.LightColorTemperature, tunable["light_color_temp"].Type);
        Assert.Equal(2700, tunable["light_color_temp"].Min);
        Assert.Equal(6500, tunable["light_color_temp"].Max);
    }

    [Fact]
    public void Room_controller_declares_climate_types()
    {
        var caps = Caps("RoomControllerV2");

        Assert.Equal(CapabilityTypes.ClimateTargetTemperature, caps["target_temp"].Type);
        Assert.Equal(CapabilityTypes.ClimateMode, caps["climate_mode"].Type);
        Assert.Equal(CapabilityTypes.ClimateValve, caps["valve"].Type);
        // Undeclared: resolved by the platform from the key.
        Assert.Equal(CapabilityTypes.Temperature, CapabilityUpgrade.Upgrade(caps["temperature"]).Type);
    }

    [Fact]
    public void Presence_detector_brightness_is_illuminance()
    {
        Assert.Equal(CapabilityTypes.Illuminance, Caps("PresenceDetector")["brightness"].Type);
    }

    [Theory]
    [InlineData("Switch", DeviceClasses.Switch)]
    [InlineData("Pushbutton", DeviceClasses.Switch)]
    [InlineData("Dimmer", DeviceClasses.Light)]
    [InlineData("LightControllerV2", DeviceClasses.Light)]
    [InlineData("ColorPickerRGBW", DeviceClasses.Light)]
    [InlineData("ColorPickerTunableWhite", DeviceClasses.Light)]
    [InlineData("PresenceDetector", DeviceClasses.MotionSensor)]
    [InlineData("SmokeAlarm", DeviceClasses.Sensor)]
    [InlineData("Touch", DeviceClasses.Remote)]
    [InlineData("RoomControllerV2", DeviceClasses.Climate)]
    public void Device_class_follows_the_control_type(string type, string expected)
    {
        Assert.Equal(expected, LoxoneControlMapper.DeviceClass(Control(type)));
    }

    [Fact]
    public void Unsupported_control_has_no_class()
    {
        Assert.Null(LoxoneControlMapper.DeviceClass(Control("Jalousie")));
    }

    // Keys ClimateCard.tsx passes to cmd(...): cmd('target_temp', next) and cmd('climate_mode', v).
    // Listed literally: a key the card sends that is not a commandable capability would be
    // rejected by command validation and break the card.
    private static readonly string[] ClimateCardCommandKeys = ["target_temp", "climate_mode"];

    [Fact]
    public void Every_key_the_climate_card_sends_is_a_commandable_capability()
    {
        var caps = CapabilityUpgrade.UpgradeAll(LoxoneControlMapper.Map(Control("RoomControllerV2")));

        foreach (var key in ClimateCardCommandKeys)
        {
            var cap = Assert.Single(caps, c => c.Key == key);
            Assert.True(cap.Commandable, $"{key} must be commandable");
        }
    }

    [Fact]
    public void Climate_card_values_pass_validation()
    {
        var caps = CapabilityUpgrade.UpgradeAll(LoxoneControlMapper.Map(Control("RoomControllerV2")));

        // The card steps the target in 0.5 degree increments between the capability's min and max.
        Assert.True(CommandValidator.Check(caps, "target_temp", 21.5).Ok);
        Assert.True(CommandValidator.Check(caps, "target_temp", 5d).Ok);
        Assert.True(CommandValidator.Check(caps, "target_temp", 30d).Ok);
        Assert.Equal(CommandValidator.OutOfRange, CommandValidator.Check(caps, "target_temp", 31d).Code);
        // The mode picker sends one of the option values.
        foreach (var option in caps.Single(c => c.Key == "climate_mode").Options!)
            Assert.True(CommandValidator.Check(caps, "climate_mode", option.Value).Ok);
        Assert.Equal(CommandValidator.NotAnOption, CommandValidator.Check(caps, "climate_mode", 9d).Code);
    }

    [Fact]
    public void Light_card_commands_pass_validation()
    {
        var caps = CapabilityUpgrade.UpgradeAll(LoxoneControlMapper.Map(Control("ColorPickerRGBW")));

        Assert.True(CommandValidator.Check(caps, "light", new Dictionary<string, object> { ["on"] = true }).Ok);
        Assert.True(CommandValidator.Check(caps, "light", new Dictionary<string, object> { ["brightness"] = 40d }).Ok);
        Assert.True(CommandValidator.Check(caps, "light_color", "#ff8800").Ok);
        Assert.True(CommandValidator.Check(caps, "light_white", 25d).Ok);
    }
}
