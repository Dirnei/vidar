using System.Text.Json;
using System.Text.Json.Serialization;
using Vidar.Core.Wire;

namespace Vidar.Communication.Dyson;

public static class DysonCommandBuilder
{
    private sealed record StateSet(
        [property: JsonPropertyName("msg")] string Msg,
        [property: JsonPropertyName("time")] string Time,
        [property: JsonPropertyName("mode-reason")] string ModeReason,
        [property: JsonPropertyName("data")] Dictionary<string, string> Data);

    public static string? Build(string capabilityKey, CapabilityValue value, DateTimeOffset now)
    {
        var data = capabilityKey switch
        {
            "power" => Field("fpwr", OnOff(value)),
            "auto" => Field("auto", OnOff(value)),
            "night_mode" => Field("nmod", OnOff(value)),
            "oscillation" => Field("oson", OnOff(value)),
            "continuous_monitoring" => Field("rhtm", OnOff(value)),
            "heat" => Field("hmod", IsTrue(value) ? "HEAT" : "OFF"),
            "humidify" => Field("hume", IsTrue(value) ? "HUMD" : "OFF"),
            "auto_humidify" => Field("haut", OnOff(value)),
            "fan_speed" => Field("fnsp", Padded(value, 1, 10)),
            "target_humidity" => Field("humt", Padded(value, 30, 70)),
            "target_temperature" => Field("hmax", Kelvin(value)),
            _ => null,
        };
        if (data is null) return null;

        return JsonSerializer.Serialize(new StateSet(
            "STATE-SET",
            now.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
            "LAPP",
            data));
    }

    private static Dictionary<string, string> Field(string k, string v) => new() { [k] = v };

    private static bool IsTrue(CapabilityValue v) => v.TryGetBoolean(out var b) && b;

    // A boolean, or a text that reads as one; anything else is off.
    private static string OnOff(CapabilityValue v)
    {
        if (v.TryGetBoolean(out var b)) return b ? "ON" : "OFF";
        return v.TryGetText(out var s) && bool.TryParse(s, out var parsed) && parsed ? "ON" : "OFF";
    }

    // A number (rounded), or a text that reads as a whole number; 0 for anything else.
    private static int ToInt(CapabilityValue v) =>
        v.AsInt32() ?? (v.TryGetText(out var s) && int.TryParse(s, out var p) ? p : 0);

    private static string Padded(CapabilityValue v, int min, int max) =>
        Math.Clamp(ToInt(v), min, max).ToString("D4");

    // Heat target: Dyson expects Kelvin tenths as a 4-digit string.
    private static string Kelvin(CapabilityValue v) =>
        ((int)Math.Round((ToInt(v) + 273.15) * 10)).ToString("D4");
}
