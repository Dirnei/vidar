using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Event;
using Akka.Hosting;
using Vidar.Core.Messages;
using Vidar.Core.Sharding;

namespace Vidar.Communication.Samsung;

// One actor per accepted Samsung TV. Holds the persistent remote-control WebSocket and dispatches
// commands to it (or a Wake-on-LAN packet for power-on). The local API is a virtual remote, so the
// only readable state is power, polled from REST /api/v2/ every 10 s. Modelled on BambuDeviceActor:
// all network I/O runs off the actor thread via PipeTo/ContinueWith so the mailbox never blocks.
public sealed class SamsungTvDeviceActor : ReceiveActor, IWithTimers
{
    public ITimerScheduler Timers { get; set; } = null!;

    private readonly ILoggingAdapter _log = Context.GetLogger();
    private readonly IActorRef? _shardProxy;
    private readonly IActorRef _mediator;
    private readonly SamsungConfig _cfg;
    private readonly Guid _deviceId;
    private readonly HttpClient _http;
    // app_launch option value -> the app id this TV answers to. Starts as the built-in list (one
    // id each) and is replaced by what the TV says it has once it has been asked (AppsProbed).
    // Option values are stable per app, so a page still showing the old list cannot launch the
    // wrong app: a value this TV does not have simply resolves to nothing.
    private Dictionary<int, string> _appIds = SamsungAppCatalog.Known.ToDictionary(a => a.Index, a => a.Ids[0]);
    private IReadOnlyList<(int Index, string Name)>? _apps;

    private SamsungRemoteClient? _remote;
    private CancellationTokenSource? _receiveCts;
    private bool _online;

    // Frame TVs only: last known art-mode state (null = not yet known). Art mode counts as
    // powered off, because the TV stays awake and reports PowerState "on" while showing art.
    private SamsungRemoteClient? _art;
    // The pictures on a Frame (shown picture, list, thumbnails, upload, delete). It is handed the
    // art channel, every frame arriving on it and a tick per poll; see SamsungArtLibraryActor.
    private readonly IActorRef _artLibrary;
    // The apps the TV lists and their icons, served as resources of the device. It is handed the
    // remote-control channel, every frame arriving on it and the probe result; see
    // SamsungAppLibraryActor. Launching stays here: it is a command.
    private readonly IActorRef _appLibrary;
    private CancellationTokenSource? _artCts;
    private bool? _artModeOn;
    private int _artRequestId;
    private bool? _lastPowerState;
    private int? _lastVolume;
    private bool? _lastMute;
    // Seeded from the persisted config, but re-learned from every REST poll: devices onboarded
    // before this setting existed have no "frameTv" in their stored settings, and FrameTVSupport
    // is in the poll response anyway. Learning it live avoids needing a re-onboard.
    private bool _frameTv;
    // Latched reachability, edge-triggered through ReportHealth: gates the capability announce
    // (below) and drives DeviceHealthy/DeviceUnhealthy to the twin. Null = not observed yet, so
    // the first observation always reports (a TV that's off the network at startup). See ReportHealth.
    private bool? _reachable;
    private int _announcesSent;

    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);

    // Capability announcements go out over DistributedPubSub, whose subscriber registry has to
    // gossip to this node before a publish reaches anyone — a publish with no subscriber yet is
    // dropped silently (observed: DeviceDiscovered dead-lettered 2 s after the worker joined). So
    // the announcement waits well past cluster settling, and repeats a few times because there is
    // no ack to confirm delivery. The receiving end upserts, so repeats are free.
    private static readonly TimeSpan DefaultAnnounceDelay = TimeSpan.FromSeconds(20);
    private const int AnnounceAttempts = 3;
    private readonly TimeSpan _announceDelay;

    private sealed class Connect { public static readonly Connect Instance = new(); }
    private sealed class Reconnect { public static readonly Reconnect Instance = new(); }
    private sealed class PollTick { public static readonly PollTick Instance = new(); }
    private sealed class ConnectArt { public static readonly ConnectArt Instance = new(); }
    private sealed class AnnounceTick { public static readonly AnnounceTick Instance = new(); }
    private sealed class ArtStatusTick { public static readonly ArtStatusTick Instance = new(); }
    private sealed record Connected(SamsungRemoteClient Client);
    private sealed record ConnectFailed(string Error);
    private sealed record PowerObserved(bool? On, bool Reachable, bool FrameTv, int Width = 0, int Height = 0);
    private sealed class WsClosed { public static readonly WsClosed Instance = new(); }
    private sealed record ArtConnected(SamsungRemoteClient Client);
    private sealed record ArtFrame(string Json);
    private sealed record RemoteFrame(SamsungRemoteClient Client, string Json);
    private sealed record VolumeObserved(int? Level);
    private sealed record MuteObserved(bool? Muted);
    private sealed record AppsProbed(IReadOnlyList<(int Index, string Name, string AppId)>? Installed);
    private sealed record CommandFailed(string What, string Reason);
    private sealed record CommandRejected(string What, string Reason);

    /// <param name="httpHandler">Test seam: stands in for the TV's REST interface.</param>
    public static Props Props(SamsungConfig cfg, Guid deviceId, TimeSpan? announceDelay = null,
        ISamsungArtTransfer? artTransfer = null, HttpMessageHandler? httpHandler = null) =>
        Akka.Actor.Props.Create(() => new SamsungTvDeviceActor(cfg, deviceId, announceDelay, artTransfer, httpHandler));

    public SamsungTvDeviceActor(SamsungConfig cfg, Guid deviceId, TimeSpan? announceDelay = null,
        ISamsungArtTransfer? artTransfer = null, HttpMessageHandler? httpHandler = null)
    {
        _cfg = cfg;
        _http = httpHandler is null ? new HttpClient() : new HttpClient(httpHandler);
        _http.Timeout = TimeSpan.FromSeconds(5);
        _deviceId = deviceId;
        _frameTv = cfg.FrameTv;
        _announceDelay = announceDelay ?? DefaultAnnounceDelay;

        var registry = ActorRegistry.For(Context.System);
        registry.TryGet<DeviceTwinRegion>(out _shardProxy); // guarded: unit tests construct without the shard proxy
        _mediator = DistributedPubSub.Get(Context.System).Mediator;
        _artLibrary = Context.ActorOf(
            SamsungArtLibraryActor.Props(cfg.Name, cfg.Host, deviceId, _shardProxy, artTransfer), "art");
        _appLibrary = Context.ActorOf(SamsungAppLibraryActor.Props(cfg.Name, cfg.ExtraApps), "apps");

        ReceiveAsync<Connect>(_ => ConnectAsync());

        Receive<Connected>(m =>
        {
            _remote = m.Client;
            _appLibrary.Tell(new SamsungAppLibraryActor.ChannelOpened(m.Client));
            SetOnline(true);
            // A completed WS handshake is strong positive evidence the TV is reachable - accept it
            // immediately rather than waiting for the next REST poll. A dropped/failed WS alone is
            // NOT treated as the negative counterpart (see WsClosed/ConnectFailed below): some
            // models close the remote socket in standby while REST keeps answering, so a WS failure
            // there is expected, not unhealthy.
            ReportHealth(true, null);
            _log.Info("Samsung TV {Name} connected ({Host})", _cfg.Name, _cfg.Host);
            if (_frameTv) Self.Tell(ConnectArt.Instance);
        });

        // What the TV says on the remote-control channel: only the app library listens (the
        // installed apps and their icons). The TV's greeting can get here before Connected does,
        // so a frame is passed on while no socket is set yet; one of a replaced socket is dropped.
        Receive<RemoteFrame>(m =>
        {
            if (_remote is null || ReferenceEquals(m.Client, _remote))
                _appLibrary.Tell(new SamsungAppLibraryActor.Frame(m.Json));
        });

        // The owner's arrangement of the apps, from the bridge (which stores it).
        Receive<SamsungAppLibraryActor.LayoutChanged>(m => _appLibrary.Forward(m));

        ReceiveAsync<ConnectArt>(_ => ConnectArtAsync());

        Receive<ArtConnected>(m =>
        {
            _art = m.Client;
            _artLibrary.Tell(new SamsungArtLibraryActor.ChannelOpened(m.Client));
            _log.Info("Samsung TV {Name} art-mode channel connected", _cfg.Name);
            RequestArtStatus();
            // That request is dropped if the socket is still completing its channel handshake, and
            // until art mode is known a Frame showing art resolves to "on" from the REST reading
            // alone. Asking again shortly closes that window to seconds instead of a poll interval.
            Timers.StartSingleTimer("art-init", ArtStatusTick.Instance, TimeSpan.FromSeconds(2));
        });

        Receive<ArtStatusTick>(_ => RequestArtStatus());

        Receive<ArtFrame>(m =>
        {
            // Everything about pictures is the library's; art mode on/off is handled here.
            _artLibrary.Tell(new SamsungArtLibraryActor.Frame(m.Json));
            if (SamsungArtMode.ParseArtMode(m.Json) is not bool art) return;
            if (art != _artModeOn)
                _log.Info("Samsung TV {Name} art mode {State}", _cfg.Name, art ? "on" : "off");
            _artModeOn = art;
            // Republished on every observation rather than only on change, for the same reason as
            // VolumeObserved below: a value that never changes would never reappear in a rebuilt twin.
            _shardProxy?.Tell(new DeviceStateUpdate(_deviceId, "art_mode", art));
            PublishPower();
        });

        // Announce what this TV turned out to be, so the host can bring a stale capability set up
        // to date. Held back until the TV has actually answered: announcing a default frameTv=false
        // for a TV we never reached would strip a Frame of its Art Mode toggle.
        Receive<AnnounceTick>(_ =>
        {
            if (_reachable != true) return;
            // Ask the TV which apps it has first; the announcement follows in AppsProbed.
            SamsungRestClient.ProbeAppsAsync(_cfg.Host, SamsungAppCatalog.For(_cfg.ExtraApps), _http)
                .PipeTo(Self, success: r => new AppsProbed(r), failure: _ => new AppsProbed(null));
            if (++_announcesSent >= AnnounceAttempts) Timers.Cancel("announce");
        });

        Receive<AppsProbed>(m =>
        {
            if (m.Installed is not null)
            {
                _appIds = m.Installed.ToDictionary(a => a.Index, a => a.AppId);
                _apps = m.Installed.Select(a => (a.Index, a.Name)).ToList();
                _appLibrary.Tell(new SamsungAppLibraryActor.Probed(m.Installed));
            }
            Context.Parent.Tell(new SamsungBridgeActor.SamsungCapabilitiesLearned(_cfg.DeviceId, _frameTv, _apps));
        });

        Receive<ConnectFailed>(m =>
        {
            _log.Warning("Samsung TV {Name} connect failed: {Error}", _cfg.Name, m.Error);
            SetOnline(false);
            Timers.StartSingleTimer("reconnect", Connect.Instance, ReconnectDelay);
        });

        Receive<WsClosed>(_ =>
        {
            _remote = null;
            _appLibrary.Tell(SamsungAppLibraryActor.ChannelClosed.Instance);
            CloseArt();
            SetOnline(false);
            Timers.StartSingleTimer("reconnect", Connect.Instance, ReconnectDelay);
        });

        Receive<Reconnect>(_ => Timers.StartSingleTimer("reconnect", Connect.Instance, ReconnectDelay));

        Receive<PollTick>(_ =>
        {
            var host = _cfg.Host;
            var http = _http;
            SamsungRestClient.FetchAsync(host, http)
                .PipeTo(Self,
                    success: info => new PowerObserved(info?.PowerOn, info is not null, info?.FrameTv ?? false,
                        info?.Width ?? 0, info?.Height ?? 0),
                    failure: _ => new PowerObserved(null, false, false));

            // Frames also push art_mode_changed, but poll too so a missed event self-corrects.
            RequestArtStatus();
            if (_art is not null) _artLibrary.Tell(SamsungArtLibraryActor.Poll.Instance);

            // Volume/mute live on UPnP, not the remote socket - they have to be polled.
            SamsungUpnp.GetVolumeAsync(host, http)
                .PipeTo(Self, success: v => new VolumeObserved(v));
            SamsungUpnp.GetMuteAsync(host, http)
                .PipeTo(Self, success: m => new MuteObserved(m));
        });

        // Republished on every tick, not only on change: the twin's state is rebuilt when this actor
        // re-registers, and a publish-on-change value that never changes would then never reappear
        // (volume sat at 20 and silently vanished from the UI). Same reasoning as PublishPower.
        Receive<VolumeObserved>(m =>
        {
            if (m.Level is not int level) return;
            _lastVolume = level;
            _shardProxy?.Tell(new DeviceStateUpdate(_deviceId, "volume", level));
        });

        Receive<MuteObserved>(m =>
        {
            if (m.Muted is not bool muted) return;
            _lastMute = muted;
            _shardProxy?.Tell(new DeviceStateUpdate(_deviceId, "mute", muted));
        });

        Receive<PowerObserved>(m =>
        {
            // Transport reachability drives online/offline independently of the socket, so a TV in
            // standby (socket dropped, REST still answering on some models) can still report power.
            _lastPowerState = m.On;
            if (m.Width > 0 && m.Height > 0)
                _artLibrary.Tell(new SamsungArtLibraryActor.PanelResolution(m.Width, m.Height));

            // Only ever latch Frame support ON (an unreachable poll reports false, which must not
            // clear it). Opens the art channel the first time we learn this is a Frame.
            if (m.Reachable && m.FrameTv && !_frameTv)
            {
                _frameTv = true;
                _log.Info("Samsung TV {Name} is a Frame; art mode decides power", _cfg.Name);
            }
            if (_frameTv && _art is null && _remote is not null)
                Self.Tell(ConnectArt.Instance);

            // The authoritative unreachable signal: this REST poll runs every PollInterval
            // regardless of WS state, so a TV that's genuinely off the network (not merely in
            // standby with the remote socket dropped - REST keeps answering there on most models)
            // is caught here within one poll interval. This is also where power previously went
            // stale silently on a failed poll - reporting the transition closes that gap.
            ReportHealth(m.Reachable, m.Reachable ? null : SamsungHealth.UnreachableReason(_cfg.Name, _cfg.Host));

            PublishPower();
        });

        Receive<CommandFailed>(m =>
        {
            _log.Warning("Samsung TV {Name}: {What} failed ({Reason})", _cfg.Name, m.What, m.Reason);
            ReportHealth(false, m.Reason);
        });

        // A command the TV answered but refused is NOT transport-level unreachability: the REST
        // poll (the authoritative reachability signal) keeps running and decides that. Flipping the
        // whole device to unreachable here produced a visible false alarm on models that reject
        // UPnP writes while awake (Art Mode / busy renderer).
        Receive<CommandRejected>(m =>
            _log.Warning("Samsung TV {Name}: {What} rejected ({Reason})", _cfg.Name, m.What, m.Reason));

        // Resources of the device (see DeviceResourceRequest): the apps of every TV, and the
        // pictures of a Frame.
        Receive<DeviceResourceRequest>(request =>
        {
            if (request.Path == "apps" || request.Path.StartsWith("apps/", StringComparison.Ordinal))
                _appLibrary.Forward(request);
            else if (_frameTv) _artLibrary.Forward(request);
            else Sender.Tell(DeviceResourceResult.Error(404, "This TV has no art mode"));
        });

        Receive<DeviceCommand>(cmd =>
        {
            if (cmd.CapabilityKey == SamsungArtLibraryActor.PictureCapability)
            {
                _artLibrary.Forward(cmd);
                return;
            }

            // Launch by the TV's own app id: what the app grid sends, since the TV's list has no
            // stable option values. The numeric app_launch below is untouched.
            if (cmd.CapabilityKey == SamsungCapabilities.AppLaunchIdCapability)
            {
                if (!cmd.Value.TryGetText(out var requested) || !SamsungInstalledApps.IsAppId(requested.Trim()))
                {
                    _log.Warning("Samsung TV {Name}: launch requested with something that is no app id", _cfg.Name);
                    return;
                }
                LaunchApp(requested.Trim(), byId: true);
                return;
            }

            // An open remote socket means the TV is awake (Art Mode included), so power-on can be a
            // key press rather than a magic packet.
            var awake = _remote is { State: System.Net.WebSockets.WebSocketState.Open };
            // The builder resolves an app by position in a list; hand it this TV's id for the
            // requested option value at position 0, or nothing when the TV does not have that app.
            var appIds = Array.Empty<string>();
            var value = cmd.Value;
            if (cmd.CapabilityKey == "app_launch")
            {
                if (cmd.Value.AsInt32() is not { } option || !_appIds.TryGetValue(option, out var appId))
                {
                    _log.Warning("Samsung TV {Name} has no app for option {Option}", _cfg.Name, cmd.Value.ToObject());
                    return;
                }
                appIds = new[] { appId };
                value = 0;
            }
            var frame = SamsungCommandBuilder.Build(cmd.CapabilityKey, value, appIds, awake);
            if (frame is null) return; // read-only / unknown key — nothing to send

            if (frame.Kind == SamsungFrameKind.WakeOnLan)
            {
                RunDetached(() => SamsungWakeOnLan.SendAsync(_cfg.Mac, _cfg.Host), $"WoL {_cfg.Name}");
                return;
            }

            if (frame.Kind is SamsungFrameKind.SetVolume or SamsungFrameKind.SetMute)
            {
                var host = _cfg.Host;
                var http = _http;
                var kind = frame.Kind;
                var n = frame.Number;
                var self = Self; // captured up front: Self must not be touched after an await
                RunDetached(async () =>
                {
                    var ok = kind == SamsungFrameKind.SetVolume
                        ? await SamsungUpnp.SetVolumeAsync(host, n, http)
                        : await SamsungUpnp.SetMuteAsync(host, n != 0, http);
                    if (ok)
                        // Re-read rather than assume the TV accepted the value.
                        self.Tell(PollTick.Instance);
                    else
                        // Previously swallowed entirely. Surfaced now, but as a rejection, not as
                        // unreachability - the REST poll owns that verdict.
                        self.Tell(new CommandRejected($"{kind}",
                            $"{kind} via UPnP rejected by {_cfg.Name} at {host}:9197"));
                }, $"{frame.Kind} on {_cfg.Name}");
                return;
            }

            if (frame.Kind == SamsungFrameKind.SetArtMode)
            {
                var art = _art;
                if (art is null || art.State != System.Net.WebSockets.WebSocketState.Open)
                {
                    _log.Warning("Samsung TV {Name}: art mode requested but the art channel is closed", _cfg.Name);
                    return;
                }
                var json = SamsungArtMode.SetRequest($"vidar-{Interlocked.Increment(ref _artRequestId)}",
                    frame.Number != 0);
                RunDetached(() => art.SendAsync(json), $"set art mode on {_cfg.Name}");
                // Sending only puts bytes on the socket, so read the state back rather than assume.
                // The TV usually pushes art_mode_changed too; this covers the models that don't.
                Timers.StartSingleTimer("art-verify", PollTick.Instance, TimeSpan.FromSeconds(2));
                return;
            }

            if (frame.Kind == SamsungFrameKind.AppLaunch)
            {
                LaunchApp(frame.AppId!, byId: false);
                return;
            }

            var remote = _remote;
            if (remote is null || remote.State != System.Net.WebSockets.WebSocketState.Open)
            {
                // A missed remote press is low-stakes: nudge a reconnect and drop the key rather
                // than queue/block. The next press after reconnect will land.
                Self.Tell(Reconnect.Instance);
                return;
            }
            RunDetached(() => remote.SendAsync(frame.Json), $"send {cmd.CapabilityKey} to {_cfg.Name}");
        });
    }

    protected override void PreStart()
    {
        base.PreStart();
        Self.Tell(Connect.Instance);
        Timers.StartPeriodicTimer("poll", PollTick.Instance, TimeSpan.Zero, PollInterval);
        Timers.StartPeriodicTimer("announce", AnnounceTick.Instance, _announceDelay, _announceDelay);
    }

    protected override void PostStop()
    {
        _receiveCts?.Cancel();
        try { _remote?.CloseAsync().GetAwaiter().GetResult(); } catch { }
        _remote?.Dispose();
        try { _art?.CloseAsync().GetAwaiter().GetResult(); } catch { }
        CloseArt();
        _http.Dispose();
        base.PostStop();
    }

    // Launching is a REST POST (the ed.apps.launch socket event is ignored by newer models).
    // An id given by the caller may simply not exist on this TV, which the TV answers with a
    // refusal: that is logged, not taken as "unreachable" (the REST poll owns that verdict).
    private void LaunchApp(string appId, bool byId)
    {
        var host = _cfg.Host;
        var name = _cfg.Name;
        var http = _http;
        var self = Self; // captured up front: Self must not be touched after an await
        RunDetached(async () =>
        {
            if (await SamsungRestClient.LaunchAppAsync(host, appId, http)) return;
            var reason = $"launch of {appId} rejected by {name} at {host}:8001";
            self.Tell(byId ? new CommandRejected("app launch", reason) : new CommandFailed("app launch", reason));
        }, $"launch {appId} on {name}");
    }

    private async Task ConnectAsync()
    {
        _receiveCts?.Cancel();
        if (_remote is not null) _appLibrary.Tell(SamsungAppLibraryActor.ChannelClosed.Instance);
        _remote?.Dispose();
        _remote = null;

        var client = new SamsungRemoteClient(_cfg.Host, "Vidar", string.IsNullOrEmpty(_cfg.Token) ? null : _cfg.Token);
        using var timeout = new CancellationTokenSource(ConnectTimeout);
        try
        {
            await client.ConnectAsync(timeout.Token);
        }
        catch (Exception ex)
        {
            client.Dispose();
            Self.Tell(new ConnectFailed(ex.Message));
            return;
        }

        var cts = new CancellationTokenSource();
        _receiveCts = cts;
        var self = Self;
        client.MessageReceived += json => self.Tell(new RemoteFrame(client, json));
        // Background receive loop; when it returns (socket closed/faulted) tell the actor to reconnect.
        _ = client.ReceiveLoopAsync(cts.Token).ContinueWith(_ => self.Tell(WsClosed.Instance), TaskScheduler.Default);

        Self.Tell(new Connected(client));
    }

    // The Frame's art-mode channel. Failure here is non-fatal: power simply falls back to the
    // plain REST reading (SamsungArtMode.ResolvePower), which is what non-Frame models use.
    private async Task ConnectArtAsync()
    {
        CloseArt();
        if (!_frameTv) return;

        var client = SamsungRemoteClient.ForArtChannel(
            _cfg.Host, "Vidar", string.IsNullOrEmpty(_cfg.Token) ? null : _cfg.Token);
        using var timeout = new CancellationTokenSource(ConnectTimeout);
        try
        {
            await client.ConnectAsync(timeout.Token);
        }
        catch (Exception ex)
        {
            client.Dispose();
            _log.Warning("Samsung TV {Name} art-mode channel failed: {Error}", _cfg.Name, ex.Message);
            return;
        }

        var cts = new CancellationTokenSource();
        _artCts = cts;
        var self = Self;
        client.MessageReceived += json => self.Tell(new ArtFrame(json));
        _ = client.ReceiveLoopAsync(cts.Token);

        self.Tell(new ArtConnected(client));
    }

    private void RequestArtStatus()
    {
        var art = _art;
        if (art is null || art.State != System.Net.WebSockets.WebSocketState.Open) return;
        var id = $"vidar-{Interlocked.Increment(ref _artRequestId)}";
        RunDetached(() => art.SendAsync(SamsungArtMode.StatusRequest(id)), $"art status {_cfg.Name}");
    }

    private void CloseArt()
    {
        _artCts?.Cancel();
        _artCts = null;
        _art?.Dispose();
        if (_art is not null) _artLibrary.Tell(SamsungArtLibraryActor.ChannelClosed.Instance);
        _art = null;
        _artModeOn = null; // unknown again until the channel reports; power falls back to REST
    }

    // Resolved power: on a Frame, art mode reads as off even though PowerState stays "on".
    private void PublishPower()
    {
        if (SamsungArtMode.ResolvePower(_lastPowerState, _frameTv, _artModeOn) is bool on)
            _shardProxy?.Tell(new DeviceStateUpdate(_deviceId, "power", on));
    }

    private void RunDetached(Func<Task> action, string what)
    {
        action().ContinueWith(t =>
        {
            if (t.IsFaulted)
                _log.Warning(t.Exception!.Flatten().InnerException, "Samsung {What} failed", what);
        }, TaskScheduler.Default);
    }

    private void SetOnline(bool online)
    {
        if (_online == online) return;
        _online = online;
        _mediator.Tell(new Publish("application-status",
            new ApplicationStatusUpdate($"samsung/{_cfg.DeviceId}", online ? "online" : "offline", 1)));
    }

    // Per-device health for the twin, edge-triggered off _reachable so a flapping poll doesn't
    // spam DeviceUnhealthy/DeviceHealthy once per tick. This actor doesn't extend PluginActorBase
    // (it's a per-device child, not the bridge), so it sends the raw twin messages directly - same
    // way it already sends DeviceStateUpdate.
    private void ReportHealth(bool reachable, string? reason)
    {
        if (SamsungHealth.ReportOn(_reachable, reachable) is not bool changed) return;
        _reachable = changed;
        _shardProxy?.Tell(changed
            ? new DeviceHealthy(_deviceId)
            : new DeviceUnhealthy(_deviceId, reason ?? SamsungHealth.UnreachableReason(_cfg.Name, _cfg.Host)));
    }
}
