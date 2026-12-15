using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Event;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Host.Api;
using Vidar.Host.Energy;
using Vidar.Host.Persistence;

namespace Vidar.Host.Actors;

/// <summary>Published on <see cref="EnergyAdvisorActor.ChangesTopic"/> when the energy summary
/// changed noticeably. Carries no figures; whoever hears it reads the summary. Host-local.</summary>
public sealed record EnergySummaryChanged(DateTime Timestamp);

/// <summary>Answered with the current <see cref="EnergySummary"/>.</summary>
public sealed record GetEnergySummary
{
    public static readonly GetEnergySummary Instance = new();
}

/// <summary>
/// Follows the state of the energy system and of every vehicle and keeps the energy summary. A
/// thin shell: what is spare, what holds and what to advise is decided by <see cref="EnergyAdvisor"/>.
/// It never sends a command to a device.
/// </summary>
public sealed class EnergyAdvisorActor : ReceiveActor, IWithTimers
{
    public const string ChangesTopic = "energy-summary-changes";

    // A figure counts as changed once it moves to another step of this size; smaller movement is
    // not worth telling the clients about.
    private const int SignificantWatts = 100;

    private const string TickTimer = "tick";
    private const string EvaluateTimer = "evaluate";
    private const string PublishTimer = "publish";

    private readonly ILoggingAdapter _log = Context.GetLogger();
    private readonly IDeviceRepository _deviceRepo;
    private readonly IDeviceStateRepository _stateRepo;
    private readonly IActorRef? _statusActor;
    private readonly TimeProvider _time;
    private readonly EnergyAdvisor _advisor;
    private readonly TimeSpan _tickInterval;
    private readonly TimeSpan _settleDelay;
    private readonly TimeSpan _minPublishInterval;
    private IActorRef _mediator = ActorRefs.Nobody;

    private readonly Dictionary<Guid, Tracked> _devices = new();
    // Ids seen that are neither an energy system nor a vehicle, so that only an id never seen
    // before makes the actor look at the device list again.
    private readonly HashSet<Guid> _otherIds = [];
    private readonly Dictionary<string, (string Status, DateTimeOffset At)> _pluginStatuses = new();

    private bool _loading;
    private bool _loadAgain;

    private EnergySummary _summary = EnergySummary.Unavailable;
    private string _publishedSignature = Signature(EnergySummary.Unavailable);
    private DateTimeOffset _lastPublished = DateTimeOffset.MinValue;

    public ITimerScheduler Timers { get; set; } = null!;

    /// <param name="statusActor">The application status actor, asked for the plugins' health; without it only the devices' own health counts.</param>
    /// <param name="tickInterval">How often the holds are evaluated without any value changing, and the device list is read again.</param>
    /// <param name="settleDelay">How long to wait after a value before evaluating, so that the values of one report are evaluated together.</param>
    /// <param name="minPublishInterval">The least time between two change notifications.</param>
    public static Props Props(
        IDeviceRepository deviceRepo,
        IDeviceStateRepository stateRepo,
        IActorRef? statusActor = null,
        SparePowerOptions? options = null,
        TimeProvider? time = null,
        TimeSpan? tickInterval = null,
        TimeSpan? settleDelay = null,
        TimeSpan? minPublishInterval = null) =>
        Akka.Actor.Props.Create(() => new EnergyAdvisorActor(
            deviceRepo, stateRepo, statusActor, options, time, tickInterval, settleDelay, minPublishInterval));

    public EnergyAdvisorActor(
        IDeviceRepository deviceRepo,
        IDeviceStateRepository stateRepo,
        IActorRef? statusActor,
        SparePowerOptions? options,
        TimeProvider? time,
        TimeSpan? tickInterval,
        TimeSpan? settleDelay,
        TimeSpan? minPublishInterval)
    {
        _deviceRepo = deviceRepo;
        _stateRepo = stateRepo;
        _statusActor = statusActor;
        _time = time ?? TimeProvider.System;
        _advisor = new EnergyAdvisor(options, _time);
        _tickInterval = tickInterval ?? TimeSpan.FromMinutes(1);
        _settleDelay = settleDelay ?? TimeSpan.FromMilliseconds(250);
        _minPublishInterval = minPublishInterval ?? TimeSpan.FromSeconds(2);

        Receive<DeviceStateChanged>(OnStateChanged);
        Receive<DeviceHealthChanged>(OnDeviceHealthChanged);
        Receive<PluginHealthChanged>(msg =>
        {
            _pluginStatuses[msg.PluginId] = (msg.Status, _time.GetUtcNow());
            EvaluateSoon();
        });
        Receive<GetEnergySummary>(_ =>
        {
            Evaluate();
            Sender.Tell(_summary);
        });
        Receive<Loaded>(OnLoaded);
        Receive<LoadFailed>(msg =>
        {
            _log.Warning(msg.Cause, "Failed to read the devices for the energy summary");
            LoadFinished();
        });
        Receive<Tick>(_ =>
        {
            // A hold also has to run out while no value changes; the device list is read again
            // because devices are added, renamed and removed without a state change.
            Evaluate();
            RequestLoad();
        });
        Receive<EvaluateDue>(_ => Evaluate());
        Receive<SubscribeAck>(_ => { });
    }

    protected override void PreStart()
    {
        base.PreStart();
        _mediator = DistributedPubSub.Get(Context.System).Mediator;
        _mediator.Tell(new Subscribe("device-state-changes", Self));
        _mediator.Tell(new Subscribe("device-health-changes", Self));
        _mediator.Tell(new Subscribe("plugin-health-changes", Self));
        Timers.StartPeriodicTimer(TickTimer, Tick.Instance, _tickInterval);
        RequestLoad();
    }

    private void OnStateChanged(DeviceStateChanged msg)
    {
        if (!_devices.TryGetValue(msg.DeviceId, out var device))
        {
            if (_otherIds.Add(msg.DeviceId)) RequestLoad();
            return;
        }

        device.State[msg.CapabilityKey] = msg.Value.ToObject();
        // Arriving data makes a device healthy, as it does in its twin.
        device.Online = true;
        device.LiveAt = _time.GetUtcNow();
        EvaluateSoon();
    }

    private void OnDeviceHealthChanged(DeviceHealthChanged msg)
    {
        if (!_devices.TryGetValue(msg.DeviceId, out var device)) return;
        device.Online = msg.Online;
        device.LiveAt = _time.GetUtcNow();
        EvaluateSoon();
    }

    private void RequestLoad()
    {
        if (_loading)
        {
            _loadAgain = true;
            return;
        }

        _loading = true;
        LoadAsync(_time.GetUtcNow()).PipeTo(Self, failure: ex => new LoadFailed(ex));
    }

    // Runs off the actor thread: touches nothing but the repositories and comes back as a message.
    private async Task<Loaded> LoadAsync(DateTimeOffset requestedAt)
    {
        var all = await _deviceRepo.GetAllAsync();
        var relevant = all.Where(d => EnergyDeviceReader.IsEnergySystem(d) || EnergyDeviceReader.IsVehicle(d)).ToList();
        var states = relevant.Count == 0
            ? []
            : await _stateRepo.GetByDeviceIdsAsync(relevant.Select(d => d.Id));

        Dictionary<string, string> statuses = new();
        if (_statusActor is not null)
        {
            try
            {
                var response = await _statusActor.Ask<ApplicationStatusActor.AllStatusesResponse>(
                    new ApplicationStatusActor.GetAllStatuses(), TimeSpan.FromSeconds(3));
                statuses = response.Statuses.ToDictionary(kv => kv.Key, kv => kv.Value.Status);
            }
            catch (Exception)
            {
                // Without an answer the devices' own health decides, as in the device list.
            }
        }

        return new Loaded(requestedAt, relevant, all.Select(d => d.Id).ToList(), states, statuses);
    }

    private void OnLoaded(Loaded msg)
    {
        var relevantIds = msg.Devices.Select(d => d.Id).ToHashSet();
        foreach (var gone in _devices.Keys.Where(id => !relevantIds.Contains(id)).ToList())
            _devices.Remove(gone);

        var states = msg.States.ToDictionary(s => s.DeviceId);
        foreach (var config in msg.Devices)
        {
            if (!_devices.TryGetValue(config.Id, out var device))
                _devices[config.Id] = device = new Tracked(config);
            device.Config = config;

            // What was read is older than anything heard since the read was started.
            if (device.LiveAt >= msg.RequestedAt || !states.TryGetValue(config.Id, out var state)) continue;
            device.State = state.States.ToDictionary(kv => kv.Key, kv => (object?)kv.Value);
            device.Online = state.Online;
        }

        _otherIds.Clear();
        _otherIds.UnionWith(msg.AllIds.Where(id => !relevantIds.Contains(id)));

        foreach (var (plugin, status) in msg.PluginStatuses)
            if (!_pluginStatuses.TryGetValue(plugin, out var known) || known.At <= msg.RequestedAt)
                _pluginStatuses[plugin] = (status, msg.RequestedAt);

        Evaluate();
        LoadFinished();
    }

    private void LoadFinished()
    {
        _loading = false;
        if (!_loadAgain) return;
        _loadAgain = false;
        RequestLoad();
    }

    private void EvaluateSoon()
    {
        if (_settleDelay <= TimeSpan.Zero) Evaluate();
        else if (!Timers.IsTimerActive(EvaluateTimer)) Timers.StartSingleTimer(EvaluateTimer, EvaluateDue.Instance, _settleDelay);
    }

    private void Evaluate()
    {
        Guid? systemId = null;
        EnergyFlows? flows = null;
        var inverterLimitW = EnergySystemSettings.DefaultInverterLimitW;
        foreach (var device in _devices.Values.Where(d => EnergyDeviceReader.IsEnergySystem(d.Config)).OrderBy(d => d.Config.Id))
        {
            if (!Reachable(device)) continue;
            flows = EnergyDeviceReader.ReadFlows(device.Config, device.State);
            if (flows is null) continue;
            systemId = device.Config.Id;
            // A setting of the device; read with the device list, so a change shows with the
            // next tick.
            inverterLimitW = EnergyDeviceReader.InverterLimitW(device.Config);
            break;
        }

        // A car is not asked to be reachable: it sleeps, and its last values are the best there are.
        var vehicles = _devices.Values
            .Where(d => EnergyDeviceReader.IsVehicle(d.Config))
            .Select(d => EnergyDeviceReader.ReadVehicle(d.Config, d.State))
            .ToList();

        _summary = _advisor.Evaluate(systemId, flows, vehicles) with { InverterLimitW = inverterLimitW };
        PublishIfChanged();
    }

    private bool Reachable(Tracked device) =>
        device.Online
        && !(_pluginStatuses.TryGetValue(device.Config.CommunicationType, out var plugin)
             && DeviceHealthJoin.IsUnhealthy(plugin.Status));

    private void PublishIfChanged()
    {
        var signature = Signature(_summary);
        if (signature == _publishedSignature) return;

        var now = _time.GetUtcNow();
        var wait = _lastPublished + _minPublishInterval - now;
        if (_lastPublished != DateTimeOffset.MinValue && wait > TimeSpan.Zero)
        {
            // Too soon after the last one: look again when the interval is over and tell then,
            // if there still is a difference.
            if (!Timers.IsTimerActive(PublishTimer))
                Timers.StartSingleTimer(PublishTimer, EvaluateDue.Instance, wait);
            return;
        }

        _publishedSignature = signature;
        _lastPublished = now;
        _mediator.Tell(new Publish(ChangesTopic, new EnergySummaryChanged(now.UtcDateTime)));
    }

    // What a client would notice: the figures in coarse steps, the flags, and the advice.
    private static string Signature(EnergySummary s)
    {
        if (!s.Available) return "unavailable";
        static string Step(int? watts) =>
            watts is { } w ? ((int)Math.Round(w / (double)SignificantWatts)).ToString() : "-";
        var advice = string.Join(",", s.Advice.Select(a => $"{a.DeviceId}:{a.Name}:{a.Kind}:{a.Amps}:{a.Urgent}"));
        return string.Join("|",
            s.EnergySystemId, Step(s.SolarW), Step(s.HouseW), Step(s.ConsumptionW), Step(s.BatteryW), s.BatteryLevel,
            Step(s.GridW), Step(s.SpareW), Step(s.ToBatteryW), Step(s.ToGridW), Step(s.FromGridW), Step(s.FromBatteryW),
            s.SpareAmps, s.Enough, s.MainSource, s.InverterLimitW, advice);
    }

    private sealed class Tracked(DeviceConfiguration config)
    {
        public DeviceConfiguration Config { get; set; } = config;
        public Dictionary<string, object?> State { get; set; } = new();
        public bool Online { get; set; } = true;
        // When the last state or health message of the device was heard.
        public DateTimeOffset LiveAt { get; set; } = DateTimeOffset.MinValue;
    }

    private sealed record Loaded(
        DateTimeOffset RequestedAt,
        List<DeviceConfiguration> Devices,
        List<Guid> AllIds,
        List<DeviceState> States,
        Dictionary<string, string> PluginStatuses);

    private sealed record LoadFailed(Exception Cause);
    private sealed class Tick { public static readonly Tick Instance = new(); }
    private sealed class EvaluateDue { public static readonly EvaluateDue Instance = new(); }
}
