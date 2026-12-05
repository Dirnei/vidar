using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Event;
using Akka.Hosting;
using Akka.Streams;
using Akka.Streams.Dsl;
using System.Threading.Channels;
using MQTTnet;
using Vidar.Core.Messages;
using Vidar.Core.Sharding;
using Vidar.Core.Wire;

namespace Vidar.Communication.Bambu;

// One actor per accepted Bambu printer. Holds the single TLS MQTT connection to the printer's
// local LAN broker (built-in on the printer itself, not a shared broker): publishes commands to
// "device/{serial}/request", consumes state reports from "device/{serial}/report", maps them onto
// the device twin, and manages on-demand camera snapshots (via a short-lived ffmpeg RTSP capture).
public sealed class BambuDeviceActor : ReceiveActor, IWithTimers
{
    public ITimerScheduler Timers { get; set; } = null!;

    private readonly ILoggingAdapter _log = Context.GetLogger();
    private readonly IMaterializer _materializer;
    private readonly IActorRef? _shardProxy;
    private readonly IActorRef _mediator;
    private readonly BambuConfig _cfg;
    private readonly Guid _deviceId;
    private readonly string _reportTopic;
    private readonly string _requestTopic;

    private IMqttClient? _mqttClient;
    private Channel<string>? _inbound;
    private byte[]? _latestJpeg;
    private string? _lastState;
    // null = never evaluated yet, so the first connect attempt (success or failure) always
    // reports a health transition instead of being swallowed by the "no change" guard below.
    private bool? _online;
    private bool _captureInFlight;

    // Fixed backoff for reconnecting to the printer's local broker (no cloud rate limits here).
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SnapshotTimeout = TimeSpan.FromSeconds(15);

    // Internal (rather than private) so tests can re-trigger a connect attempt directly,
    // proving the edge-triggered dedup on repeated failures without waiting out ReconnectDelay.
    internal sealed class Connect { public static readonly Connect Instance = new(); }
    private sealed record MqttDisconnected(string Reason);
    private sealed record AutoSnapshot;
    private sealed record SnapshotCaptured(byte[]? Jpeg, string? Error);
    private sealed record SnapshotForRequest(byte[]? Jpeg, string? Error, IActorRef ReplyTo);
    private sealed record StateObserved(string State);

    public static Props Props(BambuConfig cfg, Guid deviceId) =>
        Akka.Actor.Props.Create(() => new BambuDeviceActor(cfg, deviceId));

    public BambuDeviceActor(BambuConfig cfg, Guid deviceId)
    {
        _cfg = cfg;
        _deviceId = deviceId;
        _reportTopic = $"device/{cfg.Serial}/report";
        _requestTopic = $"device/{cfg.Serial}/request";
        _materializer = Context.Materializer();

        var registry = ActorRegistry.For(Context.System);
        registry.TryGet<DeviceTwinRegion>(out _shardProxy); // guarded: unit tests construct without the shard proxy registered
        _mediator = DistributedPubSub.Get(Context.System).Mediator;

        ReceiveAsync<Connect>(_ => ConnectAsync());
        Receive<MqttDisconnected>(m =>
        {
            // The connection was up and dropped out from under us (broker restart, wifi blip,
            // printer power-cycle): edge-triggered by SetOnline, so this only reports once per
            // episode even though the MQTT client's own retry keeps firing DisconnectedAsync.
            SetOnline(false, $"printer MQTT disconnected: {m.Reason}");
            Timers.StartSingleTimer("reconnect", Connect.Instance, ReconnectDelay);
        });

        Receive<DeviceCommand>(cmd =>
        {
            if (cmd.CapabilityKey == "camera_snapshot")
            {
                Self.Tell(new AutoSnapshot());
                return;
            }
            var payload = BambuCommandBuilder.Build(cmd.CapabilityKey, cmd.Value);
            if (payload != null)
            {
                PublishRequest(payload).ContinueWith(t =>
                {
                    if (t.IsFaulted)
                        _log.Warning(t.Exception!.Flatten().InnerException, "Bambu {Serial} publish failed for {Key}", _cfg.Serial, cmd.CapabilityKey);
                }, TaskScheduler.Default);
            }
        });

        Receive<CaptureSnapshot>(_ =>
        {
            if (_latestJpeg != null)
            {
                Sender.Tell(new SnapshotResult(_latestJpeg));
                Self.Tell(new AutoSnapshot()); // refresh the cache for the next ask
                return;
            }

            // Cache miss: capture a fresh frame and reply when it lands, without blocking the
            // actor's mailbox (PipeTo runs the capture off-thread and delivers the result as a
            // normal message, so DeviceCommand/reconnect/etc. keep flowing in the meantime).
            var replyTo = Sender;
            BambuSnapshot.CaptureAsync(_cfg.Host, _cfg.AccessCode, SnapshotTimeout, CancellationToken.None)
                .PipeTo(Self, success: r => new SnapshotForRequest(r.Jpeg, r.Error, replyTo),
                              failure: ex => new SnapshotForRequest(null, ex.Message, replyTo));
        });

        Receive<SnapshotForRequest>(m =>
        {
            if (m.Jpeg != null) _latestJpeg = m.Jpeg;
            else if (m.Error != null)
                _log.Warning("Bambu {Serial} snapshot failed: {Error}", _cfg.Serial, m.Error);
            m.ReplyTo.Tell(new SnapshotResult(m.Jpeg,
                m.Jpeg is null ? "No snapshot available (printer offline or camera disabled)" : null));
        });

        Receive<AutoSnapshot>(_ =>
        {
            if (_captureInFlight) return;
            _captureInFlight = true;
            BambuSnapshot.CaptureAsync(_cfg.Host, _cfg.AccessCode, SnapshotTimeout, CancellationToken.None)
                .PipeTo(Self, success: r => new SnapshotCaptured(r.Jpeg, r.Error),
                              failure: ex => new SnapshotCaptured(null, ex.Message));
        });

        Receive<SnapshotCaptured>(m =>
        {
            _captureInFlight = false;
            if (m.Jpeg != null) _latestJpeg = m.Jpeg;
            // Auto-captures fire on every terminal transition; a failure here (e.g. Liveview off)
            // is expected noise, so log at Debug rather than spamming Warning.
            else if (m.Error != null)
                _log.Debug("Bambu {Serial} auto-snapshot skipped: {Error}", _cfg.Serial, m.Error);
        });

        // Folded in here (rather than added post-construction) because Akka.NET Receive<T>
        // handlers must be registered from inside the constructor. A state transition into a
        // terminal state (finish/fail/pause) triggers a fresh snapshot for the device history.
        Receive<StateObserved>(m =>
        {
            if (IsTerminal(m.State) && m.State != _lastState) Self.Tell(new AutoSnapshot());
            _lastState = m.State;
        });
    }

    protected override void PreStart()
    {
        base.PreStart();
        Self.Tell(Connect.Instance);
    }

    protected override void PostStop()
    {
        _inbound?.Writer.TryComplete();
        try { _mqttClient?.DisconnectAsync().GetAwaiter().GetResult(); } catch { }
        _mqttClient?.Dispose();
        base.PostStop();
    }

    private Task PublishRequest(string payload) =>
        _mqttClient?.PublishStringAsync(_requestTopic, payload) ?? Task.CompletedTask;

    private async Task ConnectAsync()
    {
        try
        {
            _inbound?.Writer.TryComplete();

            if (_mqttClient != null)
            {
                try { await _mqttClient.DisconnectAsync(); } catch { }
                _mqttClient.Dispose();
                _mqttClient = null;
            }

            var factory = new MqttClientFactory();
            _mqttClient = factory.CreateMqttClient();

            _inbound = Channel.CreateBounded<string>(1000);
            var inbound = _inbound;
            _mqttClient.ApplicationMessageReceivedAsync += e =>
            {
                var s = e.ApplicationMessage.ConvertPayloadToString();
                if (s != null) inbound.Writer.TryWrite(s);
                return Task.CompletedTask;
            };
            var self = Self;
            _mqttClient.DisconnectedAsync += e =>
            {
                var reason = e.Exception?.Message ?? e.ReasonString ?? e.Reason.ToString();
                self.Tell(new MqttDisconnected(reason));
                return Task.CompletedTask;
            };

            var result = await _mqttClient.ConnectAsync(BambuMqttOptions.Build(_cfg.Host, 8883, _cfg.AccessCode));
            if (result.ResultCode != MqttClientConnectResultCode.Success)
            {
                _log.Warning("Bambu {Serial} broker connect: {Code}", _cfg.Serial, result.ResultCode);
                SetOnline(false, $"cannot connect: {result.ResultCode}");
                Timers.StartSingleTimer("reconnect", Connect.Instance, ReconnectDelay);
                return;
            }

            await PublishRequest("""{"pushing":{"command":"pushall","sequence_id":"0"}}""");
            await _mqttClient.SubscribeAsync(new MqttTopicFilterBuilder().WithTopic(_reportTopic).WithAtMostOnceQoS().Build());

            StartInboundStream();
            SetOnline(true);
            _log.Info("Bambu {Serial} connected to {Host}:8883", _cfg.Serial, _cfg.Host);
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Bambu {Serial} connect failed", _cfg.Serial);
            SetOnline(false, $"cannot connect: {ex.Message}");
            Timers.StartSingleTimer("reconnect", Connect.Instance, ReconnectDelay);
        }
    }

    private void StartInboundStream()
    {
        var self = Self;
        var deviceId = _deviceId;
        var shard = _shardProxy;
        var log = _log;
        var serial = _cfg.Serial;

        ChannelSource.FromReader(_inbound!.Reader)
            .SelectMany(payload =>
            {
                try
                {
                    var updates = BambuStateMapper.Map(payload);
                    foreach (var (k, v) in updates)
                        if (k == "state" && v is string s) self.Tell(new StateObserved(s));
                    return updates;
                }
                catch (Exception ex)
                {
                    log.Warning(ex, "Failed to map Bambu report payload for {Serial}", serial);
                    return (IReadOnlyList<(string CapabilityKey, object Value)>)Array.Empty<(string, object)>();
                }
            })
            .To(Sink.ForEach<(string CapabilityKey, object Value)>(u =>
                shard?.Tell(new DeviceStateUpdate(deviceId, u.CapabilityKey, CapabilityValue.From(u.Value)))))
            .Run(_materializer);
    }

    private static bool IsTerminal(string s) => s is "FINISH" or "FAILED" or "PAUSE";

    private void SetOnline(bool online, string? reason = null)
    {
        if (_online == online) return;
        _online = online;
        _mediator.Tell(new Publish("application-status",
            new ApplicationStatusUpdate($"bambu/{_cfg.Serial}", online ? "online" : "offline", 1)));

        // Per-device health on the twin: edge-triggered by the guard above, same as the
        // application-status publish, so repeated reconnect attempts don't spam the twin.
        if (online) _shardProxy?.Tell(new DeviceHealthy(_deviceId));
        else _shardProxy?.Tell(new DeviceUnhealthy(_deviceId, reason ?? "printer MQTT disconnected"));
    }
}
