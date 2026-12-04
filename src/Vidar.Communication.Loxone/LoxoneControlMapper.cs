using Vidar.Core.Capabilities;

namespace Vidar.Communication.Loxone;

// Maps a Loxone control to Vidar capabilities. Present-fields: unsupported types return [] and
// the caller skips them.
public static class LoxoneControlMapper
{
    public static List<CapabilityDescriptor> Map(LoxoneControl c) => c.Type switch
    {
        // Generic on/off relay (not necessarily lighting) -> `switch`, matching Shelly/Zigbee.
        "Switch" or "Pushbutton" =>
        [
            new CapabilityDescriptor { Key = "switch", Label = "Switch", Unit = UnitType.OnOff, Commandable = true },
        ],

        // Composite light: value {on, brightness}.
        "Dimmer" =>
        [
            Light(),
        ],

        // A lighting controller: on/off master (no brightness of its own) -> `light`, plus a scene
        // (mood) picker. `light` (not `power`) because it drives a lighting load, like a Dimmer.
        "LightControllerV2" =>
        [
            Light(),
            new CapabilityDescriptor
            {
                Key = "mode", Label = "Scene", Unit = UnitType.Number, Commandable = true,
                Type = CapabilityTypes.Scene,
                Options = c.Moods.Select(m => new CapabilityOption(m.Id, m.Name)).ToList(),
            },
        ],

        "PresenceDetector" =>
        [
            new CapabilityDescriptor { Key = "presence", Label = "Presence", Unit = UnitType.Detected },
            // Ambient light in lux, not a lamp's brightness.
            new CapabilityDescriptor { Key = "brightness", Label = "Brightness", Unit = UnitType.Lux, Type = CapabilityTypes.Illuminance },
        ],

        "SmokeAlarm" =>
        [
            new CapabilityDescriptor { Key = "smoke", Label = "Smoke", Unit = UnitType.Detected },
            new CapabilityDescriptor { Key = "battery", Label = "Battery", Unit = UnitType.Percent, Min = 0, Max = 100 },
            new CapabilityDescriptor { Key = "tamper", Label = "Tamper", Unit = UnitType.Detected },
        ],

        "Touch" =>
        [
            new CapabilityDescriptor { Key = "action", Label = "Action", Unit = UnitType.Text },
        ],

        // RGBW dimmer (sidecar-normalized from ColorPickerV2 in RGBW mode): composite light +
        // an RGB color (hex) + a separate white channel.
        "ColorPickerRGBW" =>
        [
            Light(),
            new CapabilityDescriptor { Key = "light_color", Label = "Color", Unit = UnitType.Text, Commandable = true, Type = CapabilityTypes.LightColor },
            new CapabilityDescriptor { Key = "light_white", Label = "White", Unit = UnitType.Percent, Commandable = true, Min = 0, Max = 100, Type = CapabilityTypes.LightWhite },
        ],

        // Tunable-white dimmer (sidecar-normalized): composite light + color temperature (Kelvin).
        "ColorPickerTunableWhite" =>
        [
            Light(),
            new CapabilityDescriptor { Key = "light_color_temp", Label = "Color Temperature", Unit = UnitType.Number, Commandable = true, Min = 2700, Max = 6500, Type = CapabilityTypes.LightColorTemperature },
        ],

        // Intelligent Room Controller + valve actuators ("Stellmotoren"). climate_mode is a
        // distinct key (NOT `mode`) so its command doesn't collide with LightControllerV2 moods.
        "RoomControllerV2" =>
        [
            new CapabilityDescriptor { Key = "temperature", Label = "Temperature", Unit = UnitType.Celsius },
            new CapabilityDescriptor { Key = "target_temp", Label = "Target", Unit = UnitType.Celsius, Commandable = true, Min = 5, Max = 30, Step = 0.5, Type = CapabilityTypes.ClimateTargetTemperature },
            new CapabilityDescriptor
            {
                Key = "climate_mode", Label = "Mode", Unit = UnitType.Number, Commandable = true,
                Type = CapabilityTypes.ClimateMode,
                // .ToList() rather than a collection expression: `[...]` compiles to the
                // compiler-generated <>z__ReadOnlyArray<T>, which lives in THIS assembly.
                // Newtonsoft writes that into $type, and the host - which has no reference
                // to Vidar.Communication.Loxone - then fails to deserialize the whole
                // registration message ("Could not load assembly").
                Options = new List<CapabilityOption>
                {
                    new(0, "Automatic"), new(1, "Comfort"), new(2, "Economy"), new(3, "Off"),
                },
            },
            new CapabilityDescriptor { Key = "valve", Label = "Valve", Unit = UnitType.Percent, Min = 0, Max = 100, Type = CapabilityTypes.ClimateValve },
        ],

        _ => [],
    };

    // What kind of device a control is; null for unsupported types (the platform then infers).
    public static string? DeviceClass(LoxoneControl c) => c.Type switch
    {
        "Switch" or "Pushbutton" => DeviceClasses.Switch,
        "Dimmer" or "LightControllerV2" or "ColorPickerRGBW" or "ColorPickerTunableWhite" => DeviceClasses.Light,
        "PresenceDetector" => DeviceClasses.MotionSensor,
        "SmokeAlarm" => DeviceClasses.Sensor,
        "Touch" => DeviceClasses.Remote,
        "RoomControllerV2" => DeviceClasses.Climate,
        _ => null,
    };

    // Every Loxone light switches and dims: a Dimmer directly, a LightControllerV2 through its
    // masterValue, the colour pickers through their brightness. Colour, white and colour
    // temperature stay the separate sibling capabilities light_color / light_white /
    // light_color_temp (colour temperature in Kelvin).
    private static CapabilityDescriptor Light() => new()
    {
        Key = "light", Label = "Light", Unit = UnitType.OnOff, Commandable = true,
        Type = CapabilityTypes.Light, Kind = ValueKind.Composite,
        Fields = CapabilityUpgrade.DefaultLightFields(commandable: true),
    };
}
