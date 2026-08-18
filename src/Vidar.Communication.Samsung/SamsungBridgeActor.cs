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
    public static Props Props() => Akka.Actor.Props.Create(() => new SamsungBridgeActor());

    private readonly Dictionary<string, IActorRef> _children = new();   // deviceId(nativeId) -> child
    private readonly Dictionary<IActorRef, string> _childIds = new();
    private readonly Dictionary<string, (SamsungConfig Cfg, Guid DeviceId)> _pending = new();
    // What each child needs to re-announce itself: the device id and the settings it was configured
    // with. Kept because capabilities are re-published later, once the TV has been reached.
    private readonly Dictionary<string, (Guid DeviceId, Dictionary<string, string> Settings)> _registered = new();

    private static readonly TimeSpan PairTimeout = TimeSpan.FromSeconds(30);

    private sealed record ProbeResult(string Host, SamsungDeviceInfo? Info, string? Token, string? Error);

    /// <summary>Sent by a device actor once it has reached its TV and knows what it is, so the
    /// bridge can publish the capability set that model actually supports.</summary>
    public sealed record SamsungCapabilitiesLearned(string NativeId, bool FrameTv);

    public SamsungBridgeActor()
    {
        Receive<DeviceCommand>(cmd =>
        {
            if (_children.TryGetValue(cmd.NativeId, out var child)) child.Forward(cmd);
            else Log.Warning("No Samsung child for {NativeId}", cmd.NativeId);
        });

        Receive<DiscoverSamsungDevice>(msg =>
        {
            Log.Info("Probing Samsung TV at {Host}", msg.Host);
            ProbeAsync(msg.Host).PipeTo(Self,
                failure: ex => new ProbeResult(msg.Host, null, null, ex.Message));
        });

        Receive<ProbeResult>(r =>
        {
            if (r.Info is null)
            {
                Log.Warning("Samsung probe of {Host} failed: {Error}", r.Host, r.Error ?? "no device info");
                return;
            }
            if (string.IsNullOrEmpty(r.Token))
            {
                Log.Warning("Samsung probe of {Host} got no pairing token (was the on-TV Allow prompt accepted?)", r.Host);
                return;
            }

            var nativeId = string.IsNullOrEmpty(r.Info.Id) ? r.Host : r.Info.Id;
            var deviceId = GetDeviceId(nativeId) ?? Guid.NewGuid();
            var name = string.IsNullOrEmpty(r.Info.Name) ? $"Samsung TV ({r.Host})" : r.Info.Name;

            Discover(deviceId, nativeId, SamsungCapabilities.Build(SamsungAppCatalog.Default, r.Info.FrameTv),
                new Dictionary<string, string>
                {
                    ["host"] = r.Host,
                    ["mac"] = r.Info.Mac,
                    ["token"] = r.Token!,
                    ["model"] = r.Info.Model,
                    ["name"] = name,
                    ["frameTv"] = r.Info.FrameTv ? "true" : "false",
                });
            Log.Info("Discovered Samsung TV {Name} ({NativeId}) at {Host}", name, nativeId, r.Host);
        });

        // A child reports what the TV turned out to be, once it has actually reached it. Announcing
        // at registration time instead would race the host's subscription to the discovery topic
        // (the publish dead-letters), and would only ever know what the stored settings said — which
        // on a TV onboarded by an older build is both incomplete and, for frameTv, often absent.
        Receive<SamsungCapabilitiesLearned>(m =>
        {
            if (!_registered.TryGetValue(m.NativeId, out var reg)) return;
            Discover(reg.DeviceId, m.NativeId,
                SamsungCapabilities.Build(SamsungAppCatalog.Default, m.FrameTv), reg.Settings);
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

    protected override void OnPluginRegistered(bool enabled, Dictionary<string, string> settings,
        List<RegisterDeviceForPolling> registrations) => PublishStatus("running", _children.Count);

    protected override void OnConfigChanged(bool enabled, Dictionary<string, string> settings) =>
        PublishStatus(enabled ? "running" : "stopped", _children.Count);

    protected override void OnDeviceRegistered(Guid deviceId, string nativeId, RegisterDeviceForPolling registration)
    {
        _registered[nativeId] = (deviceId, registration.Settings ?? new Dictionary<string, string>());
        SpawnOrRestart(nativeId, deviceId, ConfigFromRegistration(registration));
        PublishStatus("running", _children.Count);
    }

    // ── Config mapping (static: unit-tested) ────────────────────────────────

    public static SamsungConfig ConfigFromRegistration(RegisterDeviceForPolling reg)
    {
        var s = reg.Settings ?? new Dictionary<string, string>();
        return new SamsungConfig(
            s.GetValueOrDefault("host", reg.Host),
            reg.NativeId,
            s.GetValueOrDefault("mac", ""),
            s.GetValueOrDefault("token", ""),
            s.GetValueOrDefault("model", ""),
            s.GetValueOrDefault("name", reg.NativeId),
            string.Equals(s.GetValueOrDefault("frameTv", ""), "true", StringComparison.OrdinalIgnoreCase));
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
