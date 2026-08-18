using System.Text;
using System.Text.Json;

namespace Vidar.Communication.Samsung;

/// <summary>
/// The Frame's art-mode channel. A Frame TV does not power down when you press power: it drops
/// into Art Mode, keeps the panel lit, and still reports PowerState "on" over REST. Power is
/// therefore only correct on these models when art mode is taken into account, which needs a
/// second WebSocket channel (com.samsung.art-app) alongside the remote-control one.
///
/// All logic here is pure and unit-tested; the socket plumbing lives in the device actor.
/// </summary>
public static class SamsungArtMode
{
    private const string Channel = "com.samsung.art-app";

    public static Uri BuildUrl(string host, string name, string? token)
    {
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(name));
        var query = $"name={Uri.EscapeDataString(b64)}";
        if (!string.IsNullOrEmpty(token)) query += $"&token={Uri.EscapeDataString(token)}";
        return new Uri($"wss://{host}:8002/api/v2/channels/{Channel}?{query}");
    }

    /// <summary>The frame that asks the TV for its current art-mode state. The protocol nests a
    /// JSON document inside the <c>data</c> field as a string, hence the double encoding.</summary>
    public static string StatusRequest(string id)
    {
        var inner = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["request"] = "get_artmode_status",
            ["id"] = id,
        });

        return JsonSerializer.Serialize(new
        {
            method = "ms.channel.emit",
            @params = new { @event = "art_app_request", to = "host", data = inner },
        });
    }

    /// <summary>The frame that puts the TV into (or out of) art mode. Same envelope and same
    /// on/off vocabulary as <see cref="StatusRequest"/> — the TV echoes the value back on the
    /// status channel, so <see cref="ParseArtMode"/> reads exactly what this writes.</summary>
    public static string SetRequest(string id, bool on)
    {
        var inner = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["request"] = "set_artmode_status",
            ["value"] = on ? "on" : "off",
            ["id"] = id,
        });

        return JsonSerializer.Serialize(new
        {
            method = "ms.channel.emit",
            @params = new { @event = "art_app_request", to = "host", data = inner },
        });
    }

    /// <summary>Returns true when the TV reports art mode ON, false when OFF, null for any frame
    /// that carries no art-mode state (other events, malformed payloads).</summary>
    public static bool? ParseArtMode(string json)
    {
        var inner = InnerPayload(json);
        if (inner is null) return null;

        try
        {
            using var doc = JsonDocument.Parse(inner);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;

            // Firmware variance: the status reply uses "value", pushed change events have been
            // seen using "status". Accept either rather than guessing per model.
            foreach (var field in (ReadOnlySpan<string>)["value", "status"])
            {
                if (!doc.RootElement.TryGetProperty(field, out var v)
                    || v.ValueKind != JsonValueKind.String) continue;

                var s = v.GetString();
                if (string.Equals(s, "on", StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(s, "off", StringComparison.OrdinalIgnoreCase)) return false;
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Unwrap the d2d_service_message envelope, whose payload is a JSON string.</summary>
    private static string? InnerPayload(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("event", out var ev) || ev.GetString() != "d2d_service_message")
                return null;
            return root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String
                ? data.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Resolve reported power. On a Frame, showing art counts as off (the user pressed
    /// power and got art). Non-Frame models keep the plain REST reading, and an unknown art state
    /// falls back to it rather than inventing one.</summary>
    public static bool? ResolvePower(bool? powerState, bool frameTv, bool? artModeOn)
    {
        if (powerState is not bool awake) return null;
        if (!frameTv) return awake;
        return artModeOn == true ? false : awake;
    }
}
