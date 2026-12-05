using System.Text.Json;
using Vidar.Core.Wire;

namespace Vidar.Communication.Dreo;

// Builds the Dreo control `params` object for a capability command. Emits params only;
// the dreo2mqtt sidecar wraps it in {"devicesn","method":"control","params","timestamp"}.
public static class DreoCommandBuilder
{
    public static string? Build(string capabilityKey, CapabilityValue value)
    {
        object? param = capabilityKey switch
        {
            // Control keys mirror the live device's state fields (see DreoStateMapper).
            "fan" => new Dictionary<string, object> { ["fanon"] = ToBool(value) },
            "fan_speed" => new Dictionary<string, object> { ["windlevel"] = ToInt(value) },
            "mode" => new Dictionary<string, object> { ["mode"] = ToInt(value) },
            // Composite light card sends a bool for on/off and a number for brightness.
            "light" => BuildLight(value),
            "light_color_temp" => new Dictionary<string, object> { ["colortemp"] = ToInt(value) },
            _ => null,
        };
        return param is null ? null : JsonSerializer.Serialize(param);
    }

    private static object? BuildLight(CapabilityValue value)
    {
        // The API sends a light command as an object of fields; only the fields present are set.
        // The scalar branches below are no longer reachable through it.
        if (value.Kind == CapabilityValueKind.Object)
        {
            var result = new Dictionary<string, object>();
            if (value.TryGetField("on", out var on) && on.TryGetBoolean(out var lightOn)) result["lighton"] = lightOn;
            if (value.TryGetField("brightness", out var br) && br.AsInt32() is { } percent)
                result["brightness"] = Math.Clamp(percent, 1, 100);
            return result.Count == 0 ? null : result;
        }
        if (value.TryGetBoolean(out var b)) return new Dictionary<string, object> { ["lighton"] = b };
        if (value.TryGetText(out var s))
        {
            if (bool.TryParse(s, out var sb)) return new Dictionary<string, object> { ["lighton"] = sb };
            if (double.TryParse(s, out var sd))
                return new Dictionary<string, object> { ["brightness"] = Math.Clamp((int)Math.Round(sd), 1, 100) };
            return null;
        }
        // numeric -> brightness (Dreo brightness range is 1..100)
        return new Dictionary<string, object> { ["brightness"] = Math.Clamp(ToInt(value), 1, 100) };
    }

    // A boolean, a text that reads as one, or a number other than zero.
    private static bool ToBool(CapabilityValue v)
    {
        if (v.TryGetBoolean(out var b)) return b;
        if (v.TryGetText(out var s) && bool.TryParse(s, out var parsed)) return parsed;
        return v.TryGetNumber(out var d) && d != 0;
    }

    // A number (rounded), or a text that reads as a whole number; 0 for anything else.
    private static int ToInt(CapabilityValue v) =>
        v.AsInt32() ?? (v.TryGetText(out var s) && int.TryParse(s, out var n) ? n : 0);
}
