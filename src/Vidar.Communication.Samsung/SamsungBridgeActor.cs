using Akka.Actor;
using Akka.Event;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;

namespace Vidar.Communication.Samsung;

// Local, add-by-IP integration modelled on BambuBridgeActor (NOT a cloud-account manifest). A TV is
// probed by IP: we read its identity over REST, open a pairing WebSocket so the TV shows its "Allow"
// prompt, capture the granted token, and publish it into the standard discovered-devices pipeline.
// On accept, per-device settings (host, mac, token, …) arrive via RegisterDeviceForPolling.Settings
// and one child actor is spawned.
public sealed class SamsungBridgeActor : PluginActorBase
{
    protected override string PluginId => "samsung";

    // How this integration presents itself (see PluginManifest). Lists are built with
    // `new List<T> { ... }` on purpose: never a collection expression in a cluster message.
    public static readonly PluginManifest ManifestDefinition = new(
        "Samsung TV",
        "\U0001F4FA",
        "Samsung Tizen Smart TVs over the local network. Add a TV by IP on the Setup page and accept the Allow prompt on the TV.",
        new List<PluginField>(),
        new List<PluginAction>
        {
            new("add-device", "Add Samsung TV by IP", PluginActionKind.AddDevice,
                new List<PluginField>
                {
                    new("host", "TV IP", Placeholder: "TV IP (e.g. 192.168.1.60)", Required: true),
                },
                "Enter the TV's IP address. Your TV will show an Allow prompt — accept it with the remote to pair. It appears here once paired (this can take up to 30 seconds)."),
        },
        DeviceSettings: new List<PluginField>
        {
            new("host", "Host / IP", Placeholder: "192.168.1.60",
                Help: "The TV's network address. Change it when the TV got a new IP."),
            new("extraApps", "Extra apps", Placeholder: "Name=appId, Name=appId",
                Help: "Apps to offer besides the ones the TV lists itself, as Name=appId pairs separated by commas."),
        });

    // The device card this plugin delivers itself (ui/card.tsx, built to ui/dist/card.js and
    // embedded as `ui.card.js`). It applies to all of this integration's devices — every TV —
    // and presents every capability. Declared only when the module is embedded: a worker built
    // without its UI announces no card and its devices get the platform's own controls.
    public static readonly PluginUiCard UiCard = new("card.js");

    protected override PluginManifest Manifest => ManifestDefinition with { Ui = EmbeddedUi(UiCard) };

    public static Props Props() => Akka.Actor.Props.Create(() => new SamsungBridgeActor());

    // Test seam: lets a test stand in for the real REST + pairing-WebSocket probe.
    public static Props Props(Func<string, Task<ProbeResult>> probe) =>
        Akka.Actor.Props.Create(() => new SamsungBridgeActor(probe));

    private readonly Dictionary<string, IActorRef> _children = new();   // deviceId(nativeId) -> child
    private readonly Dictionary<IActorRef, string> _childIds = new();
    private readonly Dictionary<string, (SamsungConfig Cfg, Guid DeviceId)> _pending = new();
    // What each child needs to re-announce itself: the device id and the settings it was configured
    // with. Kept because capabilities are re-published later, once the TV has been reached.
    private readonly Dictionary<string, (Guid DeviceId, Dictionary<string, string> Settings)> _registered = new();

    private static readonly TimeSpan PairTimeout = TimeSpan.FromSeconds(30);

    public sealed record ProbeResult(string Host, SamsungDeviceInfo? Info, string? Token, string? Error);

    private readonly Func<string, Task<ProbeResult>> _probe;

    /// <summary>Sent by a device actor once it has reached its TV and knows what it is, so the
    /// bridge can publish the capability set that model actually supports.</summary>
    public sealed record SamsungCapabilitiesLearned(string NativeId, bool FrameTv,
        IReadOnlyList<(int Index, string Name)>? Apps = null);

    public SamsungBridgeActor() : this(ProbeAsync) { }

    public SamsungBridgeActor(Func<string, Task<ProbeResult>> probe)
    {
        _probe = probe;

        Receive<DeviceCommand>(cmd =>
        {
            if (_children.TryGetValue(cmd.NativeId, out var child)) child.Forward(cmd);
            else Log.Warning("No Samsung child for {NativeId}", cmd.NativeId);
        });

        Receive<ProbeResult>(r =>
        {
            if (r.Info is null)
            {
                Log.Warning("Samsung add-device probe failed: {Error}", r.Error ?? "no device info");
                return;
            }
            if (string.IsNullOrEmpty(r.Token))
            {
                Log.Warning("Samsung add-device probe got no pairing token (was the on-TV Allow prompt accepted?)");
                return;
            }

            var nativeId = string.IsNullOrEmpty(r.Info.Id) ? r.Host : r.Info.Id;
            var deviceId = GetDeviceId(nativeId) ?? Guid.NewGuid();
            var name = string.IsNullOrEmpty(r.Info.Name) ? $"Samsung TV ({r.Host})" : r.Info.Name;

            Discover(deviceId, nativeId, SamsungCapabilities.Build(SamsungAppCatalog.FirstOffer, r.Info.FrameTv),
                new Dictionary<string, string>
                {
                    ["host"] = r.Host,
                    ["mac"] = r.Info.Mac,
                    ["token"] = r.Token!,
                    ["model"] = r.Info.Model,
                    ["name"] = name,
                    ["frameTv"] = r.Info.FrameTv ? "true" : "false",
                }, SamsungCapabilities.DeviceClass);
            Log.Info("Discovered Samsung TV {Name} ({NativeId})", name, nativeId);
        });

        // A child reports what the TV turned out to be, once it has actually reached it. Announcing
        // at registration time instead would race the host's subscription to the discovery topic
        // (the publish dead-letters), and would only ever know what the stored settings said — which
        // on a TV onboarded by an older build is both incomplete and, for frameTv, often absent.
        Receive<SamsungCapabilitiesLearned>(m =>
        {
            if (!_registered.TryGetValue(m.NativeId, out var reg)) return;
            Discover(reg.DeviceId, m.NativeId,
                // Apps is null when the TV could not be asked: keep offering the default list then.
                m.Apps is null
                    ? SamsungCapabilities.Build(SamsungAppCatalog.FirstOffer, m.FrameTv)
                    : SamsungCapabilities.Build(m.Apps, m.FrameTv),
                reg.Settings,
                SamsungCapabilities.DeviceClass);
            Log.Info("Announced Samsung capabilities for {NativeId} (frame: {Frame})", m.NativeId, m.FrameTv);
        });

        Receive<Terminated>(t =>
        {
            if (!_childIds.TryGetValue(t.ActorRef, out var id)) return;
            _childIds.Remove(t.ActorRef);
            if (_pending.TryGetValue(id, out var p)) { _pending.Remove(id); SpawnChild(id, p.Cfg, p.DeviceId); }
            else if (_children.TryGetValue(id, out var cur) && cur.Equals(t.ActorRef)) _children.Remove(id);
        });
    }

    // ── PluginActorBase overrides ───────────────────────────────────────────

    // "add-device": pairing waits on a human accepting the on-TV Allow prompt (up to 30 s), so the
    // asker is told `pending` as soon as the probe starts; the TV shows up in the discovered list
    // once paired. Input values are not logged.
    protected override void OnAction(InvokePluginAction action)
    {
        if (action.ActionId != "add-device")
        {
            base.OnAction(action);
            return;
        }

        var host = action.Values.GetValueOrDefault("host", "").Trim();
        if (host.Length == 0)
        {
            Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "TV IP is required"));
            return;
        }

        Log.Info("Probing a Samsung TV (add-device)");
        _probe(host).PipeTo(Self, failure: ex => new ProbeResult(host, null, null, ex.Message));
        Sender.Tell(new PluginActionResult(PluginActionOutcome.Pending,
            $"Connecting to the TV at {host}. Accept the Allow prompt on the TV with the remote; it will appear in the discovered list once paired."));
    }

    public const string AppLayoutResource = "apps/layout";

    // A device's resources (its apps, a Frame's pictures) are served by its own actor, which
    // answers the asker directly. The one exception is storing how the owner arranged the apps:
    // that is kept as a setting of this plugin, and only the bridge can store those.
    protected override void OnDeviceResource(DeviceResourceRequest request)
    {
        if (request.Path.Trim('/') == AppLayoutResource)
        {
            if (string.Equals(request.Method, "POST", StringComparison.OrdinalIgnoreCase)) StoreAppLayout(request);
            else Sender.Tell(DeviceResourceResult.Error(405, "The arrangement is read with the apps and stored with POST"));
            return;
        }
        if (_children.TryGetValue(request.NativeId, out var child)) child.Forward(request);
        else Sender.Tell(DeviceResourceResult.Error(503, "The TV is not connected"));
    }

    // Stored as one of the plugin's own settings, one key per TV: the host merges it into the
    // stored config (UpdatePluginSettings) and nothing re-registers the device, so the TV's actor
    // keeps running. The actor is told right away; the host's answer (OnConfigChanged) repeats it.
    private void StoreAppLayout(DeviceResourceRequest request)
    {
        if (!_registered.ContainsKey(request.NativeId))
        {
            Sender.Tell(DeviceResourceResult.Error(404, "This TV is not set up"));
            return;
        }
        var layout = request.Body is { Length: > 0 and <= SamsungAppLayout.MaxBytes }
            ? SamsungAppLayout.Parse(System.Text.Encoding.UTF8.GetString(request.Body))
            : null;
        if (layout is null)
        {
            Sender.Tell(DeviceResourceResult.Error(400,
                $"Expected {{\"order\":[app ids],\"hidden\":[app ids]}} with at most {SamsungAppLayout.MaxIds} ids each"));
            return;
        }

        var key = SamsungAppLayout.SettingsKey(request.NativeId);
        if (layout.IsEmpty) SaveSettings(new Dictionary<string, string>(), new List<string> { key });
        else SaveSettings(new Dictionary<string, string> { [key] = layout.ToJson() });
        if (_children.TryGetValue(request.NativeId, out var child))
            child.Tell(new SamsungAppLibraryActor.LayoutChanged(layout));
        Sender.Tell(new DeviceResourceResult(204));
    }

    // What is stored for a TV; a value that does not parse (edited by hand) counts as none.
    private static SamsungAppLayout StoredAppLayout(IReadOnlyDictionary<string, string> settings, string nativeId) =>
        settings.TryGetValue(SamsungAppLayout.SettingsKey(nativeId), out var json)
            ? SamsungAppLayout.Parse(json) ?? SamsungAppLayout.Empty
            : SamsungAppLayout.Empty;

    private void TellAppLayouts(IReadOnlyDictionary<string, string> settings)
    {
        foreach (var (nativeId, child) in _children)
            child.Tell(new SamsungAppLibraryActor.LayoutChanged(StoredAppLayout(settings, nativeId)));
    }

    protected override void OnPluginRegistered(bool enabled, Dictionary<string, string> settings,
        List<RegisterDeviceForPolling> registrations)
    {
        // The TVs' actors were started just before the settings arrived.
        TellAppLayouts(settings);
        PublishStatus("running", _children.Count);
    }

    protected override void OnConfigChanged(bool enabled, Dictionary<string, string> settings)
    {
        TellAppLayouts(settings);
        PublishStatus(enabled ? "running" : "stopped", _children.Count);
    }

    protected override void OnDeviceRegistered(Guid deviceId, string nativeId, RegisterDeviceForPolling registration)
    {
        _registered[nativeId] = (deviceId, registration.Settings);
        SpawnOrRestart(nativeId, deviceId, ConfigFromRegistration(registration));
        PublishStatus("running", _children.Count);
    }

    // ── Config mapping (static: unit-tested) ────────────────────────────────

    public static SamsungConfig ConfigFromRegistration(RegisterDeviceForPolling reg)
    {
        var s = reg.Settings;
        return new SamsungConfig(
            s.GetValueOrDefault("host", ""),
            reg.NativeId,
            s.GetValueOrDefault("mac", ""),
            s.GetValueOrDefault("token", ""),
            s.GetValueOrDefault("model", ""),
            s.GetValueOrDefault("name", reg.NativeId),
            string.Equals(s.GetValueOrDefault("frameTv", ""), "true", StringComparison.OrdinalIgnoreCase),
            s.GetValueOrDefault("extraApps", ""));
    }

    // ── Spawn / restart (mirrors BambuBridgeActor) ──────────────────────────

    private void SpawnOrRestart(string id, Guid deviceId, SamsungConfig cfg)
    {
        if (_pending.ContainsKey(id)) { _pending[id] = (cfg, deviceId); return; }
        if (_children.TryGetValue(id, out var existing))
        {
            _pending[id] = (cfg, deviceId);
            _children.Remove(id);
            Context.Watch(existing);
            Context.Stop(existing);
            return;
        }
        SpawnChild(id, cfg, deviceId);
    }

    private void SpawnChild(string id, SamsungConfig cfg, Guid deviceId)
    {
        var child = Context.ActorOf(SamsungTvDeviceActor.Props(cfg, deviceId), $"samsung-device-{Sanitize(id)}");
        _children[id] = child;
        _childIds[child] = id;
        child.Tell(new SamsungAppLibraryActor.LayoutChanged(StoredAppLayout(Settings, id)));
    }

    // Akka actor names can't contain some characters a TV device.id might include.
    private static string Sanitize(string s) =>
        new(s.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());

    // ── Probe (static: no actor state) ──────────────────────────────────────

    // Reads REST identity, then opens a pairing WebSocket (no token) and waits for the user to accept
    // the on-TV "Allow" prompt, which yields the pairing token. Returns identity + token (or an error).
    private static async Task<ProbeResult> ProbeAsync(string host)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var info = await SamsungRestClient.FetchAsync(host, http);
        if (info is null)
            return new ProbeResult(host, null, null, $"no /api/v2/ response from {host} (is it a Samsung Tizen TV, powered on?)");

        var client = new SamsungRemoteClient(host, "Vidar", null);
        using var cts = new CancellationTokenSource(PairTimeout);
        try
        {
            await client.ConnectAsync(cts.Token);
            var loop = client.ReceiveLoopAsync(cts.Token);
            // Poll for the token the receive loop captures once the user accepts on the TV.
            while (!cts.IsCancellationRequested && client.Token is null)
                await Task.Delay(250, cts.Token);
            return new ProbeResult(host, info, client.Token, client.Token is null ? "pairing timed out" : null);
        }
        catch (OperationCanceledException)
        {
            return new ProbeResult(host, info, client.Token, client.Token is null ? "pairing timed out" : null);
        }
        catch (Exception ex)
        {
            return new ProbeResult(host, info, null, ex.Message);
        }
        finally
        {
            await client.CloseAsync();
            client.Dispose();
        }
    }
}
