using Vidar.Core.Capabilities;
using Vidar.Core.Model;

namespace Vidar.Host.Tests.Energy;

/// <summary>
/// Fake devices for the energy tests. Their capability keys are deliberately none that an
/// integration uses: the host must find everything by device class and capability type.
/// </summary>
public static class EnergyFakes
{
    public static DeviceConfiguration EnergySystem(Guid? id = null, string communicationType = "fake-energy") => new()
    {
        Id = id ?? Guid.NewGuid(),
        Name = "Power station",
        CommunicationType = communicationType,
        NativeId = "energy-1",
        DeviceClass = DeviceClasses.EnergySystem,
        Capabilities =
        [
            new CapabilityDescriptor { Key = "pv", Label = "Solar", Unit = UnitType.Watts, Type = CapabilityTypes.EnergySolarPower },
            new CapabilityDescriptor { Key = "home", Label = "Consumption", Unit = UnitType.Watts, Type = CapabilityTypes.EnergyConsumptionPower },
            new CapabilityDescriptor { Key = "bat", Label = "Battery", Unit = UnitType.Watts, Type = CapabilityTypes.EnergyBatteryPower },
            new CapabilityDescriptor { Key = "net", Label = "Grid", Unit = UnitType.Watts, Type = CapabilityTypes.EnergyGridPower },
            new CapabilityDescriptor { Key = "soc", Label = "Battery level", Unit = UnitType.Percent, Type = CapabilityTypes.EnergyBatteryLevel },
        ],
    };

    public static Dictionary<string, object?> EnergyState(
        double solar, double consumption, double battery = 0, double grid = 0, double level = 50) => new()
    {
        ["pv"] = solar, ["home"] = consumption, ["bat"] = battery, ["net"] = grid, ["soc"] = level,
    };

    public static DeviceConfiguration Vehicle(string name, Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(),
        Name = name,
        CommunicationType = "fake-car",
        NativeId = name,
        DeviceClass = DeviceClasses.Vehicle,
        Capabilities =
        [
            new CapabilityDescriptor { Key = "soc", Label = "Charge level", Unit = UnitType.Percent, Type = CapabilityTypes.VehicleBatteryLevel },
            new CapabilityDescriptor { Key = "is_charging", Label = "Charging", Unit = UnitType.OnOff, Commandable = true, Type = CapabilityTypes.VehicleCharging },
            new CapabilityDescriptor { Key = "kw", Label = "Charge power", Unit = UnitType.Kilowatts, Type = CapabilityTypes.VehicleChargePower },
            new CapabilityDescriptor { Key = "current", Label = "Charging current", Unit = UnitType.Number, Commandable = true, Min = 5, Max = 48, Type = CapabilityTypes.VehicleChargeCurrent },
            new CapabilityDescriptor { Key = "target", Label = "Charge limit", Unit = UnitType.Percent, Type = CapabilityTypes.VehicleChargeLimit },
            new CapabilityDescriptor { Key = "cable", Label = "Plugged in", Unit = UnitType.OnOff, Type = CapabilityTypes.VehiclePluggedIn },
            new CapabilityDescriptor { Key = "here", Label = "At home", Unit = UnitType.OnOff, Type = CapabilityTypes.VehicleAtHome },
        ],
    };

    public static Dictionary<string, object?> VehicleState(
        bool atHome = true, bool pluggedIn = false, bool charging = false, double? powerKw = null, double? amps = null,
        double level = 41, double limit = 80)
    {
        var state = new Dictionary<string, object?>
        {
            ["here"] = atHome, ["cable"] = pluggedIn, ["is_charging"] = charging, ["soc"] = level, ["target"] = limit,
        };
        if (powerKw is { } kw) state["kw"] = kw;
        if (amps is { } a) state["current"] = a;
        return state;
    }

    public static DeviceState Stored(Guid deviceId, Dictionary<string, object?> state, bool online = true) => new()
    {
        DeviceId = deviceId,
        States = state.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value!),
        LastUpdated = DateTime.UtcNow,
        Online = online,
    };
}
