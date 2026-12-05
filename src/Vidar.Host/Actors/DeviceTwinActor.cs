using System.Threading.Tasks;
using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Event;
using Akka.Hosting;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Core.Plugins;
using Vidar.Host.Persistence;

namespace Vidar.Host.Actors;

public sealed class DeviceTwinActor : ReceiveActor, IWithUnboundedStash
{
    public IStash Stash { get; set; } = null!;

    private readonly ILoggingAdapter _log = Context.GetLogger();
    private readonly string _entityId;
    private readonly IDeviceStateRepository _stateRepo;
    private readonly IDeviceRepository _deviceRepo;
    private readonly IHistoryRepository _historyRepo;
    private readonly IActorRef _pluginRegistry;
    private DeviceConfiguration? _config;
    private readonly Dictionary<string, object> _states = new();

    // In-memory health + freshness so health flips persist without re-reading Mongo.
    // LastUpdated tracks the last *received data*, never a health transition.
    private bool _online = true;
    private string? _healthReason;
    private DateTime _lastUpdated;

    public static Props Props(string entityId, IDeviceStateRepository stateRepo, IDeviceRepository deviceRepo, IHistoryRepository historyRepo) =>
        Akka.Actor.Props.Create(() => new DeviceTwinActor(entityId, stateRepo, deviceRepo, historyRepo));

    public DeviceTwinActor(string entityId, IDeviceStateRepository stateRepo, IDeviceRepository deviceRepo, IHistoryRepository historyRepo)
    {
        _entityId = entityId;
        _stateRepo = stateRepo;
        _deviceRepo = deviceRepo;
        _historyRepo = historyRepo;
        _pluginRegistry = ActorRegistry.For(Context.System).Get<PluginRegistry>();

        // The persisted config/state load runs off the actor thread, so it must not touch fields
        // directly: it comes back as a message and every other message waits (stashed) until it is
        // applied. Without this, a health message arriving first both loses its flip to the stale
        // loaded document and persists an empty state document over the real one.
        Become(Loading);
    }

    private void Loading()
    {
        Receive<Loaded>(msg =>
        {
            ApplyLoaded(msg);
            BecomeReady();
        });
        Receive<Status.Failure>(f =>
        {
            _log.Warning(f.Cause, "Failed to load persisted state for {EntityId}; starting empty", _entityId);
            BecomeReady();
        });
        ReceiveAny(_ => Stash.Stash());
    }

    private void BecomeReady()
    {
        Become(Ready);
        Stash.UnstashAll();
    }

    private void Ready()
    {
        ReceiveAsync<DeviceStateUpdate>(HandleStateUpdate);
        ReceiveAsync<DeviceCommand>(HandleCommand);
        // DeviceOffline is the legacy reason-less alias for DeviceUnhealthy.
        ReceiveAsync<DeviceOffline>(msg => HandleDeviceUnhealthy(new DeviceUnhealthy(msg.DeviceId, "offline")));
        ReceiveAsync<DeviceUnhealthy>(HandleDeviceUnhealthy);
        ReceiveAsync<DeviceHealthy>(HandleDeviceHealthy);
    }

    private sealed record Loaded(DeviceConfiguration? Config, DeviceState? State);

    protected override void PreStart()
    {
        base.PreStart();
        LoadAsync().PipeTo(Self);
    }

    private async Task<Loaded> LoadAsync()
    {
        // A non-Guid entity id has nothing to load, but initialization still has to complete.
        if (!Guid.TryParse(_entityId, out var deviceId)) return new Loaded(null, null);
        var config = await _deviceRepo.GetByIdAsync(deviceId);
        var existingState = await _stateRepo.GetByDeviceIdAsync(deviceId);
        return new Loaded(config, existingState);
    }

    private void ApplyLoaded(Loaded loaded)
    {
        _config = loaded.Config;
        if (loaded.State is not { } existingState) return;
        foreach (var kvp in existingState.States)
            _states[kvp.Key] = kvp.Value;
        _online = existingState.Online;
        _healthReason = existingState.HealthReason;
        _lastUpdated = existingState.LastUpdated;
    }

    private async Task HandleStateUpdate(DeviceStateUpdate update)
    {
        // Wire value â†’ stored value: documents keep plain values (and the numeric type the
        // capability is stored with today), never a CapabilityValue.
        _states.TryGetValue(update.CapabilityKey, out var previous);
        var stored = StoredValue.For(update.Value, previous);
        _states[update.CapabilityKey] = stored!;
        var now = DateTime.UtcNow;
        // Arriving data is the strongest health evidence: it clears any reported unhealth.
        var wasOnline = _online;
        var oldReason = _healthReason;
        _online = true;
        _healthReason = null;
        _lastUpdated = now;
        EmitHealthIfTransitioned(update.DeviceId, wasOnline, oldReason);
        var state = new DeviceState
        {
            DeviceId = update.DeviceId,
            States = new Dictionary<string, object>(_states),
            LastUpdated = now,
            Online = true,
            HealthReason = null
        };
        try { await _stateRepo.UpsertAsync(state); }
        catch (Exception ex) { _log.Warning(ex, "Failed to persist state for device {DeviceId}", update.DeviceId); }

        // Write state history entry (fire-and-forget)
        _ = _historyRepo.AddStateEntryAsync(new StateHistoryEntry
        {
            DeviceId = update.DeviceId,
            Capability = update.CapabilityKey,
            Value = stored!,
            Timestamp = now,
        }).ContinueWith(t =>
        {
            if (t.IsFaulted)
                _log.Warning(t.Exception, "Failed to write state history for device {DeviceId}", update.DeviceId);
        });

        var mediator = DistributedPubSub.Get(Context.System).Mediator;
        mediator.Tell(new Publish("device-state-changes", new DeviceStateChanged(update.DeviceId, update.CapabilityKey, update.Value, now)));
    }

    private async Task HandleDeviceUnhealthy(DeviceUnhealthy msg)
    {
        var wasOnline = _online;
        var oldReason = _healthReason;
        _online = false;
        _healthReason = msg.Reason;
        if (wasOnline)
            _log.Info("Device {DeviceId} is unhealthy: {Reason}", msg.DeviceId, msg.Reason);
        // Nothing changed => nothing to emit and nothing to write (a re-reported episode is
        // routine: Loxone reports every control healthy on each reconnect).
        if (!HealthTransitioned(wasOnline, oldReason)) return;
        EmitHealthIfTransitioned(msg.DeviceId, wasOnline, oldReason);
        await PersistHealthAsync(msg.DeviceId);
    }

    private async Task HandleDeviceHealthy(DeviceHealthy msg)
    {
        var wasOnline = _online;
        var oldReason = _healthReason;
        _online = true;
        _healthReason = null;
        if (!wasOnline)
            _log.Info("Device {DeviceId} is healthy again", msg.DeviceId);
        if (!HealthTransitioned(wasOnline, oldReason)) return;
        EmitHealthIfTransitioned(msg.DeviceId, wasOnline, oldReason);
        await PersistHealthAsync(msg.DeviceId);
    }

    private bool HealthTransitioned(bool wasOnline, string? oldReason) =>
        wasOnline != _online || oldReason != _healthReason;

    private void EmitHealthIfTransitioned(Guid deviceId, bool wasOnline, string? oldReason)
    {
        if (!HealthTransitioned(wasOnline, oldReason)) return;
        var mediator = DistributedPubSub.Get(Context.System).Mediator;
        mediator.Tell(new Publish("device-health-changes",
            new DeviceHealthChanged(deviceId, _online, _healthReason)));
    }

    private async Task PersistHealthAsync(Guid deviceId)
    {
        var state = new DeviceState
        {
            DeviceId = deviceId,
            States = new Dictionary<string, object>(_states),
            // Health flips keep the timestamp of the last received data.
            LastUpdated = _lastUpdated,
            Online = _online,
            HealthReason = _healthReason
        };
        try { await _stateRepo.UpsertAsync(state); }
        catch (Exception ex) { _log.Warning(ex, "Failed to persist health for device {DeviceId}", deviceId); }
    }

    private async Task HandleCommand(DeviceCommand command)
    {
        if (_config == null) { _log.Warning("Received command for unconfigured device {DeviceId}", command.DeviceId); return; }

        // Write command history entry (fire-and-forget)
        _ = _historyRepo.AddCommandEntryAsync(new CommandHistoryEntry
        {
            DeviceId = command.DeviceId,
            Capability = command.CapabilityKey,
            Value = StoredValue.For(command.Value)!,
            Source = "api",
            Timestamp = DateTime.UtcNow,
        }).ContinueWith(t =>
        {
            if (t.IsFaulted)
                _log.Warning(t.Exception, "Failed to write command history for device {DeviceId}", command.DeviceId);
        });

        _pluginRegistry.Tell(new RouteToPlugin(_config.CommunicationType, command));
    }
}
