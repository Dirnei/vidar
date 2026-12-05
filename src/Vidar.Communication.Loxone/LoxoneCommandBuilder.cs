using System.Globalization;
using Vidar.Core.Wire;

namespace Vidar.Communication.Loxone;

// Emits the logical command for a control; the loxone2mqtt sidecar wraps it into the WS command
// URL (jdev/sps/io/<uuid>/<command>). Vendor-envelope-free (mirrors DreoCommandBuilder).
public static class LoxoneCommandBuilder
{
    public static string? Build(string capabilityKey, CapabilityValue value) => capabilityKey switch
    {
        "switch" => ToBool(value) ? "on" : "off",
        "light" => BuildLight(value),
        // Loxone selects a LightControllerV2 mood via changeTo/<id>. Emit the full verb here so the
        // sidecar's command_url passes it straight through (the slash disambiguates it from a bare
        // brightness percent).
        "mode" => $"changeTo/{ToInt(value)}",
        // RGBW/tunable-white channels + climate. The sidecar converts these normalized verbs to
        // the real Loxone commands (hsv(...)/temp(...)/setpoint). target_temp keeps a decimal.
        "light_color" => $"color/{ToHex(value)}",
        "light_white" => $"white/{Math.Clamp(ToInt(value), 0, 100).ToString(CultureInfo.InvariantCulture)}",
        "light_color_temp" => $"temp/{ToInt(value).ToString(CultureInfo.InvariantCulture)}",
        "target_temp" => $"settemp/{ToDouble(value).ToString(CultureInfo.InvariantCulture)}",
        "climate_mode" => $"climatemode/{ToInt(value)}",
        _ => null,
    };

    // Composite light: a bool toggles on/off; a number is a brightness percent (0..100).
    private static string? BuildLight(CapabilityValue value)
    {
        // The API sends a light command as an object of fields. One Loxone verb per command:
        // off wins, a brightness (which also switches on) comes before a bare on.
        if (value.Kind == CapabilityValueKind.Object)
        {
            var on = value.TryGetField("on", out var o) && o.TryGetBoolean(out var ob) ? ob : (bool?)null;
            if (on == false) return "off";
            if (value.TryGetField("brightness", out var br) && br.AsInt32() is { } percent)
                return Math.Clamp(percent, 0, 100).ToString(CultureInfo.InvariantCulture);
            return on == true ? "on" : null;
        }
        if (value.TryGetBoolean(out var b)) return b ? "on" : "off";
        if (value.TryGetText(out var s) && bool.TryParse(s, out var sb)) return sb ? "on" : "off";
        return Math.Clamp(ToInt(value), 0, 100).ToString(CultureInfo.InvariantCulture);
    }

    // A boolean, a text that reads as one, or a number other than zero.
    private static bool ToBool(CapabilityValue v)
    {
        if (v.TryGetBoolean(out var b)) return b;
        if (v.TryGetText(out var s) && bool.TryParse(s, out var parsed)) return parsed;
        return v.TryGetNumber(out var d) && d != 0;
    }

    private static int ToInt(CapabilityValue v) => (int)Math.Round(ToDouble(v));

    // A number, or a text that reads as one; 0 for anything else.
    private static double ToDouble(CapabilityValue v)
    {
        if (v.TryGetNumber(out var d)) return d;
        return v.TryGetText(out var s) && double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0;
    }

    // Color arrives as a hex string ("#RRGGBB"); pass it through normalized (uppercase, leading #).
    private static string ToHex(CapabilityValue v)
    {
        var s = v.TryGetText(out var text) ? text : "";
        s = s.Trim();
        if (!s.StartsWith('#')) s = "#" + s;
        return s.ToUpperInvariant();
    }
}
