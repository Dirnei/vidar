using Vidar.Core.Capabilities;

namespace Vidar.Communication.E3dc;

// The capability set of an E3/DC home power station: all read-only energy flows and ratios.
public static class E3dcCapabilities
{
    public const string DeviceClass = DeviceClasses.EnergySystem;

    // Not in the well-known catalogue: power drawn by additional (external) sources.
    public const string AdditionalPowerType = "energy.additional_power";

    public static List<CapabilityDescriptor> Build() => new List<CapabilityDescriptor>
    {
        new() { Key = "solarProduction", Label = "Solar Production", Unit = UnitType.Watts, Type = CapabilityTypes.EnergySolarPower },
        new() { Key = "gridPower", Label = "Grid Power", Unit = UnitType.Watts, Type = CapabilityTypes.EnergyGridPower },
        new() { Key = "consumption", Label = "Consumption", Unit = UnitType.Watts, Type = CapabilityTypes.EnergyConsumptionPower },
        new() { Key = "batteryCharge", Label = "Battery Charge", Unit = UnitType.Percent, Min = 0, Max = 100, Type = CapabilityTypes.EnergyBatteryLevel },
        new() { Key = "batteryPower", Label = "Battery Power", Unit = UnitType.Watts, Type = CapabilityTypes.EnergyBatteryPower },
        new() { Key = "additionalPower", Label = "Additional Power", Unit = UnitType.Watts, Type = AdditionalPowerType },
        new() { Key = "autarky", Label = "Autarky", Unit = UnitType.Percent, Min = 0, Max = 100, Type = CapabilityTypes.EnergyAutarky },
        new() { Key = "selfConsumption", Label = "Self Consumption", Unit = UnitType.Percent, Min = 0, Max = 100, Type = CapabilityTypes.EnergySelfConsumption },
    };
}
