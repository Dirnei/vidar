using System.Globalization;
using Vidar.Core.Capabilities;
using Vidar.Core.Model;
using Vidar.Host.Api;

namespace Vidar.Host.Energy;

/// <summary>
/// Finds an energy system and a vehicle by device class and reads their values by capability
/// type, so that nothing in the host knows an integration's capability keys.
/// </summary>
public static class EnergyDeviceReader
{
    public static bool IsEnergySystem(DeviceConfiguration device) =>
        DeviceClassResolver.Resolve(device) == DeviceClasses.EnergySystem
        && Capability(device, CapabilityTypes.EnergySolarPower) is not null
        && Capability(device, CapabilityTypes.EnergyConsumptionPower) is not null;

    public static bool IsVehicle(DeviceConfiguration device) =>
        DeviceClassResolver.Resolve(device) == DeviceClasses.Vehicle;

    /// <summary>
    /// The inverter limit the user set for an energy system, in watts. The setting is text in
    /// kilowatts; missing, not a number or not above zero gives the default.
    /// </summary>
    public static int InverterLimitW(DeviceConfiguration device)
    {
        if (device.Settings.TryGetValue(EnergySystemSettings.InverterLimitKw, out var raw)
            && double.TryParse(raw?.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var kilowatts)
            && double.IsFinite(kilowatts) && kilowatts > 0)
            return (int)Math.Round(kilowatts * 1000);
        return EnergySystemSettings.DefaultInverterLimitW;
    }

    public static CapabilityDescriptor? Capability(DeviceConfiguration device, string type) =>
        device.Capabilities.FirstOrDefault(c => c.Type == type);

    /// <param name="state">The device's state by capability key.</param>
    public static EnergyFlows? ReadFlows(DeviceConfiguration device, IReadOnlyDictionary<string, object?> state) =>
        EnergySystemSigns.ToFlows(
            Watts(device, state, CapabilityTypes.EnergySolarPower),
            Watts(device, state, CapabilityTypes.EnergyConsumptionPower),
            Watts(device, state, CapabilityTypes.EnergyBatteryPower),
            Watts(device, state, CapabilityTypes.EnergyGridPower),
            Number(device, state, CapabilityTypes.EnergyBatteryLevel));

    public static VehicleSnapshot ReadVehicle(DeviceConfiguration device, IReadOnlyDictionary<string, object?> state) =>
        new(device.Id,
            device.Name,
            AtHome: Flag(device, state, CapabilityTypes.VehicleAtHome),
            PluggedIn: Flag(device, state, CapabilityTypes.VehiclePluggedIn),
            Charging: Flag(device, state, CapabilityTypes.VehicleCharging),
            ChargePowerW: Watts(device, state, CapabilityTypes.VehicleChargePower),
            ChargeAmps: Number(device, state, CapabilityTypes.VehicleChargeCurrent),
            BatteryLevel: Number(device, state, CapabilityTypes.VehicleBatteryLevel),
            ChargeLimit: Number(device, state, CapabilityTypes.VehicleChargeLimit));

    /// <summary>The factor that turns a power capability's values into watts.</summary>
    public static double WattsFactor(CapabilityDescriptor capability) =>
        capability.Unit == UnitType.Kilowatts ? 1000 : 1;

    private static double? Watts(DeviceConfiguration device, IReadOnlyDictionary<string, object?> state, string type) =>
        Capability(device, type) is { } capability && state.TryGetValue(capability.Key, out var value) && TryNumber(value, out var number)
            ? number * WattsFactor(capability)
            : null;

    private static double? Number(DeviceConfiguration device, IReadOnlyDictionary<string, object?> state, string type) =>
        Capability(device, type) is { } capability && state.TryGetValue(capability.Key, out var value) && TryNumber(value, out var number)
            ? number
            : null;

    private static bool? Flag(DeviceConfiguration device, IReadOnlyDictionary<string, object?> state, string type) =>
        Capability(device, type) is { } capability && state.TryGetValue(capability.Key, out var value) && TryFlag(value, out var flag)
            ? flag
            : null;

    // Stored values are plain: a bool, a string, or a number in whichever numeric type the
    // capability is stored with.
    public static bool TryNumber(object? value, out double number)
    {
        switch (value)
        {
            case double d when double.IsFinite(d): number = d; return true;
            case int i: number = i; return true;
            case long l: number = l; return true;
            case float f when float.IsFinite(f): number = f; return true;
            case decimal m: number = (double)m; return true;
            case string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed):
                number = parsed; return true;
            default: number = 0; return false;
        }
    }

    public static bool TryFlag(object? value, out bool flag)
    {
        switch (value)
        {
            case bool b: flag = b; return true;
            case string s when bool.TryParse(s, out var parsed): flag = parsed; return true;
            default:
                if (TryNumber(value, out var number)) { flag = number != 0; return true; }
                flag = false; return false;
        }
    }
}
