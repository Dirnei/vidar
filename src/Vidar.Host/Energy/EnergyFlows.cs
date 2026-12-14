namespace Vidar.Host.Energy;

/// <summary>
/// The flows of an energy system in the one convention everything in the host uses:
/// <see cref="BatteryW"/> is positive while the battery charges, <see cref="GridW"/> is positive
/// while the house buys (import) and negative while it feeds in. Built only by
/// <see cref="EnergySystemSigns"/>.
/// </summary>
public sealed record EnergyFlows(
    double SolarW,
    double ConsumptionW,
    double BatteryW,
    double GridW,
    double? BatteryLevel);

/// <summary>A vehicle's charging values; null where the vehicle has not reported one.</summary>
public sealed record VehicleSnapshot(
    Guid DeviceId,
    string Name,
    bool? AtHome,
    bool? PluggedIn,
    bool? Charging,
    double? ChargePowerW,
    double? ChargeAmps,
    double? BatteryLevel,
    double? ChargeLimit)
{
    public bool ChargingAtHome => AtHome == true && Charging == true;
}
