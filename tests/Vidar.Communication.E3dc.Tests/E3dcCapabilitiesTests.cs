using E3dc;
using Vidar.Communication.E3dc;
using Vidar.Core.Capabilities;

namespace Vidar.Communication.E3dc.Tests;

public sealed class E3dcCapabilitiesTests
{
    [Fact]
    public void Class_is_energy_system()
    {
        Assert.Equal(DeviceClasses.EnergySystem, E3dcCapabilities.DeviceClass);
        Assert.Equal(DeviceClasses.EnergySystem, DeviceClassInference.Infer(E3dcCapabilities.Build()));
    }

    [Theory]
    [InlineData("solarProduction", "energy.solar_power")]
    [InlineData("gridPower", "energy.grid_power")]
    [InlineData("consumption", "energy.consumption_power")]
    [InlineData("batteryPower", "energy.battery_power")]
    [InlineData("batteryCharge", "energy.battery_level")]
    [InlineData("autarky", "energy.autarky")]
    [InlineData("selfConsumption", "energy.self_consumption")]
    [InlineData("additionalPower", "energy.additional_power")]
    public void Energy_types_are_declared(string key, string type)
    {
        Assert.Equal(type, E3dcCapabilities.Build().Single(c => c.Key == key).Type);
    }

    [Fact]
    public void Everything_is_a_read_only_number()
    {
        var caps = CapabilityUpgrade.UpgradeAll(E3dcCapabilities.Build());

        Assert.All(caps, c => Assert.False(c.Commandable));
        Assert.All(caps, c => Assert.Equal(ValueKind.Numeric, c.Kind));
    }

    [Fact]
    public void Every_reported_state_key_has_a_descriptor()
    {
        var snapshot = new EmsPowerSnapshot(
            PvWatts: 3500, BatteryWatts: -1000, GridWatts: -500, HomeWatts: 2000, AdditionalWatts: 0,
            Soc: 75.5f, Autarky: 90.0f, SelfConsumption: 85.0f);
        var keys = E3dcCapabilities.Build().Select(c => c.Key).ToHashSet();

        Assert.All(E3dcStateMapper.MapSnapshot(Guid.NewGuid(), snapshot), u => Assert.Contains(u.CapabilityKey, keys));
    }
}
