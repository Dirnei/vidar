using System.Text.Json;

namespace Vidar.Communication.Shelly;

/// <summary>The raw answers of one add-by-IP probe; see <see cref="ShellyHttpClient.ProbeAsync"/>.</summary>
public sealed record ShellyProbeDocuments(JsonDocument Shelly, JsonDocument? Status, JsonDocument? NameSource);

public sealed class ShellyHttpClient(HttpClient httpClient)
{
    // ── Add-by-IP probe ───────────────────────────────────────────────────────

    // Each probe request gives up after this long. The polling calls below rely on the
    // HttpClient's own (long) timeout; a probe answers a waiting user and must stay well inside
    // the host's action timeout even when all three requests run into it.
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Fetches the documents <see cref="ShellyProbe"/> needs. Throws when <c>/shelly</c> cannot
    /// be read (nothing answers at that address); the status and name documents are best-effort
    /// and come back null when unreadable.
    /// </summary>
    public async Task<ShellyProbeDocuments> ProbeAsync(string host)
    {
        // /shelly works on both Gen1 and Gen2 and tells them apart.
        var shelly = await GetJsonAsync($"http://{host}/shelly");
        var generation = ShellyProbe.Generation(shelly.RootElement);

        var status = await TryGetJsonAsync(generation >= 2
            ? $"http://{host}/rpc/Shelly.GetStatus"
            : $"http://{host}/status");

        // Device name — Gen1: /settings, Gen2: /rpc/Shelly.GetDeviceInfo
        var nameSource = await TryGetJsonAsync(generation >= 2
            ? $"http://{host}/rpc/Shelly.GetDeviceInfo"
            : $"http://{host}/settings");

        return new ShellyProbeDocuments(shelly, status, nameSource);
    }

    private async Task<JsonDocument> GetJsonAsync(string url)
    {
        using var cts = new CancellationTokenSource(ProbeTimeout);
        using var response = await httpClient.GetAsync(url, cts.Token);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token);
    }

    private async Task<JsonDocument?> TryGetJsonAsync(string url)
    {
        try
        {
            return await GetJsonAsync(url);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ── Gen2 (RPC) ────────────────────────────────────────────────────────────

    public async Task<JsonDocument?> GetStatusAsync(string host)
    {
        var response = await httpClient.GetAsync($"http://{host}/rpc/Shelly.GetStatus");
        response.EnsureSuccessStatusCode();
        var stream = await response.Content.ReadAsStreamAsync();
        return await JsonDocument.ParseAsync(stream);
    }

    public async Task<JsonDocument?> GetDeviceInfoAsync(string host)
    {
        try
        {
            var response = await httpClient.GetAsync($"http://{host}/rpc/Shelly.GetDeviceInfo");
            response.EnsureSuccessStatusCode();
            var stream = await response.Content.ReadAsStreamAsync();
            return await JsonDocument.ParseAsync(stream);
        }
        catch
        {
            return null;
        }
    }

    public async Task SetSwitchAsync(string host, int channel, bool on)
    {
        var url = $"http://{host}/rpc/Switch.Set?id={channel}&on={on.ToString().ToLowerInvariant()}";
        var response = await httpClient.GetAsync(url);
        response.EnsureSuccessStatusCode();
    }

    public async Task SetCoverPositionAsync(string host, int channel, int position)
    {
        var url = $"http://{host}/rpc/Cover.GoToPosition?id={channel}&pos={position}";
        var response = await httpClient.GetAsync(url);
        response.EnsureSuccessStatusCode();
    }

    public async Task SetLightAsync(string host, int channel, bool? on, int? brightness)
    {
        var url = $"http://{host}/rpc/Light.Set?id={channel}";
        if (on.HasValue)
            url += $"&on={on.Value.ToString().ToLowerInvariant()}";
        if (brightness.HasValue)
            url += $"&brightness={brightness.Value}";
        var response = await httpClient.GetAsync(url);
        response.EnsureSuccessStatusCode();
    }

    // ── Gen1 (REST) ───────────────────────────────────────────────────────────

    // Deliberately does not swallow failures (unlike GetDeviceInfoAsync, which is best-effort
    // during discovery): a failed/timed-out poll here must propagate so the bridge's PollFailed
    // health-reporting path (see PollDeviceAsync) sees it, matching GetStatusAsync's behavior.
    public async Task<JsonDocument?> GetGen1StatusAsync(string host)
    {
        var response = await httpClient.GetAsync($"http://{host}/status");
        response.EnsureSuccessStatusCode();
        var stream = await response.Content.ReadAsStreamAsync();
        return await JsonDocument.ParseAsync(stream);
    }

    public async Task Gen1SetSwitchAsync(string host, int channel, bool on)
    {
        var url = $"http://{host}/relay/{channel}?turn={(on ? "on" : "off")}";
        var response = await httpClient.GetAsync(url);
        response.EnsureSuccessStatusCode();
    }

    public async Task<string> Gen1SetCoverPositionAsync(string host, int position)
    {
        var url = $"http://{host}/roller/0?go=to_pos&roller_pos={position}";
        var response = await httpClient.GetAsync(url);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    public async Task Gen1SetLightAsync(string host, int channel, bool? on, int? brightness)
    {
        var query = new List<string>();
        if (on.HasValue)
            query.Add($"turn={(on.Value ? "on" : "off")}");
        if (brightness.HasValue)
            query.Add($"brightness={brightness.Value}");
        var url = $"http://{host}/light/{channel}?{string.Join("&", query)}";
        var response = await httpClient.GetAsync(url);
        response.EnsureSuccessStatusCode();
    }

    public async Task Gen1OpenCoverAsync(string host)
    {
        var url = $"http://{host}/roller/0?go=open";
        var response = await httpClient.GetAsync(url);
        response.EnsureSuccessStatusCode();
    }

    public async Task Gen1CloseCoverAsync(string host)
    {
        var url = $"http://{host}/roller/0?go=close";
        var response = await httpClient.GetAsync(url);
        response.EnsureSuccessStatusCode();
    }
}
