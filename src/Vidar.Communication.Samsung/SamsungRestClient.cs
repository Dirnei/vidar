using System.Text.Json;

namespace Vidar.Communication.Samsung;

/// <summary>The one piece of readable state the local API exposes: device identity + power.
/// <paramref name="PowerOn"/> is null when the model doesn't report PowerState (fall back to
/// "REST reachable ⇒ on").</summary>
public sealed record SamsungDeviceInfo(
    string Id, string Name, string Model, string Mac, bool? PowerOn, bool TokenAuth, bool FrameTv,
    int Width = 0, int Height = 0); // panel resolution, 0 when the TV does not say

public static class SamsungRestClient
{
    public static SamsungDeviceInfo? ParseDeviceInfo(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("device", out var d) || d.ValueKind != JsonValueKind.Object)
                return null;

            string Str(string field) =>
                d.TryGetProperty(field, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString()! : "";

            bool? power = null;
            if (d.TryGetProperty("PowerState", out var ps) && ps.ValueKind == JsonValueKind.String)
                power = string.Equals(ps.GetString(), "on", StringComparison.OrdinalIgnoreCase);

            bool Flag(string field) =>
                d.TryGetProperty(field, out var e) && e.ValueKind == JsonValueKind.String
                && string.Equals(e.GetString(), "true", StringComparison.OrdinalIgnoreCase);

            // FrameTVSupport decides whether power needs the art-mode channel: a Frame reports
            // PowerState "on" while showing art. See SamsungArtMode.
            var (width, height) = ParseResolution(Str("resolution"));
            return new SamsungDeviceInfo(Str("id"), Str("name"), Str("modelName"), Str("wifiMac"),
                power, Flag("TokenAuthSupport"), Flag("FrameTVSupport"), width, height);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>"1920x1080" as numbers; (0, 0) for anything else.</summary>
    public static (int Width, int Height) ParseResolution(string resolution)
    {
        var parts = resolution.Split('x', 'X');
        return parts.Length == 2
            && int.TryParse(parts[0], out var width) && int.TryParse(parts[1], out var height)
            && width > 0 && height > 0
            ? (width, height)
            : (0, 0);
    }

    public static string AppUrl(string host, string appId) =>
        $"http://{host}:8001/api/v2/applications/{appId}";

    /// <summary>Which of <paramref name="apps"/> this TV has, each with the id it answers to.
    /// GET on the applications endpoint only reports status; it never starts the app. Returns null
    /// when the TV answered none of the requests, so "unreachable" is not mistaken for "no apps".</summary>
    public static async Task<IReadOnlyList<(int Index, string Name, string AppId)>?> ProbeAppsAsync(
        string host, IReadOnlyList<SamsungApp> apps, HttpClient http, CancellationToken ct = default)
    {
        var installed = new List<(int, string, string)>();
        var answered = false;
        foreach (var app in apps)
        {
            foreach (var id in app.Ids)
            {
                try
                {
                    using var response = await http.GetAsync(AppUrl(host, id), ct);
                    answered = true;
                    if (!response.IsSuccessStatusCode) continue;
                    installed.Add((app.Index, app.Name, id));
                    break;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or ObjectDisposedException)
                {
                    if (!answered) return null; // first request already failed: the TV is not there
                }
            }
        }
        return answered ? installed : null;
    }

    /// <summary>Launch an app. POST to the applications endpoint - the ed.apps.launch WebSocket
    /// event is accepted but ignored by 2022+ Tizen models. Returns false on any transport failure
    /// or non-success status.</summary>
    public static async Task<bool> LaunchAppAsync(string host, string appId, HttpClient http,
        CancellationToken ct = default)
    {
        try
        {
            var response = await http.PostAsync(AppUrl(host, appId), content: null, ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>GET http://{host}:8001/api/v2/ — device identity + current power. Returns null on
    /// any transport failure (used both at discovery and as the 10 s power poll).</summary>
    public static async Task<SamsungDeviceInfo?> FetchAsync(string host, HttpClient http, CancellationToken ct = default)
    {
        try
        {
            var body = await http.GetStringAsync($"http://{host}:8001/api/v2/", ct);
            return ParseDeviceInfo(body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return null;
        }
    }
}
