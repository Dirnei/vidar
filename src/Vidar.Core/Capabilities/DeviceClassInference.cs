namespace Vidar.Core.Capabilities;

// Infers what kind of thing a device is from its capability TYPES (plus the UniFi `features`
// metadata), for integrations that do not declare a class. Capabilities are expected to be
// upgraded; an undeclared type is resolved from the key and unit on the fly.
public static class DeviceClassInference
{
    public static string Infer(IEnumerable<CapabilityDescriptor> capabilities,
        IReadOnlyDictionary<string, string>? metadata = null)
    {
        var types = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in CapabilityUpgrade.UpgradeAll(capabilities))
            types.Add(c.Type ?? CapabilityTypes.Generic);

        bool Has(string type) => types.Contains(type);
        bool HasPrefix(string prefix) => types.Any(t => t.StartsWith(prefix, StringComparison.Ordinal));

        if (Has(CapabilityTypes.CameraSnapshot)) return DeviceClasses.Camera;
        if (HasPrefix(CapabilityTypes.VacuumPrefix)) return DeviceClasses.Vacuum;
        if (HasPrefix(CapabilityTypes.MediaPrefix)) return DeviceClasses.MediaPlayer;
        if (HasPrefix(CapabilityTypes.VehiclePrefix)) return DeviceClasses.Vehicle;
        if (Has(CapabilityTypes.ClimateTargetTemperature)) return DeviceClasses.Climate;
        if (Has(CapabilityTypes.Fan) || HasPrefix(CapabilityTypes.FanPrefix)) return DeviceClasses.Fan;
        if (Has(CapabilityTypes.Light)) return DeviceClasses.Light;
        if (Has(CapabilityTypes.CoverPosition)) return DeviceClasses.Cover;
        if (Has(CapabilityTypes.Switch)) return DeviceClasses.Switch;
        if (Has(CapabilityTypes.Contact)) return DeviceClasses.ContactSensor;
        if (Has(CapabilityTypes.Motion)) return DeviceClasses.MotionSensor;
        if (Has(CapabilityTypes.Button)) return DeviceClasses.Remote;
        if (Has(CapabilityTypes.Presence)) return DeviceClasses.Presence;

        if (metadata is not null && metadata.TryGetValue("features", out var features))
        {
            if (features.Contains("switching", StringComparison.Ordinal)) return DeviceClasses.NetworkSwitch;
            if (features.Contains("routing", StringComparison.Ordinal)) return DeviceClasses.NetworkRouter;
            if (features.Contains("access_point", StringComparison.Ordinal)) return DeviceClasses.NetworkAccessPoint;
        }

        if (HasPrefix(CapabilityTypes.EnergyPrefix)) return DeviceClasses.EnergySystem;
        if (HasPrefix(CapabilityTypes.WeatherPrefix)) return DeviceClasses.WeatherStation;
        if (Has(CapabilityTypes.Power) || Has(CapabilityTypes.Energy)) return DeviceClasses.PowerMeter;
        if (Has(CapabilityTypes.Temperature) || Has(CapabilityTypes.Humidity)) return DeviceClasses.Sensor;

        return DeviceClasses.Unknown;
    }
}
