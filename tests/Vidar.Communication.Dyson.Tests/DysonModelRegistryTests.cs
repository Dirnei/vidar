using Vidar.Communication.Dyson;
using Vidar.Core.Capabilities;
using Xunit;

namespace Vidar.Communication.Dyson.Tests;

public class DysonModelRegistryTests
{
    [Theory]
    [InlineData("438", DysonFeature.Base)]
    [InlineData("438K", DysonFeature.Base)]
    [InlineData("527", DysonFeature.HotCool)]
    [InlineData("527K", DysonFeature.HotCool)]
    [InlineData("455", DysonFeature.HotCool)]
    [InlineData("358", DysonFeature.HumidifyCool)]
    [InlineData("358K", DysonFeature.HumidifyCool)]
    [InlineData("999-UNKNOWN", DysonFeature.Base)] // fallback
    public void Resolve_MapsProductTypeToFeature(string productType, DysonFeature expected)
    {
        Assert.Equal(expected, DysonModelRegistry.Resolve(productType).Feature);
    }

    [Fact]
    public void Resolve_HumidifyCool_IncludesHumidifierCapabilities()
    {
        var keys = DysonModelRegistry.Resolve("358K").Capabilities.Select(c => c.Key).ToHashSet();
        Assert.Contains("power", keys);
        Assert.Contains("fan_speed", keys);
        Assert.Contains("humidify", keys);
        Assert.Contains("target_humidity", keys);
        Assert.Contains("pm25", keys);
    }

    [Fact]
    public void Resolve_BaseModel_HasNoHeatOrHumidify()
    {
        var keys = DysonModelRegistry.Resolve("438").Capabilities.Select(c => c.Key).ToHashSet();
        Assert.DoesNotContain("humidify", keys);
        Assert.DoesNotContain("heat", keys);
    }

    [Fact]
    public void Descriptors_DeclareFanTypes_AndTheFanClass()
    {
        var caps = DysonModelRegistry.BuildDescriptors("527K").ToDictionary(c => c.Key);

        Assert.Equal(CapabilityTypes.Fan, caps["power"].Type);
        Assert.Equal(CapabilityTypes.FanSpeed, caps["fan_speed"].Type);
        Assert.Equal(CapabilityTypes.FanMode, caps["auto"].Type);
        Assert.Equal(CapabilityTypes.FanMode, caps["night_mode"].Type);
        Assert.Equal(CapabilityTypes.ClimateTargetTemperature, caps["target_temperature"].Type);
        Assert.Equal(DeviceClasses.Fan, DysonModelRegistry.DeviceClass);

        // Undeclared ones resolve through the platform upgrade.
        var upgraded = CapabilityUpgrade.UpgradeAll(caps.Values).ToDictionary(c => c.Key);
        Assert.Equal(CapabilityTypes.Temperature, upgraded["temperature"].Type);
        Assert.Equal(CapabilityTypes.Humidity, upgraded["humidity"].Type);
        Assert.Equal(CapabilityTypes.Generic, upgraded["pm25"].Type);
        Assert.Equal(ValueKind.Boolean, upgraded["power"].Kind);
        Assert.Equal(ValueKind.Numeric, upgraded["fan_speed"].Kind);
    }

    [Fact]
    public void Descriptors_AcceptWhatTheGenericControlsSend()
    {
        var caps = CapabilityUpgrade.UpgradeAll(DysonModelRegistry.BuildDescriptors("358K"));

        Assert.True(CommandValidator.Check(caps, "power", true).Ok);
        Assert.True(CommandValidator.Check(caps, "fan_speed", 5d).Ok);
        Assert.True(CommandValidator.Check(caps, "oscillation", false).Ok);
        Assert.True(CommandValidator.Check(caps, "target_humidity", 50d).Ok);
        Assert.Equal(CommandValidator.OutOfRange, CommandValidator.Check(caps, "target_humidity", 90d).Code);
        Assert.Equal(CommandValidator.NotCommandable, CommandValidator.Check(caps, "pm25", 1d).Code);
    }

    [Theory]
    [InlineData("N223", false)]
    [InlineData("276", false)]
    [InlineData("277", false)]
    [InlineData("358K", true)]
    public void IsSupported_ExcludesRobots(string productType, bool expected)
    {
        Assert.Equal(expected, DysonModelRegistry.IsSupported(productType));
    }
}
