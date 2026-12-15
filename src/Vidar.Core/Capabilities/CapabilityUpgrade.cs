namespace Vidar.Core.Capabilities;

// Fills the gaps of descriptors that predate the semantic model (stored devices, workers built
// before it): semantic type from the well-known key, value shape from the unit, and the default
// field list of a `light`. Never touches anything a plugin declared. Idempotent, and returns the
// SAME instance when nothing had to change, so callers can detect "already upgraded" by reference.
public static class CapabilityUpgrade
{
    // Legacy key -> semantic type, for keys whose meaning does not depend on the unit.
    private static readonly Dictionary<string, string> KeyTypes = new(StringComparer.Ordinal)
    {
        ["switch"] = CapabilityTypes.Switch,
        ["light"] = CapabilityTypes.Light,
        ["light_color"] = CapabilityTypes.LightColor,
        ["light_white"] = CapabilityTypes.LightWhite,
        ["light_color_temp"] = CapabilityTypes.LightColorTemperature,
        ["dimmer"] = CapabilityTypes.Level,
        ["cover"] = CapabilityTypes.CoverPosition,

        ["temperature"] = CapabilityTypes.Temperature,
        ["humidity"] = CapabilityTypes.Humidity,
        ["illuminance"] = CapabilityTypes.Illuminance,
        ["pressure"] = CapabilityTypes.Pressure,
        ["battery"] = CapabilityTypes.Battery,
        ["energy"] = CapabilityTypes.Energy,

        ["motion"] = CapabilityTypes.Motion,
        ["contact"] = CapabilityTypes.Contact,
        ["presence"] = CapabilityTypes.Presence,
        ["smoke"] = CapabilityTypes.Smoke,
        ["tamper"] = CapabilityTypes.Tamper,
        ["action"] = CapabilityTypes.Button,

        ["target_temp"] = CapabilityTypes.ClimateTargetTemperature,
        ["climate_mode"] = CapabilityTypes.ClimateMode,
        ["valve"] = CapabilityTypes.ClimateValve,

        ["fan"] = CapabilityTypes.Fan,
        ["fan_speed"] = CapabilityTypes.FanSpeed,

        ["playback"] = CapabilityTypes.MediaPlayback,
        ["volume"] = CapabilityTypes.MediaVolume,
        ["mute"] = CapabilityTypes.MediaMute,
        ["track"] = CapabilityTypes.MediaTrack,
        ["now_playing"] = CapabilityTypes.MediaNowPlaying,
        ["zone"] = CapabilityTypes.MediaSource,
        ["app_launch"] = CapabilityTypes.MediaApp,

        ["camera"] = CapabilityTypes.CameraSnapshot,
        ["update"] = CapabilityTypes.Update,

        // E3/DC
        ["solarProduction"] = CapabilityTypes.EnergySolarPower,
        ["gridPower"] = CapabilityTypes.EnergyGridPower,
        ["consumption"] = CapabilityTypes.EnergyConsumptionPower,
        ["batteryPower"] = CapabilityTypes.EnergyBatteryPower,
        ["batteryCharge"] = CapabilityTypes.EnergyBatteryLevel,
        ["autarky"] = CapabilityTypes.EnergyAutarky,
        ["selfConsumption"] = CapabilityTypes.EnergySelfConsumption,

        // Ecowitt: plain sensor types where one exists, weather.<quantity> otherwise.
        ["outdoorTemperature"] = CapabilityTypes.Temperature,
        ["indoorTemperature"] = CapabilityTypes.Temperature,
        ["outdoorHumidity"] = CapabilityTypes.Humidity,
        ["indoorHumidity"] = CapabilityTypes.Humidity,
        ["pressureAbsolute"] = "weather.pressure_absolute",
        ["vaporPressureDeficit"] = "weather.vapor_pressure_deficit",
        ["windDirection"] = "weather.wind_direction",
        ["windSpeed"] = "weather.wind_speed",
        ["windGust"] = "weather.wind_gust",
        ["windGustMax"] = "weather.wind_gust_max",
        ["solarRadiation"] = "weather.solar_radiation",
        ["uvIndex"] = "weather.uv_index",
        ["rainRate"] = "weather.rain_rate",
        ["eventRain"] = "weather.rain_event",
        ["hourlyRain"] = "weather.rain_hourly",
        ["dailyRain"] = "weather.rain_daily",
        ["weeklyRain"] = "weather.rain_weekly",
        ["monthlyRain"] = "weather.rain_monthly",
        ["yearlyRain"] = "weather.rain_yearly",
        ["outdoorSensorBatteryLow"] = "weather.battery_low",
    };

    /// <summary>The semantic type a legacy key and unit stand for; <c>generic</c> when unknown.</summary>
    public static string InferType(string key, UnitType unit)
    {
        // `power` is watts on a meter and on/off on a TV: the unit decides.
        if (key == "power")
            return Units.KindOf(unit) == ValueKind.Boolean ? CapabilityTypes.Switch : CapabilityTypes.Power;
        // Loxone reports ambient light (lux) under `brightness`.
        if (key == "brightness" && unit == UnitType.Lux) return CapabilityTypes.Illuminance;
        // Vacuum keys are already namespaced: the key is the type.
        if (key.StartsWith(CapabilityTypes.VacuumPrefix, StringComparison.Ordinal)) return key;
        return KeyTypes.GetValueOrDefault(key, CapabilityTypes.Generic);
    }

    /// <summary>The shape an undeclared descriptor has, from its unit and options.</summary>
    public static ValueKind InferKind(CapabilityDescriptor d, string type)
    {
        if (d.Fields is not null) return ValueKind.Composite;
        if (d.Values is not null) return ValueKind.Enum;
        if (type == CapabilityTypes.Light) return ValueKind.Composite;
        if (d.Unit == UnitType.Action) return ValueKind.Trigger;
        if (d.Options is not null) return ValueKind.Numeric;
        return Units.KindOf(d.Unit);
    }

    /// <summary>What every light accepts: on/off and a brightness percent.</summary>
    public static List<CapabilityField> DefaultLightFields(bool commandable) => new List<CapabilityField>
    {
        new() { Key = "on", Label = "On", Kind = ValueKind.Boolean, Unit = UnitType.OnOff, Commandable = commandable },
        new()
        {
            Key = "brightness", Label = "Brightness", Kind = ValueKind.Numeric, Unit = UnitType.Percent,
            Commandable = commandable, Min = 0, Max = 100,
        },
    };

    public static CapabilityDescriptor Upgrade(CapabilityDescriptor d) => Upgrade(d, null);

    /// <summary>
    /// Upgrades a device's whole capability list. Besides the per-descriptor rules this resolves
    /// the one key whose meaning depends on its siblings: <c>mode</c> is a fan mode next to a fan
    /// and a scene (mood) next to a light.
    /// </summary>
    public static List<CapabilityDescriptor> UpgradeAll(IEnumerable<CapabilityDescriptor> capabilities)
    {
        var list = capabilities as IReadOnlyList<CapabilityDescriptor> ?? capabilities.ToList();
        var keys = new HashSet<string>(list.Select(c => c.Key), StringComparer.Ordinal);
        var result = new List<CapabilityDescriptor>(list.Count);
        foreach (var c in list)
        {
            string? contextual = null;
            if (c.Type is null && c.Key == "mode")
            {
                if (keys.Contains("fan") || keys.Contains("fan_speed")) contextual = CapabilityTypes.FanMode;
                else if (keys.Contains("light")) contextual = CapabilityTypes.Scene;
            }
            result.Add(Upgrade(c, contextual));
        }
        return result;
    }

    /// <summary>True when <see cref="Upgrade(CapabilityDescriptor)"/> would leave it untouched.</summary>
    public static bool IsUpgraded(CapabilityDescriptor d) =>
        d.Type is not null && d.Kind is not null
        && !(d.Type == CapabilityTypes.Light && d.Kind == ValueKind.Composite && d.Fields is null);

    private static CapabilityDescriptor Upgrade(CapabilityDescriptor d, string? contextualType)
    {
        if (IsUpgraded(d)) return d;

        var type = d.Type ?? contextualType ?? InferType(d.Key, d.Unit);
        var kind = d.Kind ?? InferKind(d, type);
        var fields = d.Fields;
        if (fields is null && type == CapabilityTypes.Light && kind == ValueKind.Composite)
            fields = DefaultLightFields(d.Commandable);

        return new CapabilityDescriptor
        {
            Key = d.Key,
            Label = d.Label,
            Unit = d.Unit,
            Commandable = d.Commandable,
            Min = d.Min,
            Max = d.Max,
            Options = d.Options,
            Type = type,
            Kind = kind,
            Step = d.Step,
            Values = d.Values,
            Fields = fields,
            History = d.History,
        };
    }
}
