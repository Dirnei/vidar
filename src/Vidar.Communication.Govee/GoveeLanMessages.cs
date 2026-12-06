using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vidar.Communication.Govee;

/// <summary>A lamp's answer to <c>scan</c>: who it is and where.</summary>
public sealed record GoveeScanAnswer(string Ip, string Device, string Sku, string? WifiVersionSoft = null,
    string? WifiVersionHard = null, string? BleVersionSoft = null, string? BleVersionHard = null);

/// <summary>A lamp's answer to <c>devStatus</c>. <see cref="Kelvin"/> 0 means the lamp shows a colour.</summary>
public sealed record GoveeLanStatus(bool On, int Brightness, int R, int G, int B, int Kelvin);

// The local protocol: JSON over UDP, every message {"msg":{"cmd":<name>,"data":{...}}}. Questions
// go to the lamp's port 4001 (scan) or 4003 (everything else); answers come to port 4002 of the
// sender. turn, brightness and colorwc have no answer.
public static class GoveeLanMessages
{
    public const string ScanCommand = "scan";
    public const string StatusCommand = "devStatus";

    public static string Scan() =>
        Envelope(ScanCommand, new JsonObject { ["account_topic"] = "reserve" });

    public static string DevStatus() => Envelope(StatusCommand, new JsonObject());

    public static string Turn(bool on) => Envelope("turn", new JsonObject { ["value"] = on ? 1 : 0 });

    public static string Brightness(int percent) =>
        Envelope("brightness", new JsonObject { ["value"] = Math.Clamp(percent, 1, 100) });

    // A colour is set with colour temperature 0, a colour temperature with colour 0/0/0.
    public static string Color(int r, int g, int b) => ColorWc(r, g, b, 0);

    public static string ColorTemperature(int kelvin) => ColorWc(0, 0, 0, kelvin);

    private static string ColorWc(int r, int g, int b, int kelvin) =>
        Envelope("colorwc", new JsonObject
        {
            ["color"] = new JsonObject
            {
                ["r"] = Math.Clamp(r, 0, 255), ["g"] = Math.Clamp(g, 0, 255), ["b"] = Math.Clamp(b, 0, 255),
            },
            ["colorTemInKelvin"] = Math.Max(0, kelvin),
        });

    private static string Envelope(string cmd, JsonObject data) =>
        new JsonObject { ["msg"] = new JsonObject { ["cmd"] = cmd, ["data"] = data } }.ToJsonString();

    /// <summary>Splits a message into its command name and data; false for anything else.</summary>
    public static bool TryRead(ReadOnlySpan<byte> datagram, out string cmd, out JsonElement data)
    {
        cmd = "";
        data = default;
        try
        {
            var reader = new Utf8JsonReader(datagram);
            using var doc = JsonDocument.ParseValue(ref reader);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("msg", out var msg) || msg.ValueKind != JsonValueKind.Object
                || !msg.TryGetProperty("cmd", out var c) || c.ValueKind != JsonValueKind.String)
                return false;
            cmd = c.GetString() ?? "";
            data = msg.TryGetProperty("data", out var d) ? d.Clone() : default;
            return cmd.Length > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static bool TryRead(string json, out string cmd, out JsonElement data) =>
        TryRead(System.Text.Encoding.UTF8.GetBytes(json), out cmd, out data);

    /// <summary>The data of a scan answer; null without an address or a lamp id.</summary>
    public static GoveeScanAnswer? ParseScan(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) return null;
        var ip = Text(data, "ip");
        var device = Text(data, "device");
        if (string.IsNullOrWhiteSpace(ip) || string.IsNullOrWhiteSpace(device)) return null;
        return new GoveeScanAnswer(ip.Trim(), device.Trim(), Text(data, "sku") ?? "",
            Text(data, "wifiVersionSoft"), Text(data, "wifiVersionHard"),
            Text(data, "bleVersionSoft"), Text(data, "bleVersionHard"));
    }

    /// <summary>The data of a status answer; null when it carries no on/off value.</summary>
    public static GoveeLanStatus? ParseStatus(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || Number(data, "onOff") is not { } onOff) return null;
        int r = 0, g = 0, b = 0;
        if (data.TryGetProperty("color", out var color) && color.ValueKind == JsonValueKind.Object)
        {
            r = Number(color, "r") ?? 0;
            g = Number(color, "g") ?? 0;
            b = Number(color, "b") ?? 0;
        }
        return new GoveeLanStatus(onOff != 0, Number(data, "brightness") ?? 0, r, g, b,
            Number(data, "colorTemInKelvin") ?? 0);
    }

    private static string? Text(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Number(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)
            ? (int)Math.Round(d)
            : null;
}
