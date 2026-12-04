using Vidar.Communication.Dreo;
using Vidar.Core.Capabilities;
using Xunit;

namespace Vidar.Communication.Dreo.Tests;

public class DreoModelRegistryTests
{
    [Fact]
    public void Resolve_AnyModel_IncludesFanAndLightCapabilities()
    {
        var profile = DreoModelRegistry.Resolve("DR-HCF001S");
        var keys = profile.Capabilities.Select(c => c.Key).ToHashSet();

        Assert.Contains("fan", keys);
        Assert.Contains("fan_speed", keys);
        Assert.Contains("mode", keys);
        Assert.Contains("light", keys);            // composite on/off + brightness
        Assert.Contains("light_color_temp", keys);
        // brightness is folded into the composite `light` capability, not a separate one.
        Assert.DoesNotContain("light_brightness", keys);
        // DR-HCF001S exposes no direction/reverse field, so the profile must not advertise one.
        Assert.DoesNotContain("direction", keys);
    }

    [Fact]
    public void Resolve_FanSpeed_IsCommandableNumberWithRange()
    {
        var speed = DreoModelRegistry.Resolve("DR-HCF001S")
            .Capabilities.Single(c => c.Key == "fan_speed");

        Assert.Equal("Number", speed.Unit);
        Assert.True(speed.Commandable);
        Assert.Equal(1d, speed.Min);
        Assert.Equal(12d, speed.Max);
    }

    [Fact]
    public void Resolve_Mode_IsCommandableEnumWithLabeledOptions()
    {
        var mode = DreoModelRegistry.Resolve("DR-HCF001S")
            .Capabilities.Single(c => c.Key == "mode");

        Assert.Equal("Number", mode.Unit);
        Assert.True(mode.Commandable);
        Assert.NotNull(mode.Options);
        Assert.Equal(4, mode.Options!.Count);
        Assert.Equal("Natural", mode.Options.Single(o => o.Value == 2).Label);
        Assert.Equal("Reverse", mode.Options.Single(o => o.Value == 4).Label);
    }

    [Fact]
    public void Descriptors_DeclareFanTypes_AndTheFanClass()
    {
        var caps = DreoModelRegistry.BuildDescriptors("DR-HCF001S").ToDictionary(c => c.Key);

        Assert.Equal(CapabilityTypes.Fan, caps["fan"].Type);
        Assert.Equal(CapabilityTypes.FanSpeed, caps["fan_speed"].Type);
        Assert.Equal(CapabilityTypes.FanMode, caps["mode"].Type);
        Assert.Equal(4, caps["mode"].Options!.Count);
        Assert.Equal(CapabilityTypes.LightColorTemperature, caps["light_color_temp"].Type);
        Assert.Equal(DeviceClasses.Fan, DreoModelRegistry.DeviceClass);
    }

    [Fact]
    public void Descriptors_Light_IsACompositeWithOnAndBrightness()
    {
        var light = DreoModelRegistry.BuildDescriptors("DR-HCF001S").Single(c => c.Key == "light");

        Assert.Equal(CapabilityTypes.Light, light.Type);
        Assert.Equal(ValueKind.Composite, light.Kind);
        Assert.Equal(new[] { "on", "brightness" }, light.Fields!.Select(f => f.Key));
        Assert.All(light.Fields!, f => Assert.True(f.Commandable));
        Assert.Equal(1, light.Fields![1].Min);
        Assert.Equal(100, light.Fields![1].Max);
        // List<T>, not a compiler-generated collection: it crosses the cluster with type names.
        Assert.IsType<List<CapabilityField>>(light.Fields);
    }

    [Fact]
    public void Descriptors_AcceptWhatTheUiSends()
    {
        var caps = CapabilityUpgrade.UpgradeAll(DreoModelRegistry.BuildDescriptors("DR-HCF001S"));

        Assert.True(CommandValidator.Check(caps, "fan", true).Ok);
        Assert.True(CommandValidator.Check(caps, "fan_speed", 12d).Ok);
        Assert.True(CommandValidator.Check(caps, "mode", 4d).Ok);
        Assert.False(CommandValidator.Check(caps, "mode", 5d).Ok);
        Assert.True(CommandValidator.Check(caps, "light", new Dictionary<string, object> { ["on"] = true }).Ok);
        Assert.True(CommandValidator.Check(caps, "light", new Dictionary<string, object> { ["brightness"] = 40d }).Ok);
        Assert.True(CommandValidator.Check(caps, "light_color_temp", 50d).Ok);
    }
}
