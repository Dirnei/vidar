using System.Text.Json;

namespace Vidar.Communication.Samsung;

/// <summary>The one piece of readable state the local API exposes: device identity + power.
/// <paramref name="PowerOn"/> is null when the model doesn't report PowerState (fall back to
/// "REST reachable ⇒ on").</summary>
public sealed record SamsungDeviceInfo(
    string Id, string Name, string Model, string Mac, bool? PowerOn, bool TokenAuth);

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

            var tokenAuth = d.TryGetProperty("TokenAuthSupport", out var ta)
                && ta.ValueKind == JsonValueKind.String
                && string.Equals(ta.GetString(), "true", StringComparison.OrdinalIgnoreCase);

            return new SamsungDeviceInfo(Str("id"), Str("name"), Str("modelName"), Str("wifiMac"), power, tokenAuth);
        }
        catch (JsonException)
        {
            return null;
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
