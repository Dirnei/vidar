using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Event;
using Akka.Hosting;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Core.Webhooks;

namespace Vidar.Communication.Spotify;

// Bridge for the Spotify integration. Owns OAuth (reusing the host OAuthController + WebhookRegistry
// relay, exactly like HomeConnect) AND the live Spotify Web API connection: on each fetch it pulls
// /me/player + /me/player/devices, discovers a Vidar device per Spotify Connect speaker, fans the
// single global playback state out to every accepted twin, and persists per-device volumes. Spotify's
// Web API is pull-only, so fetches are on-demand (client-driven refresh commands + a fetch after each
// write), never on a background timer.
public sealed class SpotifyBridgeActor : PluginActorBase
{
    protected override string PluginId => "spotify";

    // How this integration presents itself (see PluginManifest). Lists are built with
    // `new List<T> { ... }` on purpose: never a collection expression in a cluster message.
    public static readonly PluginManifest ManifestDefinition = new(
        "Spotify",
        "\U0001F3B5",
        "Control Spotify playback and route it to any Spotify Connect device (speakers, Echo, a Loxone audio device, …). Register a Spotify Developer app, enter its credentials, then Authorize. Requires Spotify Premium.",
        new List<PluginField>
        {
            new("clientId", "Client ID", Placeholder: "Spotify app client ID"),
            new("clientSecret", "Client Secret", PluginFieldType.Password, Placeholder: "Spotify app client secret"),
            new("oauthScopes", "Scopes", Placeholder: "user-read-playback-state user-modify-playback-state user-read-currently-playing", DefaultValue: "user-read-playback-state user-modify-playback-state user-read-currently-playing"),
        },
        new List<PluginAction>
        {
            new("rescan", "Rescan devices", PluginActionKind.General,
                new List<PluginField>(),
                "Ask Spotify for currently-available devices and add new ones to Setup"),
        },
        // Spotify signs in through the host's OAuth redirect flow. The authorize endpoint is a
        // fixed constant (no settings field); the `oauthScopes` setting overrides the scopes.
        OAuth: new PluginOAuth(
            "https://accounts.spotify.com/authorize",
            "user-read-playback-state user-modify-playback-state user-read-currently-playing"));

    // The device card this plugin delivers itself (ui/card.tsx, built to ui/dist/card.js and
    // embedded as `ui.card.js`). It applies to all of this integration's devices — the central player and every speaker —
    // and presents every capability. Declared only when the module is embedded: a worker built
    // without its UI announces no card and its devices get the platform's own controls.
    public static readonly PluginUiCard UiCard = new("card.js");

    protected override PluginManifest Manifest => ManifestDefinition with { Ui = EmbeddedUi(UiCard) };

    private const string ApiBase = "https://api.spotify.com/v1";
    // The central "control-from-one-place + device picker" device, alongside the per-speaker devices.
    private const string PlayerNativeId = "player";

    private readonly string _tokenFilePath;
    private readonly SpotifyVolumeStore _volumeStore;
    private readonly IActorRef _webhookRegistry;

    private SpotifyOAuth? _oauth;
    private HttpClient? _http;

    // Accepted Spotify speakers: nativeId (Spotify device id) -> Vidar device id. Populated from
    // OnDeviceRegistered and consulted for state fan-out.
    private readonly Dictionary<string, Guid> _accepted = new();
    // Last-known per-device volumes, loaded from the store in PreStart and kept in sync on fetch/command.
    private Dictionary<string, int> _volumes = new();
    // The device id Spotify reports as active in the last fetch — drives play-vs-transfer command shaping.
    private string? _activeDeviceId;
    // Edge-triggered health tracking: the concrete reason last reported unhealthy (auth or Spotify
    // API failure), or null while healthy. Distinct new reasons re-announce; a repeat of the same
    // reason is skipped (the base heartbeat already re-announces the current status on its own).
    private string? _unhealthyReason;

    private sealed record TokensReady();
    private sealed record AwaitingAuth();
    private sealed record ExchangeFailed(string Error);
    private sealed record FetchFailed(string Error);
    private sealed class RefreshNow { public static readonly RefreshNow Instance = new(); }
    // Re-announces accepted devices so the host syncs their stored capability descriptors (see
    // AnnounceAcceptedDevices).
    private sealed class AnnounceAccepted { public static readonly AnnounceAccepted Instance = new(); }
    private static readonly TimeSpan AnnounceDelay = TimeSpan.FromSeconds(20);
    private int _announcesLeft = 3;
    private sealed record VolumesLoaded(Dictionary<string, int> Volumes);
    private sealed record DevicesFetched(SpotifyPlayback Playback, IReadOnlyList<SpotifyDevice> Devices);
    private sealed record VolumeChanged(string NativeId, int Volume);

    public static Props Props(string tokenFilePath, string volumeFilePath) =>
        Akka.Actor.Props.Create(() => new SpotifyBridgeActor(tokenFilePath, volumeFilePath));

    public SpotifyBridgeActor(string tokenFilePath, string volumeFilePath)
    {
        _tokenFilePath = tokenFilePath;
        _volumeStore = new SpotifyVolumeStore(volumeFilePath);
        _webhookRegistry = ActorRegistry.For(Context.System).Get<WebhookRegistry>();

        Receive<DeviceCommand>(cmd => { _ = HandleCommandAsync(cmd); });
        Receive<RefreshNow>(msg => { _ = FetchAllAsync(); });
        Receive<AnnounceAccepted>(_ => AnnounceAcceptedDevices());
        Receive<VolumesLoaded>(m => _volumes = m.Volumes);
        Receive<DevicesFetched>(OnDevicesFetched);
        Receive<FetchFailed>(m => ReportFailure(m.Error));
        Receive<VolumeChanged>(m => { _volumes[m.NativeId] = m.Volume; _ = PersistVolumesAsync(); });

        Receive<OAuthCallbackReceived>(OnOAuthCallback);
        // The webhook-registry singleton lives on the host; when it (re)starts our registration is
        // lost, so re-register on its startup announcement or OAuth callbacks get dropped.
        Receive<WebhookRegistryStarted>(_ => RegisterOAuthListener());
        // OAuth is ready: announce running and kick off a single fetch (discovery happens from the
        // fetch, per speaker). No periodic timer — Spotify's API is pull-only.
        Receive<TokensReady>(_ =>
        {
            _unhealthyReason = null; // a successful (re)auth clears any prior failure edge
            PublishStatus("running", ConfiguredDeviceCount);
            Self.Tell(RefreshNow.Instance);
        });
        Receive<AwaitingAuth>(_ => PublishStatus("awaiting_auth", 0));
        Receive<ExchangeFailed>(m =>
        {
            Log.Error("Spotify token exchange failed: {Error}", m.Error);
            ReportFailure(m.Error);
        });
    }

    // "rescan" (the card's "Rescan devices" button): one-shot fetch so newly-available Connect
    // devices surface into discovery. No background polling. The fetch itself is asynchronous; a
    // failure shows up as the application's status, as for every other fetch.
    protected override void OnAction(InvokePluginAction action)
    {
        if (action.ActionId != "rescan")
        {
            base.OnAction(action);
            return;
        }

        if (!IsEnabled)
        {
            Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "Spotify is disabled. Enable it first."));
            return;
        }

        Self.Tell(RefreshNow.Instance);
        Sender.Tell(new PluginActionResult(PluginActionOutcome.Ok,
            "Asked Spotify for its available devices. New ones appear on the Setup page."));
    }

    // Edge-triggered unhealthy report: skips re-announcing the same reason back-to-back (the base
    // heartbeat already keeps republishing the current status on its own), but always surfaces a
    // newly-different failure reason.
    private void ReportFailure(string reason)
    {
        if (_unhealthyReason == reason) return;
        _unhealthyReason = reason;
        ReportPluginUnhealthy(reason);
    }

    // Edge-triggered healthy report: only fires (and only re-publishes) when a failure was
    // previously reported, matching ReportFailure's edge on the way in.
    private void ReportRecovered()
    {
        if (_unhealthyReason is null) return;
        _unhealthyReason = null;
        ReportPluginHealthy();
    }

    protected override void PreStart()
    {
        base.PreStart();
        Mediator.Tell(new Subscribe("webhook-registry-started", Self));
        RegisterOAuthListener();
        // Load persisted volumes off the actor thread; VolumesLoaded copies them in on receipt.
        _volumeStore.LoadAsync().PipeTo(Self, success: v => new VolumesLoaded(v));
        Timers.StartSingleTimer("announce-accepted", AnnounceAccepted.Instance, AnnounceDelay);
    }

    // A fetch only discovers speakers that are not accepted yet, so an accepted device's stored
    // descriptors would never pick up a changed capability set (e.g. `refresh`, or `track` becoming
    // an enum) - and the host validates commands against what is stored. Re-announce the accepted
    // devices under their own ids; the discovery manager syncs the configured device from it.
    // Delayed and repeated because a publish right after joining the cluster is silently lost.
    private void AnnounceAcceptedDevices()
    {
        foreach (var (nativeId, deviceId) in _accepted)
        {
            var isPlayer = nativeId == PlayerNativeId;
            Discover(deviceId, nativeId,
                isPlayer ? SpotifyCapabilities.BuildPlayer() : SpotifyCapabilities.Build(),
                new Dictionary<string, string> { ["name"] = isPlayer ? "Spotify Player" : nativeId },
                SpotifyCapabilities.DeviceClass);
        }
        if (--_announcesLeft > 0)
            Timers.StartSingleTimer("announce-accepted", AnnounceAccepted.Instance, AnnounceDelay);
    }

    private void RegisterOAuthListener() =>
        _webhookRegistry.Tell(new RegisterWebhookListener("oauth-spotify", Self, IntegrationId: "spotify"));

    protected override void PostStop()
    {
        _http?.Dispose();
        base.PostStop();
    }

    protected override void OnPluginRegistered(bool enabled, Dictionary<string, string> settings,
        List<RegisterDeviceForPolling> registrations)
    {
        if (enabled) StartOAuth(settings);
        // Announce presence even when disabled so the application appears in the UI before it is
        // configured (the host lists an application only once it publishes a status heartbeat).
        else StopAndReportDisabled();
    }

    protected override void OnConfigChanged(bool enabled, Dictionary<string, string> settings)
    {
        if (enabled) StartOAuth(settings);
        else StopAndReportDisabled();
    }

    // No background polling exists to disarm (Spotify's fetches are one-shot and on-demand — see
    // FetchAllAsync), but this clears the edge-triggered failure memory so a later re-enable that
    // hits the same failure reason is reported fresh rather than deduped against stale state.
    private void StopAndReportDisabled()
    {
        _unhealthyReason = null;
        StopExpectingData();
        PublishStatus("stopped", 0);
    }

    protected override void OnDeviceRegistered(Guid deviceId, string nativeId, RegisterDeviceForPolling registration)
    {
        // Every accepted speaker is keyed by its Spotify device id (nativeId) for fan-out.
        _accepted[nativeId] = deviceId;
    }

    private void StartOAuth(Dictionary<string, string> settings)
    {
        var clientId = settings.GetValueOrDefault("clientId", "");
        var clientSecret = settings.GetValueOrDefault("clientSecret", "");
        if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(clientSecret))
        {
            Log.Warning("Spotify clientId/clientSecret not configured — staying idle");
            PublishStatus("awaiting_auth", 0);
            return;
        }

        var tokenEndpoint = settings.GetValueOrDefault("oauthTokenEndpoint", "https://accounts.spotify.com/api/token");

        _http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        var store = new SpotifyTokenStore(_tokenFilePath);
        _oauth = new SpotifyOAuth(_http, store, clientId, clientSecret, tokenEndpoint);

        // If we already hold a usable token, go straight to running/fetch; else wait for the callback.
        _ = TryExistingTokenAsync();
    }

    private async Task TryExistingTokenAsync()
    {
        // Self/Context/Sender are only valid on the actor thread; capture Self before awaiting so the
        // post-await continuation (which runs off the actor thread) can still message this actor.
        var self = Self;
        try
        {
            var token = await _oauth!.GetAccessTokenAsync(CancellationToken.None);
            if (token is not null) self.Tell(new TokensReady());
            else
            {
                Log.Info("No Spotify token yet — awaiting OAuth via /api/oauth/spotify/authorize");
                self.Tell(new AwaitingAuth());
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Spotify existing-token check failed");
            self.Tell(new ExchangeFailed(ex.Message));
        }
    }

    private void OnOAuthCallback(OAuthCallbackReceived msg)
    {
        if (_oauth is null) { Log.Warning("Spotify OAuth callback but not configured"); return; }
        _ = ExchangeAsync(msg.Code, msg.RedirectUri);
    }

    private async Task ExchangeAsync(string code, string redirectUri)
    {
        // Capture Self before awaiting — it is not accessible from the post-await continuation.
        var self = Self;
        try
        {
            await _oauth!.ExchangeCodeAsync(code, redirectUri, CancellationToken.None);
            var token = await _oauth.GetAccessTokenAsync(CancellationToken.None);
            if (token is null) { self.Tell(new ExchangeFailed("token exchange returned no access token")); return; }
            self.Tell(new TokensReady());
        }
        catch (Exception ex) { self.Tell(new ExchangeFailed(ex.Message)); }
    }

    // --- command handling ------------------------------------------------------------------------

    private async Task HandleCommandAsync(DeviceCommand cmd)
    {
        if (!IsEnabled) return;

        // Capture Self before the first await — the post-await continuation runs off the actor thread.
        var self = Self;

        // Refresh is an explicit on-demand fetch (the frontend's viewing-gated tick + refresh button),
        // not a Spotify write — trigger a one-shot GET rather than the command builder.
        if (cmd.CapabilityKey is "refresh" or "refresh_zones") { self.Tell(RefreshNow.Instance); return; }
        if (_oauth is null || _http is null) { Log.Warning("Spotify command dropped — not authorized"); return; }

        // The central player (nativeId "player") is not a real Connect device: it acts on whatever is
        // currently active (no device_id) and moves the stream via `zone`. A speaker targets its own id.
        var spec = cmd.NativeId == PlayerNativeId
            ? SpotifyCommandBuilder.Build(cmd.CapabilityKey, cmd.Value, null, isActive: true)
            : SpotifyCommandBuilder.Build(cmd.CapabilityKey, cmd.Value, cmd.NativeId, _activeDeviceId == cmd.NativeId);
        if (spec is null) { Log.Warning("Unrecognized Spotify command {Key}={Value}", cmd.CapabilityKey, cmd.Value); return; }

        var token = await _oauth.GetAccessTokenAsync(CancellationToken.None);
        if (token is null)
        {
            Log.Warning("Spotify command dropped — no access token");
            self.Tell(new FetchFailed("Spotify token refresh failed — no access token"));
            return;
        }

        var error = await SendAsync(spec, token, cmd.CapabilityKey);
        if (error is not null) self.Tell(new FetchFailed(error));

        // Persist the user's chosen volume only after the API write so a persist hiccup (e.g. an
        // overlapping save from a slider drag throwing IOException) can never swallow the actual
        // Spotify volume change — it can at worst leave the twin's cached volume briefly stale.
        // The mutation + persist are marshalled back onto the actor thread via a self-message: this
        // continuation runs off the actor thread, and _volumes is a plain Dictionary shared with
        // OnDevicesFetched (which runs on the actor thread), so touching it here would race.
        // Persist a speaker's chosen volume (not the central player's — its volume mirrors the active
        // device and is refreshed on the next fetch).
        if (cmd.CapabilityKey == "volume" && cmd.NativeId != PlayerNativeId)
            self.Tell(new VolumeChanged(cmd.NativeId, ToVolume(cmd.Value)));

        self.Tell(RefreshNow.Instance); // reflect the change quickly
    }

    private async Task FetchAllAsync()
    {
        if (!IsEnabled) return;

        var self = Self;
        try
        {
            if (_oauth is null || _http is null) return;
            var token = await _oauth.GetAccessTokenAsync(CancellationToken.None);
            if (token is null)
            {
                self.Tell(new FetchFailed("Spotify token refresh failed — no access token"));
                return;
            }

            var playerJson = await GetAsync("/me/player", token) ?? "";
            var devicesJson = await GetAsync("/me/player/devices", token) ?? "";
            var playback = SpotifyStateMapper.Parse(playerJson);
            var devices = SpotifyDeviceListMapper.Parse(devicesJson);
            self.Tell(new DevicesFetched(playback, devices)); // back on the actor thread for state mutation
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Spotify fetch failed");
            self.Tell(new FetchFailed(ex.Message));
        }
    }

    // Runs on the actor thread (via the DevicesFetched self-message) — safe to touch state,
    // Discover, and ReportState here.
    private void OnDevicesFetched(DevicesFetched m)
    {
        ReportRecovered(); // a parsed fetch is a successful round-trip — clear any prior failure
        _activeDeviceId = m.Playback.ActiveDeviceId;

        // 1) Discover any speaker we don't yet track. Id/name reconciliation is a v1 no-op:
        //    RegisterDeviceForPolling doesn't carry the accepted device's friendly name, so we can't
        //    cheaply detect an id rotation. A rotated Spotify device id therefore creates a duplicate
        //    twin the user can delete (acceptable v1; full reconciliation is a follow-up).
        foreach (var d in m.Devices)
        {
            if (GetDeviceId(d.Id) is not null) continue;             // already accepted by id
            if (_accepted.Count > 0 && AcceptedNameMatches(d.Name)) continue; // reconcile-by-name guard
            Discover(Guid.NewGuid(), d.Id, SpotifyCapabilities.Build(),
                new Dictionary<string, string> { ["name"] = d.Name }, SpotifyCapabilities.DeviceClass);
        }
        // Also surface the central "Spotify Player" device (control-from-one-place + device picker).
        if (GetDeviceId(PlayerNativeId) is null)
            Discover(Guid.NewGuid(), PlayerNativeId, SpotifyCapabilities.BuildPlayer(),
                new Dictionary<string, string> { ["name"] = "Spotify Player" }, SpotifyCapabilities.DeviceClass);

        // 2) Persist any live volumes that changed.
        var changed = false;
        foreach (var d in m.Devices)
            if (d.VolumePercent is int v && (!_volumes.TryGetValue(d.Id, out var cur) || cur != v))
            {
                _volumes[d.Id] = v;
                changed = true;
            }
        if (changed) _ = PersistVolumesAsync();

        // 3) Fan per-speaker state out to accepted speaker twins (the central player is not a real
        //    Connect device, so exclude it and populate it separately below).
        var speakers = _accepted.Where(kv => kv.Key != PlayerNativeId).ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var (deviceId, updates) in SpotifyFanOut.Build(m.Playback, m.Devices, speakers, _volumes))
            foreach (var (key, value) in updates)
                ReportState(deviceId, key, value);

        // 3b) The central "Spotify Player" device: global playback state + the full device list for its
        //     picker (zones) + the active device id (zone).
        if (GetDeviceId(PlayerNativeId) is Guid playerId)
        {
            ReportState(playerId, "playback", m.Playback.IsPlaying);
            ReportState(playerId, "now_playing", m.Playback.NowPlaying);
            if (m.Playback.ActiveVolumePercent is int vol) ReportState(playerId, "volume", vol);
            ReportState(playerId, "zones", m.Devices
                .Select(d => (object)new Dictionary<string, object> { ["id"] = d.Id, ["name"] = d.Name, ["active"] = d.IsActive })
                .ToList());
            if (m.Playback.ActiveDeviceId is string az) ReportState(playerId, "zone", az);
        }
    }

    // v1: no cheap access to the accepted device's friendly name (RegisterDeviceForPolling carries
    // only the native id), so this guard is a no-op. See the id-rotation note in OnDevicesFetched.
    private bool AcceptedNameMatches(string name) => false;

    // Persists _volumes, swallowing failures (e.g. two overlapping saves — a slider drag can fire a
    // command save and a fetch-driven save close together — racing on the underlying file and
    // throwing IOException). A lost persist just means the cached volume is briefly stale; it must
    // never fault the caller's fire-and-forget task or abort a command handler mid-flight.
    private async Task PersistVolumesAsync()
    {
        try { await _volumeStore.SaveAsync(_volumes); }
        catch (Exception ex) { Log.Warning(ex, "Spotify volume persist failed"); }
    }

    // --- HTTP -----------------------------------------------------------------------------------

    // Returns the response body ("" for 204), or null for a rate-limited (429) request — Spotify's
    // API being throttled is expected, non-error behavior, not a connectivity failure. Any other
    // non-success status or transport exception is thrown so the caller (FetchAllAsync) can report
    // it as a real API failure instead of silently treating it as empty state.
    private async Task<string?> GetAsync(string path, string token)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, ApiBase + path);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var resp = await _http!.SendAsync(req, CancellationToken.None);
        if (resp.StatusCode == HttpStatusCode.NoContent) return "";
        if (resp.StatusCode == (HttpStatusCode)429) { Log.Debug("Spotify rate-limited on {Path}", path); return null; }
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Spotify GET {path} -> {(int)resp.StatusCode}");
        return await resp.Content.ReadAsStringAsync();
    }

    // Returns null on success (including 403 — Spotify Premium is required, an account limitation
    // rather than a connectivity failure), or a concrete error message on a real API/transport failure.
    private async Task<string?> SendAsync(SpotifyRequest spec, string token, string capabilityKey)
    {
        var url = ApiBase + spec.Path;
        var query = string.Join("&", spec.Query.Where(kv => kv.Value is not null)
            .Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value!)}"));
        if (query.Length > 0) url += "?" + query;

        using var req = new HttpRequestMessage(spec.Method, url);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        if (spec.JsonBody is not null)
            req.Content = new StringContent(spec.JsonBody, Encoding.UTF8, "application/json");

        try
        {
            using var resp = await _http!.SendAsync(req, CancellationToken.None);
            if (resp.StatusCode == HttpStatusCode.Forbidden)
            {
                Log.Warning("Spotify command {Key} forbidden (403) — Spotify Premium is required", capabilityKey);
                return null;
            }
            if (!resp.IsSuccessStatusCode)
            {
                var error = $"Spotify command {capabilityKey} -> {(int)resp.StatusCode}";
                Log.Warning(error);
                return error;
            }
            return null;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Spotify command {Key} failed", capabilityKey);
            return ex.Message;
        }
    }

    private static int ToVolume(object v) => Math.Clamp(v switch
    {
        double d => (int)Math.Round(d),
        int i => i,
        long l => (int)l,
        string s when double.TryParse(s, out var d) => (int)Math.Round(d),
        _ => 0,
    }, 0, 100);
}
