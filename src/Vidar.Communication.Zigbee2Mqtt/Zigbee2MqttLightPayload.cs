using System.Text.Json;
using Vidar.Core.Wire;

namespace Vidar.Communication.Zigbee2Mqtt;

// Translates a composite `light` command (an object of the fields the descriptor declares) into
// the zigbee2mqtt /set payload. Only the fields present are sent, so the rest stay unchanged.
public static class Zigbee2MqttLightPayload
{
    private static readonly string[] FieldKeys = ["on", "brightness", "color_temp", "color_h", "color_s"];

    /// <summary>True when the object carries at least one light field (and is not a raw z2m payload).</summary>
    public static bool IsFieldCommand(CapabilityValue fields) =>
        FieldKeys.Any(key => fields.TryGetField(key, out _));

    public static string? Build(CapabilityValue fields)
    {
        var payload = new Dictionary<string, object>();

        if (fields.TryGetField("on", out var on) && on.TryGetBoolean(out var isOn))
            payload["state"] = isOn ? "ON" : "OFF";

        // Vidar brightness is a percent; zigbee2mqtt's is 0..254.
        if (fields.TryGetField("brightness", out var br) && br.TryGetNumber(out var brightness))
            payload["brightness"] = (int)(Math.Clamp(brightness, 0, 100) / 100.0 * 254.0);

        if (fields.TryGetField("color_temp", out var ct) && ct.TryGetNumber(out var colorTemp))
            payload["color_temp"] = (int)Math.Round(colorTemp);

        var color = new Dictionary<string, object>();
        if (fields.TryGetField("color_h", out var h) && h.TryGetNumber(out var hue)) color["hue"] = hue;
        if (fields.TryGetField("color_s", out var s) && s.TryGetNumber(out var saturation)) color["saturation"] = saturation;
        if (color.Count > 0) payload["color"] = color;

        return payload.Count == 0 ? null : JsonSerializer.Serialize(payload);
    }
}
