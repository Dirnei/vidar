using System.Text.Json;

namespace Vidar.Communication.Zigbee2Mqtt;

// Translates a composite `light` command (an object of the fields the descriptor declares) into
// the zigbee2mqtt /set payload. Only the fields present are sent, so the rest stay unchanged.
public static class Zigbee2MqttLightPayload
{
    private static readonly string[] FieldKeys = ["on", "brightness", "color_temp", "color_h", "color_s"];

    /// <summary>True when the object carries at least one light field (and is not a raw z2m payload).</summary>
    public static bool IsFieldCommand(IReadOnlyDictionary<string, object> fields) =>
        FieldKeys.Any(fields.ContainsKey);

    public static string? Build(IReadOnlyDictionary<string, object> fields)
    {
        var payload = new Dictionary<string, object>();

        if (fields.TryGetValue("on", out var on) && on is bool isOn)
            payload["state"] = isOn ? "ON" : "OFF";

        // Vidar brightness is a percent; zigbee2mqtt's is 0..254.
        if (fields.TryGetValue("brightness", out var br) && Number(br) is { } brightness)
            payload["brightness"] = (int)(Math.Clamp(brightness, 0, 100) / 100.0 * 254.0);

        if (fields.TryGetValue("color_temp", out var ct) && Number(ct) is { } colorTemp)
            payload["color_temp"] = (int)Math.Round(colorTemp);

        var color = new Dictionary<string, object>();
        if (fields.TryGetValue("color_h", out var h) && Number(h) is { } hue) color["hue"] = hue;
        if (fields.TryGetValue("color_s", out var s) && Number(s) is { } saturation) color["saturation"] = saturation;
        if (color.Count > 0) payload["color"] = color;

        return payload.Count == 0 ? null : JsonSerializer.Serialize(payload);
    }

    private static double? Number(object value) => value switch
    {
        double d => d,
        long l => l,
        int i => i,
        float f => f,
        _ => null,
    };
}
