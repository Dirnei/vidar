using System.Net.Security;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vidar.Communication.UniFi;

/// <summary>A camera snapshot, or why there is none.</summary>
public sealed record ProtectSnapshot(byte[]? Jpeg, string? Reason);

public sealed class UniFiProtectApiClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    // A Protect console serves a self-signed certificate on the LAN, hence no validation.
    public UniFiProtectApiClient(string host)
        : this(host, new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true })
    {
    }

    // Test seam: lets a test stand in for the console.
    public UniFiProtectApiClient(string host, HttpMessageHandler handler)
    {
        _baseUrl = $"https://{host}/proxy/protect/integration/v1";
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
    }

    public void SetApiKey(string apiKey)
    {
        _http.DefaultRequestHeaders.Remove("X-API-Key");
        _http.DefaultRequestHeaders.Add("X-API-Key", apiKey);
    }

    public async Task<List<UniFiCamera>> GetCamerasAsync(CancellationToken ct = default)
    {
        var url = $"{_baseUrl}/cameras";
        var response = await _http.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode) return [];
        var json = await response.Content.ReadAsStringAsync(ct);
        return JsonSerializer.Deserialize<List<UniFiCamera>>(json, JsonOptions) ?? [];
    }

    public async Task<List<UniFiRtspStream>> GetRtspStreamsAsync(string cameraId, CancellationToken ct = default)
    {
        var url = $"{_baseUrl}/cameras/{cameraId}/rtsps-stream";
        var response = await _http.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode) return [];
        var json = await response.Content.ReadAsStringAsync(ct);
        return JsonSerializer.Deserialize<List<UniFiRtspStream>>(json, JsonOptions) ?? [];
    }

    public async Task<byte[]?> GetSnapshotAsync(string cameraId, CancellationToken ct = default)
    {
        var url = $"{_baseUrl}/cameras/{cameraId}/snapshot";
        var response = await _http.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    /// <summary>
    /// A current still image of the camera with the given MAC: looks the camera up on the console
    /// and fetches its snapshot. Never throws for an unreachable or unwilling console - the
    /// result then carries no image and says why.
    /// </summary>
    public async Task<ProtectSnapshot> GetSnapshotByMacAsync(string mac, CancellationToken ct = default)
    {
        try
        {
            var listResponse = await _http.GetAsync($"{_baseUrl}/cameras", ct);
            if (!listResponse.IsSuccessStatusCode)
                return new ProtectSnapshot(null, "Failed to reach Protect API");

            var listJson = await listResponse.Content.ReadAsStringAsync(ct);
            var cameras = JsonSerializer.Deserialize<List<UniFiCamera>>(listJson, JsonOptions) ?? [];
            var camera = cameras.FirstOrDefault(c => string.Equals(c.Mac, mac, StringComparison.OrdinalIgnoreCase));
            if (camera is null)
                return new ProtectSnapshot(null, "Camera not found on Protect controller");

            var snapshotResponse = await _http.GetAsync($"{_baseUrl}/cameras/{camera.Id}/snapshot", ct);
            if (!snapshotResponse.IsSuccessStatusCode)
                return new ProtectSnapshot(null, "Failed to fetch snapshot");

            var bytes = await snapshotResponse.Content.ReadAsByteArrayAsync(ct);
            return bytes.Length == 0
                ? new ProtectSnapshot(null, "Failed to fetch snapshot")
                : new ProtectSnapshot(bytes, null);
        }
        catch (OperationCanceledException)
        {
            return new ProtectSnapshot(null, "Protect console did not answer in time");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or ObjectDisposedException)
        {
            return new ProtectSnapshot(null, "Failed to reach Protect API");
        }
    }

    public void Dispose() => _http.Dispose();
}
