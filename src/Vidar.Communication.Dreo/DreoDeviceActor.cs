using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Event;
using Akka.Hosting;
using Akka.Streams;
using Akka.Streams.Dsl;
using System.Threading.Channels;
using MQTTnet;
using MQTTnet.Formatter;
using Vidar.Core.Messages;
using Vidar.Core.Sharding;
using Vidar.Core.Wire;

namespace Vidar.Communication.Dreo;

// One actor per accepted Dreo device. Dreo ceiling fans only speak to the cloud, which the
// standalone `dreo2mqtt` sidecar bridges onto the local MQTT broker. This actor consumes that:
// device state arrives on "<base>/<serial>"; commands are published to "<base>/<serial>/set"
// for the sidecar to forward to the device.
public sealed class DreoDeviceActor : ReceiveActor, IWithTimers
{
    public ITimerScheduler Timers { get; set; } = null!;

    private readonly ILoggingAdapter _log = Context.GetLogger();
    private readonly IMaterializer _materializer;
    private readonly IActorRef _shardProxy;
    private readonly IActorRef _mediator;
    private readonly DreoDeviceCredential _cred;
    private readonly Guid _deviceId;
    private readonly string _brokerHost;
    private readonly int _brokerPort;
    private readonly string _stateTopic;
    private readonly string _commandTopic;

    private IMqttClient? _mqttClient;
    private Channel<string>? _inboundChannel;
    private Channel<DeviceCommand>? _outboundChannel;
    private DreoTransport? _transport;

    // Fixed backoff for reconnecting to the local broker (no cloud rate limits to honour here).
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(15);

    private sealed class ConnectToBroker { public static readonly ConnectToBroker Instance = new(); }
    private sealed class ScheduleReconnect { public static readonly ScheduleReconnect Instance = new(); }

    public static Props Props(DreoDeviceCredential cred, Guid deviceId, string brokerHost, int brokerPort, string baseTopic) =>
        Akka.Actor.Props.Create(() => new DreoDeviceActor(cred, deviceId, brokerHost, brokerPort, baseTopic));

    public DreoDeviceActor(DreoDeviceCredential cred, Guid deviceId, string brokerHost, int brokerPort, string baseTopic)
    {
        _cred = cred;
        _deviceId = deviceId;
        _brokerHost = brokerHost;
        _brokerPort = brokerPort;
        _stateTopic = $"{baseTopic}/{cred.Serial}";
        _commandTopic = $"{baseTopic}/{cred.Serial}/set";

        _materializer = Context.Materializer();
        var actorRegistry = ActorRegistry.For(Context.System);
        _shardProxy = actorRegistry.Get<DeviceTwinRegion>();
        _mediator = DistributedPubSub.Get(Context.System).Mediator;

        ReceiveAsync<ConnectToBroker>(_ => ConnectAsync());

        Receive<ScheduleReconnect>(_ =>
        {
            // Fires from MqttClient.DisconnectedAsync (broker connection lost, incl. unexpected
            // drops mid-session) — report it immediately rather than waiting for the next failed
            // reconnect attempt to notice.
            SetTransport(DreoTransport.Offline, "MQTT broker connection lost");
            Timers.StartSingleTimer("reconnect", ConnectToBroker.Instance, ReconnectDelay);
        });

        Receive<DeviceCommand>(cmd =>
        {
            if (_transport != DreoTransport.Local)
            {
                _log.Debug("Command ignored for {Serial}: transport is {Transport}", _cred.Serial, _transport);
                return;
            }
            _outboundChannel?.Writer.TryWrite(cmd);
        });
    }

    protected override void PreStart()
    {
        base.PreStart();
        Self.Tell(ConnectToBroker.Instance);
    }

    protected override void PostStop()
    {
        _inboundChannel?.Writer.TryComplete();
        _outboundChannel?.Writer.TryComplete();
        try { _mqttClient?.DisconnectAsync().GetAwaiter().GetResult(); } catch { }
        _mqttClient?.Dispose();
        base.PostStop();
    }

    private async Task ConnectAsync()
    {
        try
        {
            _inboundChannel?.Writer.TryComplete();
            _outboundChannel?.Writer.TryComplete();

            if (_mqttClient != null)
            {
                try { await _mqttClient.DisconnectAsync(); } catch { }
                _mqttClient.Dispose();
                _mqttClient = null;
            }

            var factory = new MqttClientFactory();
            _mqttClient = factory.CreateMqttClient();

            var options = new MqttClientOptionsBuilder()
                .WithTcpServer(_brokerHost, _brokerPort)
                .WithProtocolVersion(MqttProtocolVersion.V311)
                .Build();

            _inboundChannel = Channel.CreateBounded<string>(1000);
            _outboundChannel = Channel.CreateBounded<DeviceCommand>(100);
            var inbound = _inboundChannel;
            _mqttClient.ApplicationMessageReceivedAsync += e =>
            {
                var payload = e.ApplicationMessage.ConvertPayloadToString();
                if (payload != null) inbound.Writer.TryWrite(payload);
                return Task.CompletedTask;
            };
            var self = Self;
            _mqttClient.DisconnectedAsync += _ =>
            {
                self.Tell(ScheduleReconnect.Instance);
                return Task.CompletedTask;
            };

            var result = await _mqttClient.ConnectAsync(options, CancellationToken.None);
            if (result.ResultCode != MqttClientConnectResultCode.Success)
            {
                _log.Warning("Dreo broker connect for {Serial}: {Code}", _cred.Serial, result.ResultCode);
                SetTransport(DreoTransport.Offline, $"MQTT broker connect failed: {result.ResultCode}");
                Timers.StartSingleTimer("reconnect", ConnectToBroker.Instance, ReconnectDelay);
                return;
            }

            await _mqttClient.SubscribeAsync(new MqttTopicFilterBuilder()
                .WithTopic(_stateTopic).WithAtMostOnceQoS().Build(), CancellationToken.None);

            StartInboundStream();
            StartOutboundStream();
            SetTransport(DreoTransport.Local); // "online"
            _log.Info("Dreo {Serial} consuming {Topic} from broker {Host}:{Port}",
                _cred.Serial, _stateTopic, _brokerHost, _brokerPort);
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Failed to connect Dreo {Serial} to broker", _cred.Serial);
            SetTransport(DreoTransport.Offline, $"MQTT broker connect error: {ex.Message}");
            Timers.StartSingleTimer("reconnect", ConnectToBroker.Instance, ReconnectDelay);
        }
    }

    private void StartInboundStream()
    {
        var deviceId = _deviceId;
        var shardProxy = _shardProxy;
        var materializer = _materializer;
        var log = _log;
        var serial = _cred.Serial;

        ChannelSource.FromReader<string>(_inboundChannel!.Reader)
            .Select(payload =>
            {
                try { return DreoStateMapper.MapState(payload); }
                catch (Exception ex)
                {
                    log.Warning(ex, "Failed to map Dreo state payload for {Serial}", serial);
                    return (IReadOnlyList<(string, object)>)Array.Empty<(string, object)>();
                }
            })
            .SelectMany(updates => updates)
            .To(Sink.ForEach<(string CapabilityKey, object Value)>(u =>
                shardProxy.Tell(new DeviceStateUpdate(deviceId, u.CapabilityKey, CapabilityValue.From(u.Value)))))
            .Run(materializer);
    }

    private void StartOutboundStream()
    {
        var mqttClient = _mqttClient!;
        var commandTopic = _commandTopic;
        var materializer = _materializer;
        var log = _log;

        ChannelSource.FromReader<DeviceCommand>(_outboundChannel!.Reader)
            .Select(cmd => DreoCommandBuilder.Build(cmd.CapabilityKey, cmd.Value))
            .Where(payload => payload != null)
            .SelectAsync(1, async payload =>
            {
                await mqttClient.PublishStringAsync(commandTopic, payload!,
                    cancellationToken: CancellationToken.None);
                log.Info("Sent Dreo command to {Topic}: {Payload}", commandTopic, payload);
                return payload;
            })
            .To(Sink.Ignore<string?>())
            .Run(materializer);
    }

    private void SetTransport(DreoTransport transport, string? reason = null)
    {
        if (_transport == transport) return;
        _transport = transport;
        var status = transport switch
        {
            DreoTransport.Local => "local",
            _ => "offline",
        };
        _log.Info("Device {Serial} transport changed to {Status}", _cred.Serial, status);
        _mediator.Tell(new Publish("application-status",
            new ApplicationStatusUpdate($"dreo/{_cred.Serial}", status, 1)));

        // Tell the parent bridge (a PluginActorBase) so it can aggregate per-device broker
        // connectivity into plugin-level health — this actor never calls ReportState itself
        // (it hands DeviceStateUpdate straight to the shard proxy), so the bridge has no other
        // way to learn its transport actually died.
        Context.Parent.Tell(new DreoDeviceTransportChanged(_cred.Serial, transport, reason));
    }
}
