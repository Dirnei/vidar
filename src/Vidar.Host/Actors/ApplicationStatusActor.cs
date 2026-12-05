using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Event;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;

namespace Vidar.Host.Actors;

public sealed class ApplicationStatusActor : ReceiveActor, IWithTimers
{
    private readonly ILoggingAdapter _log = Context.GetLogger();
    private readonly Dictionary<string, ApplicationStatusUpdate> _statuses = new();

    // Heartbeat-timeout liveness: plugins re-announce every 15 s; one that stays silent for
    // _heartbeatTimeout (3 missed heartbeats) is synthesized as unreachable. The announced
    // status is kept untouched so a late heartbeat restores it exactly.
    private readonly Dictionary<string, DateTime> _lastSeen = new();
    private readonly HashSet<string> _unreachable = new();
    private readonly TimeSpan _heartbeatTimeout;
    private readonly TimeSpan _sweepInterval;

    // Last effective (status, reason) emitted as PluginHealthChanged, so transitions are
    // edge-triggered (heartbeat re-announcements don't spam events) while a changed reason — the
    // watchdog deliberately refreshes its elapsed time — still reaches the UI.
    private readonly Dictionary<string, (string Status, string? Reason)> _lastEmitted = new();

    // (applicationId, status) pairs already warned about, so an old worker announcing an
    // unrecognized status logs once rather than on every 15 s heartbeat, forever.
    private readonly HashSet<(string ApplicationId, string Status)> _warnedUnknown = new();
    private IActorRef _mediator = ActorRefs.Nobody;

    // Plugins the registry refused (plugin protocol mismatch), with the reason and when it was
    // last told. A refused plugin keeps asking about once a minute; an entry that is not renewed
    // for _refusalLifetime belongs to a worker that is gone and is dropped.
    private readonly Dictionary<string, (string Reason, DateTime At)> _refused = new();
    private readonly TimeSpan _refusalLifetime;

    public const string UnreachableStatus = "unreachable";

    /// <summary>Plugin registry â†’ status actor (same node): the plugin's registration was refused.</summary>
    public sealed record PluginRefused(string PluginId, string Reason);
    /// <summary>Plugin registry â†’ status actor (same node): the plugin is registered (again).</summary>
    public sealed record PluginAccepted(string PluginId);
    public sealed record GetAllStatuses;
    public sealed record GetStatus(string ApplicationId);
    public sealed record AllStatusesResponse(Dictionary<string, ApplicationStatusUpdate> Statuses);
    private sealed class Sweep { public static readonly Sweep Instance = new(); }

    public ITimerScheduler Timers { get; set; } = null!;

    public static Props Props(TimeSpan? heartbeatTimeout = null, TimeSpan? sweepInterval = null,
        TimeSpan? refusalLifetime = null) =>
        Akka.Actor.Props.Create(() => new ApplicationStatusActor(heartbeatTimeout, sweepInterval, refusalLifetime));

    public ApplicationStatusActor(TimeSpan? heartbeatTimeout = null, TimeSpan? sweepInterval = null,
        TimeSpan? refusalLifetime = null)
    {
        _heartbeatTimeout = heartbeatTimeout ?? TimeSpan.FromSeconds(45);
        _sweepInterval = sweepInterval ?? TimeSpan.FromSeconds(15);
        _refusalLifetime = refusalLifetime ?? TimeSpan.FromSeconds(150);

        Receive<PluginRefused>(msg =>
        {
            if (!_refused.ContainsKey(msg.PluginId))
                _log.Warning("Application {App} was refused by the plugin registry: {Reason}", msg.PluginId, msg.Reason);
            _refused[msg.PluginId] = (msg.Reason, DateTime.UtcNow);
            EmitIfTransitioned(msg.PluginId);
        });

        Receive<PluginAccepted>(msg =>
        {
            if (_refused.Remove(msg.PluginId))
                EmitIfTransitioned(msg.PluginId);
        });

        Receive<ApplicationStatusUpdate>(msg =>
        {
            if (!PluginStatuses.TryParse(msg.Status, out _) &&
                _warnedUnknown.Add((msg.ApplicationId, msg.Status)))
                _log.Warning("Unknown status '{Status}' announced by {App}; treating as running",
                    msg.Status, msg.ApplicationId);

            _statuses[msg.ApplicationId] = msg;
            _lastSeen[msg.ApplicationId] = DateTime.UtcNow;
            if (_unreachable.Remove(msg.ApplicationId))
                _log.Info("Application {App} is reachable again, status {Status}", msg.ApplicationId, msg.Status);
            _log.Debug("Status update for {App}: {Status}, devices={Count}",
                msg.ApplicationId, msg.Status, msg.DeviceCount);
            EmitIfTransitioned(msg.ApplicationId);
        });

        Receive<Sweep>(_ =>
        {
            var now = DateTime.UtcNow;
            foreach (var (id, lastSeen) in _lastSeen)
            {
                if (now - lastSeen <= _heartbeatTimeout || !_unreachable.Add(id)) continue;
                _log.Warning("Application {App} has not announced for {Elapsed}; marking unreachable",
                    id, now - lastSeen);
                EmitIfTransitioned(id);
            }

            foreach (var id in _refused.Where(kv => now - kv.Value.At > _refusalLifetime).Select(kv => kv.Key).ToList())
            {
                _refused.Remove(id);
                EmitIfTransitioned(id);
            }
        });

        Receive<GetAllStatuses>(_ =>
        {
            // A refused plugin shows even when it never announced a status of its own.
            var effective = _statuses.Keys.Union(_refused.Keys)
                .ToDictionary(id => id, id => Effective(id, Announced(id)!));
            Sender.Tell(new AllStatusesResponse(effective));
        });

        Receive<GetStatus>(msg =>
        {
            var status = Announced(msg.ApplicationId);
            Sender.Tell(status is null ? null : Effective(msg.ApplicationId, status));
        });
    }

    // What the plugin last announced; for a refused plugin that never announced, a placeholder
    // for Effective to turn into the error.
    private ApplicationStatusUpdate? Announced(string id) =>
        _statuses.TryGetValue(id, out var announced) ? announced
        : _refused.ContainsKey(id) ? new ApplicationStatusUpdate(id, PluginStatus.Error.ToWire(), 0)
        : null;

    private void EmitIfTransitioned(string id)
    {
        // Per-device transport statuses ("plugin/serial") are not application-level health.
        if (id.Contains('/') || Announced(id) is not { } announced) return;
        var effective = Effective(id, announced);
        var current = (effective.Status, effective.ErrorMessage);
        if (_lastEmitted.TryGetValue(id, out var last) && last == current) return;
        _lastEmitted[id] = current;
        _mediator.Tell(new Publish("plugin-health-changes",
            new PluginHealthChanged(id, effective.Status, effective.ErrorMessage)));
    }

    private ApplicationStatusUpdate Effective(string id, ApplicationStatusUpdate announced)
    {
        // A refused plugin is not registered and gets no devices or commands, whatever it
        // announces about itself; its own detail line would only mislead.
        if (_refused.TryGetValue(id, out var refusal))
            return announced with
            {
                Status = PluginStatus.Error.ToWire(),
                ErrorMessage = refusal.Reason,
                Detail = null,
            };
        if (!_unreachable.Contains(id)) return announced;
        var elapsed = DateTime.UtcNow - _lastSeen.GetValueOrDefault(id, DateTime.UtcNow);
        return announced with
        {
            Status = UnreachableStatus,
            ErrorMessage = $"worker not responding (last seen {(int)elapsed.TotalSeconds}s ago)",
        };
    }

    protected override void PreStart()
    {
        _mediator = DistributedPubSub.Get(Context.System).Mediator;
        _mediator.Tell(new Subscribe("application-status", Self));
        Timers.StartPeriodicTimer("liveness-sweep", Sweep.Instance, _sweepInterval, _sweepInterval);
    }
}
