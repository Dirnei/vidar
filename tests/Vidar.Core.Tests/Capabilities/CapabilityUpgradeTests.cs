using Vidar.Core.Capabilities;

namespace Vidar.Core.Tests.Capabilities;

public sealed class CapabilityUpgradeTests
{
    private static CapabilityDescriptor Cap(string key, UnitType unit, bool commandable = false) =>
        new() { Key = key, Label = key, Unit = unit, Commandable = commandable };

    // One case per row of the design's "typical key" table (D2).
    [Theory]
    [InlineData("switch", UnitType.OnOff, "switch")]
    [InlineData("light", UnitType.OnOff, "light")]
    [InlineData("light_color", UnitType.Text, "light.color")]
    [InlineData("light_white", UnitType.Percent, "light.white")]
    [InlineData("light_color_temp", UnitType.Number, "light.color_temperature")]
    [InlineData("dimmer", UnitType.Percent, "level")]
    [InlineData("cover", UnitType.Percent, "cover.position")]
    [InlineData("temperature", UnitType.Celsius, "temperature")]
    [InlineData("humidity", UnitType.Percent, "humidity")]
    [InlineData("illuminance", UnitType.Lux, "illuminance")]
    [InlineData("brightness", UnitType.Lux, "illuminance")]
    [InlineData("pressure", UnitType.Hectopascals, "pressure")]
    [InlineData("battery", UnitType.Percent, "battery")]
    [InlineData("energy", UnitType.WattHours, "energy")]
    [InlineData("motion", UnitType.Detected, "motion")]
    [InlineData("contact", UnitType.OpenClosed, "contact")]
    [InlineData("presence", UnitType.Detected, "presence")]
    [InlineData("smoke", UnitType.Detected, "smoke")]
    [InlineData("tamper", UnitType.Detected, "tamper")]
    [InlineData("action", UnitType.Text, "button")]
    [InlineData("target_temp", UnitType.Celsius, "climate.target_temperature")]
    [InlineData("climate_mode", UnitType.Number, "climate.mode")]
    [InlineData("valve", UnitType.Percent, "climate.valve")]
    [InlineData("fan", UnitType.OnOff, "fan")]
    [InlineData("fan_speed", UnitType.Number, "fan.speed")]
    [InlineData("playback", UnitType.OnOff, "media.playback")]
    [InlineData("volume", UnitType.Percent, "media.volume")]
    [InlineData("mute", UnitType.OnOff, "media.mute")]
    [InlineData("track", UnitType.Action, "media.track")]
    [InlineData("now_playing", UnitType.Text, "media.now_playing")]
    [InlineData("zone", UnitType.Text, "media.source")]
    [InlineData("app_launch", UnitType.Number, "media.app")]
    [InlineData("camera", UnitType.Url, "camera.snapshot")]
    [InlineData("update", UnitType.Text, "update")]
    [InlineData("solarProduction", UnitType.Watts, "energy.solar_power")]
    [InlineData("gridPower", UnitType.Watts, "energy.grid_power")]
    [InlineData("consumption", UnitType.Watts, "energy.consumption_power")]
    [InlineData("batteryPower", UnitType.Watts, "energy.battery_power")]
    [InlineData("batteryCharge", UnitType.Percent, "energy.battery_level")]
    [InlineData("autarky", UnitType.Percent, "energy.autarky")]
    [InlineData("selfConsumption", UnitType.Percent, "energy.self_consumption")]
    [InlineData("outdoorTemperature", UnitType.Celsius, "temperature")]
    [InlineData("indoorHumidity", UnitType.Percent, "humidity")]
    [InlineData("windSpeed", UnitType.KilometersPerHour, "weather.wind_speed")]
    [InlineData("rainRate", UnitType.Millimeters, "weather.rain_rate")]
    [InlineData("uvIndex", UnitType.UvIndex, "weather.uv_index")]
    public void Type_IsResolvedFromTheWellKnownKey(string key, UnitType unit, string expectedType)
    {
        Assert.Equal(expectedType, CapabilityUpgrade.Upgrade(Cap(key, unit)).Type);
    }

    [Fact]
    public void Power_ResolvesByUnit()
    {
        Assert.Equal(CapabilityTypes.Power, CapabilityUpgrade.Upgrade(Cap("power", UnitType.Watts)).Type);
        Assert.Equal(CapabilityTypes.Power, CapabilityUpgrade.Upgrade(Cap("power", UnitType.Kilowatts)).Type);
        Assert.Equal(CapabilityTypes.Switch, CapabilityUpgrade.Upgrade(Cap("power", UnitType.OnOff, true)).Type);
    }

    [Fact]
    public void Brightness_IsOnlyIlluminance_WhenMeasuredInLux()
    {
        Assert.Equal(CapabilityTypes.Generic, CapabilityUpgrade.Upgrade(Cap("brightness", UnitType.Percent)).Type);
    }

    [Theory]
    [InlineData("vacuum.state")]
    [InlineData("vacuum.start")]
    [InlineData("vacuum.fanPower")]
    public void VacuumKeys_MapToThemselves(string key)
    {
        Assert.Equal(key, CapabilityUpgrade.Upgrade(Cap(key, UnitType.Text)).Type);
    }

    [Theory]
    [InlineData("someVendorThing", UnitType.Number, ValueKind.Numeric)]
    [InlineData("cameraState", UnitType.Text, ValueKind.String)]
    [InlineData("night_mode", UnitType.OnOff, ValueKind.Boolean)]
    public void UnknownKey_BecomesGeneric_WithTheShapeOfItsUnit(string key, UnitType unit, ValueKind expectedKind)
    {
        var up = CapabilityUpgrade.Upgrade(Cap(key, unit));

        Assert.Equal(CapabilityTypes.Generic, up.Type);
        Assert.Equal(expectedKind, up.Kind);
    }

    [Fact]
    public void Mode_AloneIsGeneric_ButFollowsItsSiblings()
    {
        var mode = new CapabilityDescriptor
        {
            Key = "mode", Label = "Mode", Unit = UnitType.Number, Commandable = true,
            Options = new List<CapabilityOption> { new(1, "One") },
        };

        Assert.Equal(CapabilityTypes.Generic, CapabilityUpgrade.Upgrade(mode).Type);

        var withLight = CapabilityUpgrade.UpgradeAll(new[] { Cap("light", UnitType.OnOff, true), mode });
        Assert.Equal(CapabilityTypes.Scene, withLight.Single(c => c.Key == "mode").Type);

        var withFan = CapabilityUpgrade.UpgradeAll(new[] { Cap("fan", UnitType.OnOff, true), Cap("light", UnitType.OnOff, true), mode });
        Assert.Equal(CapabilityTypes.FanMode, withFan.Single(c => c.Key == "mode").Type);
    }

    [Fact]
    public void ActionUnit_BecomesATrigger()
    {
        var up = CapabilityUpgrade.Upgrade(Cap("vacuum.dock", UnitType.Action, true));

        Assert.Equal(ValueKind.Trigger, up.Kind);
        Assert.Equal(ValueKind.Trigger, up.ValueKind);
    }

    [Fact]
    public void Options_MakeTheKindNumeric()
    {
        var up = CapabilityUpgrade.Upgrade(new CapabilityDescriptor
        {
            Key = "climate_mode", Label = "Mode", Unit = UnitType.Number, Commandable = true,
            Options = new List<CapabilityOption> { new(0, "Automatic"), new(1, "Comfort") },
        });

        Assert.Equal(ValueKind.Numeric, up.Kind);
        Assert.Equal(2, up.Options!.Count);
    }

    [Theory]
    [InlineData(UnitType.Celsius, ValueKind.Numeric)]
    [InlineData(UnitType.OnOff, ValueKind.Boolean)]
    [InlineData(UnitType.Text, ValueKind.String)]
    [InlineData(UnitType.Url, ValueKind.String)]
    public void Kind_FollowsTheUnit(UnitType unit, ValueKind expected)
    {
        Assert.Equal(expected, CapabilityUpgrade.Upgrade(Cap("x", unit)).Kind);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Light_WithoutFields_BecomesCompositeOnAndBrightness(bool commandable)
    {
        var up = CapabilityUpgrade.Upgrade(Cap("light", UnitType.OnOff, commandable));

        Assert.Equal(CapabilityTypes.Light, up.Type);
        Assert.Equal(ValueKind.Composite, up.Kind);
        Assert.Equal(new[] { "on", "brightness" }, up.Fields!.Select(f => f.Key));

        var on = up.Fields![0];
        Assert.Equal(ValueKind.Boolean, on.Kind);
        Assert.Equal(commandable, on.Commandable);

        var brightness = up.Fields![1];
        Assert.Equal(ValueKind.Numeric, brightness.Kind);
        Assert.Equal(UnitType.Percent, brightness.Unit);
        Assert.Equal(0, brightness.Min);
        Assert.Equal(100, brightness.Max);
        Assert.Equal(commandable, brightness.Commandable);
    }

    [Fact]
    public void DeclaredType_Kind_AndFields_AreNeverOverwritten()
    {
        var fields = new List<CapabilityField>
        {
            new() { Key = "on", Label = "On", Kind = ValueKind.Boolean, Commandable = true },
        };
        var declared = new CapabilityDescriptor
        {
            Key = "light", Label = "Light", Unit = UnitType.OnOff, Commandable = true,
            Type = "vendor.lamp", Kind = ValueKind.Composite, Fields = fields,
        };

        var up = CapabilityUpgrade.Upgrade(declared);

        Assert.Same(declared, up);
        Assert.Equal("vendor.lamp", up.Type);
        Assert.Same(fields, up.Fields);
    }

    [Fact]
    public void DeclaredType_IsKept_WhenOnlyTheKindIsMissing()
    {
        var up = CapabilityUpgrade.Upgrade(new CapabilityDescriptor
        {
            Key = "power", Label = "Power", Unit = UnitType.OnOff, Commandable = true, Type = CapabilityTypes.MediaPower,
        });

        Assert.Equal(CapabilityTypes.MediaPower, up.Type);
        Assert.Equal(ValueKind.Boolean, up.Kind);
    }

    [Fact]
    public void DeclaredKind_IsKept_WhenOnlyTheTypeIsMissing()
    {
        var up = CapabilityUpgrade.Upgrade(new CapabilityDescriptor
        {
            Key = "track", Label = "Track", Unit = UnitType.Action, Commandable = true,
            Kind = ValueKind.Enum, Values = new List<string> { "next", "previous" },
        });

        Assert.Equal(CapabilityTypes.MediaTrack, up.Type);
        Assert.Equal(ValueKind.Enum, up.Kind);
    }

    [Fact]
    public void DeclaredLightFields_AreKept()
    {
        var fields = new List<CapabilityField>
        {
            new() { Key = "on", Label = "On", Kind = ValueKind.Boolean, Commandable = true },
        };
        var up = CapabilityUpgrade.Upgrade(new CapabilityDescriptor
        {
            Key = "light", Label = "Light", Unit = UnitType.OnOff, Commandable = true, Fields = fields,
        });

        Assert.Equal(ValueKind.Composite, up.Kind);
        Assert.Same(fields, up.Fields);
    }

    [Fact]
    public void Upgrade_IsIdempotent()
    {
        var legacy = new[]
        {
            Cap("light", UnitType.OnOff, true), Cap("power", UnitType.Watts), Cap("vacuum.dock", UnitType.Action, true),
            Cap("whatever", UnitType.Text),
        };

        var once = CapabilityUpgrade.UpgradeAll(legacy);
        var twice = CapabilityUpgrade.UpgradeAll(once);

        Assert.All(once, c => Assert.True(CapabilityUpgrade.IsUpgraded(c)));
        // Nothing left to do: the very same instances come back.
        Assert.Equal(once.Count, twice.Count);
        for (var i = 0; i < once.Count; i++) Assert.Same(once[i], twice[i]);
    }

    [Fact]
    public void Upgrade_KeepsEverythingElse()
    {
        var up = CapabilityUpgrade.Upgrade(new CapabilityDescriptor
        {
            Key = "target_temp", Label = "Target", Unit = UnitType.Celsius, Commandable = true, Min = 5, Max = 30, Step = 0.5,
        });

        Assert.Equal("Target", up.Label);
        Assert.Equal(UnitType.Celsius, up.Unit);
        Assert.True(up.Commandable);
        Assert.Equal(5, up.Min);
        Assert.Equal(30, up.Max);
        Assert.Equal(0.5, up.Step);
    }
}
