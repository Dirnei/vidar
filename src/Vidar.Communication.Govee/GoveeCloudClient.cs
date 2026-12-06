using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vidar.Communication.Govee;

public enum GoveeCloudError
{
    /// <summary>HTTP 401: Govee does not accept the API key.</summary>
    KeyRejected,
    /// <summary>HTTP 429: the account's request limit is used up.</summary>
    LimitReached,
    /// <summary>Anything else: no connection, another status, an answer that is not understood.</summary>
    Failed,
}

public sealed class GoveeCloudException(GoveeCloudError error, string message) : Exception(message)
{
    public GoveeCloudError Error { get; } = error;
}

/// <summary>A named choice of a capability; <see cref="ValueJson"/> is sent back as it came.</summary>
public sealed record GoveeCloudOption(string Name, string ValueJson);

/// <summary>What the account declares for one function of a device.</summary>
public sealed record GoveeCloudCapability(string Type, string Instance, int? Min = null, int? Max = null,
    IReadOnlyList<GoveeCloudOption>? Options = null);

public sealed record GoveeCloudDevice(string Sku, string Device, string Name, string Type,
    IReadOnlyList<GoveeCloudCapability> Capabilities)
{
    public const string LightType = "devices.types.light";

    public bool IsLight => Type == LightType;

    public GoveeCloudCapability? Find(string instance) =>
        Capabilities.FirstOrDefault(c => c.Instance == instance);
}

/// <summary>A device's state as the account reports it; null where the answer has no usable value.</summary>
public sealed record GoveeCloudState(bool? Online, bool? On, int? Brightness, int? ColorRgb, int? Kelvin,
    IReadOnlyDictionary<string, bool> Toggles);

public sealed record GoveeCloudCommand(string Type, string Instance, string ValueJson)
{
    public const string OnOffType = "devices.capabilities.on_off";
    public const string RangeType = "devices.capabilities.range";
    public const string ColorType = "devices.capabilities.color_setting";
    public const string ToggleType = "devices.capabilities.toggle";
    public const string SceneType = "devices.capabilities.dynamic_scene";

    public const string PowerInstance = "powerSwitch";
    public const string BrightnessInstance = "brightness";
    public const string ColorRgbInstance = "colorRgb";
    public const string ColorTemperatureInstance = "colorTemperatureK";
    public const string SceneInstance = "lightScene";
    public const string SnapshotInstance = "snapshot";

    public static GoveeCloudCommand Power(bool on) => new(OnOffType, PowerInstance, on ? "1" : "0");
    public static GoveeCloudCommand Brightness(int percent) =>
        new(RangeType, BrightnessInstance, Math.Clamp(percent, 1, 100).ToString());
    public static GoveeCloudCommand Color(int r, int g, int b) =>
        new(ColorType, ColorRgbInstance, ((r << 16) | (g << 8) | b).ToString());
    public static GoveeCloudCommand ColorTemperature(int kelvin) =>
        new(ColorType, ColorTemperatureInstance, kelvin.ToString());
    public static GoveeCloudCommand Toggle(string instance, bool on) => new(ToggleType, instance, on ? "1" : "0");
    public static GoveeCloudCommand Scene(string valueJson) => new(SceneType, SceneInstance, valueJson);
    public static GoveeCloudCommand Snapshot(string valueJson) => new(SceneType, SnapshotInstance, valueJson);
}

/// <summary>The account route. Every failure is a <see cref="GoveeCloudException"/>. The key is
/// passed per call and never logged.</summary>
public interface IGoveeCloud
{
    Task<IReadOnlyList<GoveeCloudDevice>> GetDevicesAsync(string apiKey, CancellationToken ct = default);
    Task<GoveeCloudState> GetStateAsync(string apiKey, string sku, string device, CancellationToken ct = default);
    Task ControlAsync(string apiKey, string sku, string device, GoveeCloudCommand command, CancellationToken ct = default);
    /// <summary>The scenes the device offers (name and the value to activate it with).</summary>
    Task<IReadOnlyList<GoveeCloudOption>> GetScenesAsync(string apiKey, string sku, string device, CancellationToken ct = default);
}

public sealed class GoveeCloudClient(HttpClient http) : IGoveeCloud
{
    public const string BaseUrl = "https://openapi.api.govee.com/router/api/v1";
    public const string KeyHeader = "Govee-API-Key";

    public async Task<IReadOnlyList<GoveeCloudDevice>> GetDevicesAsync(string apiKey, CancellationToken ct = default) =>
        ParseDevices(await SendAsync(HttpMethod.Get, "/user/devices", apiKey, null, ct));

    public async Task<GoveeCloudState> GetStateAsync(string apiKey, string sku, string device, CancellationToken ct = default) =>
        ParseState(await SendAsync(HttpMethod.Post, "/device/state", apiKey, Request(sku, device, null), ct));

    public async Task ControlAsync(string apiKey, string sku, string device, GoveeCloudCommand command, CancellationToken ct = default)
    {
        var body = await SendAsync(HttpMethod.Post, "/device/control", apiKey, Request(sku, device, command), ct);
        CheckControlAnswer(body);
    }

    public async Task<IReadOnlyList<GoveeCloudOption>> GetScenesAsync(string apiKey, string sku, string device, CancellationToken ct = default) =>
        ParseScenes(await SendAsync(HttpMethod.Post, "/device/scenes", apiKey, Request(sku, device, null), ct));

    public static string Request(string sku, string device, GoveeCloudCommand? command)
    {
        var payload = new JsonObject { ["sku"] = sku, ["device"] = device };
        if (command is not null)
            payload["capability"] = new JsonObject
            {
                ["type"] = command.Type,
                ["instance"] = command.Instance,
                ["value"] = JsonNode.Parse(command.ValueJson),
            };
        return new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["payload"] = payload }.ToJsonString();
    }

    private async Task<string> SendAsync(HttpMethod method, string path, string apiKey, string? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, BaseUrl + path);
        request.Headers.TryAddWithoutValidation(KeyHeader, apiKey);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new GoveeCloudException(GoveeCloudError.Failed, $"Govee's servers could not be reached ({ex.GetType().Name})");
        }

        using (response)
        {
            switch (response.StatusCode)
            {
                case HttpStatusCode.Unauthorized:
                    throw new GoveeCloudException(GoveeCloudError.KeyRejected, "Govee rejected the API key");
                case HttpStatusCode.TooManyRequests:
                    throw new GoveeCloudException(GoveeCloudError.LimitReached, "The Govee account's request limit is reached");
            }
            if (!response.IsSuccessStatusCode)
                throw new GoveeCloudException(GoveeCloudError.Failed, $"Govee answered HTTP {(int)response.StatusCode}");
            return await response.Content.ReadAsStringAsync(ct);
        }
    }

    // ── Answers (static: unit-tested on recorded ones) ──────────────────────

    public static IReadOnlyList<GoveeCloudDevice> ParseDevices(string json)
    {
        using var doc = Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            throw Unreadable("device list");

        var devices = new List<GoveeCloudDevice>();
        foreach (var d in data.EnumerateArray())
        {
            var device = Text(d, "device");
            if (string.IsNullOrEmpty(device)) continue;
            var capabilities = new List<GoveeCloudCapability>();
            if (d.TryGetProperty("capabilities", out var caps) && caps.ValueKind == JsonValueKind.Array)
                foreach (var c in caps.EnumerateArray())
                    if (ParseCapability(c) is { } capability) capabilities.Add(capability);
            devices.Add(new GoveeCloudDevice(Text(d, "sku") ?? "", device, Text(d, "deviceName") ?? "",
                Text(d, "type") ?? "", capabilities));
        }
        return devices;
    }

    private static GoveeCloudCapability? ParseCapability(JsonElement c)
    {
        var instance = Text(c, "instance");
        if (string.IsNullOrEmpty(instance)) return null;
        int? min = null, max = null;
        var options = new List<GoveeCloudOption>();
        if (c.TryGetProperty("parameters", out var p) && p.ValueKind == JsonValueKind.Object)
        {
            if (p.TryGetProperty("range", out var range) && range.ValueKind == JsonValueKind.Object)
            {
                min = Int(range, "min");
                max = Int(range, "max");
            }
            if (p.TryGetProperty("options", out var opts) && opts.ValueKind == JsonValueKind.Array)
                foreach (var o in opts.EnumerateArray())
                    if (Text(o, "name") is { Length: > 0 } name && o.TryGetProperty("value", out var value))
                        options.Add(new GoveeCloudOption(name, value.GetRawText()));
        }
        return new GoveeCloudCapability(Text(c, "type") ?? "", instance, min, max, options);
    }

    public static GoveeCloudState ParseState(string json)
    {
        using var doc = Parse(json);
        if (!doc.RootElement.TryGetProperty("payload", out var payload)
            || !payload.TryGetProperty("capabilities", out var caps) || caps.ValueKind != JsonValueKind.Array)
            throw Unreadable("device state");

        bool? online = null, on = null;
        int? brightness = null, rgb = null, kelvin = null;
        var toggles = new Dictionary<string, bool>();
        foreach (var c in caps.EnumerateArray())
        {
            if (!c.TryGetProperty("state", out var state) || state.ValueKind != JsonValueKind.Object
                || !state.TryGetProperty("value", out var value))
                continue;
            var instance = Text(c, "instance") ?? "";
            var type = Text(c, "type") ?? "";
            // Functions without a readable state (scenes, segments, a toggle the lamp does not
            // report) carry an empty string.
            var number = value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var n) ? (int)Math.Round(n) : (int?)null;
            var flag = value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => number is null ? (bool?)null : number != 0,
            };
            switch (instance)
            {
                case "online": online = flag; break;
                case GoveeCloudCommand.PowerInstance: on = flag; break;
                case GoveeCloudCommand.BrightnessInstance: brightness = number; break;
                case GoveeCloudCommand.ColorRgbInstance: rgb = number; break;
                case GoveeCloudCommand.ColorTemperatureInstance: kelvin = number; break;
                default:
                    if (type == GoveeCloudCommand.ToggleType && flag is { } toggled) toggles[instance] = toggled;
                    break;
            }
        }
        return new GoveeCloudState(online, on, brightness, rgb, kelvin, toggles);
    }

    public static IReadOnlyList<GoveeCloudOption> ParseScenes(string json)
    {
        using var doc = Parse(json);
        if (!doc.RootElement.TryGetProperty("payload", out var payload)
            || !payload.TryGetProperty("capabilities", out var caps) || caps.ValueKind != JsonValueKind.Array)
            throw Unreadable("scene list");

        var scenes = new List<GoveeCloudOption>();
        foreach (var c in caps.EnumerateArray())
            if (ParseCapability(c) is { Instance: GoveeCloudCommand.SceneInstance, Options: { } options })
                scenes.AddRange(options);
        return scenes;
    }

    // A control answer is HTTP 200 with its own code; anything but 200 there is a refusal.
    public static void CheckControlAnswer(string json)
    {
        using var doc = Parse(json);
        if (Int(doc.RootElement, "code") is { } code && code != 200)
            throw new GoveeCloudException(GoveeCloudError.Failed,
                $"Govee refused the command (code {code}: {Text(doc.RootElement, "msg") ?? Text(doc.RootElement, "message") ?? "no reason given"})");
    }

    private static JsonDocument Parse(string json)
    {
        try { return JsonDocument.Parse(json); }
        catch (JsonException) { throw Unreadable("answer"); }
    }

    private static GoveeCloudException Unreadable(string what) =>
        new(GoveeCloudError.Failed, $"Govee's {what} could not be read");

    private static string? Text(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static int? Int(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)
            ? (int)Math.Round(d)
            : null;
}
