using System.Threading.Tasks;
using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Event;
using Akka.Hosting;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Core.Plugins;
using Vidar.Host.History;
using Vidar.Host.Persistence;

namespace Vidar.Host.Actors;

/// <summary>
/// Tells a device's twin to read its configuration again, because the stored one changed (the
/// capabilities were synced after a re-announce). Host-local: it never leaves the host process.
/// </summary>
public sealed record ReloadDeviceConfiguration(Guid DeviceId) : IWithDeviceId;

public sealed class DeviceTwinActor : ReceiveActor, IWithUnboundedStash, IWithTimers
{
    // How long a twin without a device configuration waits before it looks for one again.
    public static readonly TimeSpan DefaultConfigRetry = TimeSpan.FromSeconds(30);

    public IStash Stash { get; set; } = null!;
    public ITimerScheduler Timers { get; set; } = null!;

    private readonly ILoggingAdapter _log = Context.GetLogger();
    private readonly string _entityId;
    private readonly IDeviceStateRepository _stateRepo;
    private readonly IDeviceRepository _deviceRepo;
    private readonly IHistoryRepository _historyRepo;
    private readonly IReadOnlyList<IStateHistorySink> _sinks;
    private readonly TimeSpan _configRetry;
    private readonly IActorRef _pluginRegistry;
    private readonly Guid? _deviceId;
    private DeviceConfiguration? _config;
    private Dictionary<string, CapabilityDescriptor> _descriptors = new(StringComparer.Ordinal);
    private DateTime _lastConfigRead;
    private readonly HistoryPolicy _history = new();
    private readonly Dictionary<string, object> _states = new();

    // In-memory health + freshness so health flips persist without re-reading Mongo.
    // LastUpdated tracks the last *received data*, never a health transition.
    private bool _online = true;
    private string? _healthReason;
    private DateTime _lastUpdated;

    public static Props Props(
        string entityId, IDeviceStateRepository stateRepo, IDeviceRepository deviceRepo, IHistoryRepository historyRepo,
        IReadOnlyList<IStateHistorySink> sinks, TimeSpan? configRetry = null) =>
        Akka.Actor.Props.Create(() => new DeviceTwinActor(entityId, stateRepo, deviceRepo, historyRepo, sinks, configRetry));

    public DeviceTwinActor(
        string entityId, IDeviceStateRepository stateRepo, IDeviceRepository deviceRepo, IHistoryRepository historyRepo,
        IReadOnlyList<IStateHistorySink> sinks, TimeSpan? configRetry)
    {
        _entityId = entityId;
        _deviceId = Guid.TryParse(entityId, out var deviceId) ? deviceId : null;
        _stateRepo = stateRepo;
        _deviceRepo = deviceRepo;
        _historyRepo = historyRepo;
        _sinks = sinks;
        _configRetry = configRetry ?? DefaultConfigRetry;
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
        ReceiveAsync<ReloadDeviceConfiguration>(_ => ReadConfigAsync());
        Receive<ReleaseHeld>(HandleReleaseHeld);
    }

    private sealed record Loaded(DeviceConfiguration? Config, DeviceState? State);

    // The minimum interval of a held value has ended.
    private sealed record ReleaseHeld(string CapabilityKey);

    protected override void PreStart()
    {
        base.PreStart();
        LoadAsync().PipeTo(Self);
    }

    private async Task<Loaded> LoadAsync()
    {
        // A non-Guid entity id has nothing to load, but initialization still has to complete.
        if (_deviceId is not { } deviceId) return new Loaded(null, null);
        var config = await _deviceRepo.GetByIdAsync(deviceId);
        var existingState = await _stateRepo.GetByDeviceIdAsync(deviceId);
        return new Loaded(config, existingState);
    }

    private void ApplyLoaded(Loaded loaded)
    {
        SetConfig(loaded.Config);
        if (loaded.State is not { } existingState) return;
        foreach (var kvp in existingState.States)
        {
            _states[kvp.Key] = kvp.Value;
            // The persisted state is what the history starts from: a restart records nothing for
            // a value that did not change.
            _history.Seed(kvp.Key, kvp.Value);
        }
        _online = existingState.Online;
        _healthReason = existingState.HealthReason;
        _lastUpdated = existingState.LastUpdated;
    }

    private void SetConfig(DeviceConfiguration? config)
    {
        _config = config;
        _lastConfigRead = DateTime.UtcNow;
        var descriptors = new Dictionary<string, CapabilityDescriptor>(StringComparer.Ordinal);
        if (config is not null)
            foreach (var capability in config.Capabilities)
                descriptors[capability.Key] = capability;
        _descriptors = descriptors;
    }

    private async Task ReadConfigAsync()
    {
        if (_deviceId is not { } deviceId) return;
        try { SetConfig(await _deviceRepo.GetByIdAsync(deviceId)); }
        catch (Exception ex)
        {
            _lastConfigRead = DateTime.UtcNow;
            _log.Warning(ex, "Failed to read the configuration of device {EntityId}", _entityId);
        }
    }

    // An id without a device configuration is no device: what is reported for it is discarded.
    // So that a device accepted later works without a restart, the configuration is looked for
    // again when a message arrives and the last attempt is old enough.
    private async Task<bool> IsDeviceAsync()
    {
        if (_config is not null) return true;
        if (_deviceId is null || DateTime.UtcNow - _lastConfigRead < _configRetry) return false;
        await ReadConfigAsync();
        return _config is not null;
    }

    private async Task HandleStateUpdate(DeviceStateUpdate update)
    {
        if (!await IsDeviceAsync()) return;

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

        // The recording rules decide about the history entry only; state and event follow for
        // every update.
        _descriptors.TryGetValue(update.CapabilityKey, out var descriptor);
        var decision = _history.Decide(update.CapabilityKey, descriptor, stored, now);
        if (decision.Action == HistoryAction.Record)
            Record(update.DeviceId, update.CapabilityKey, descriptor, stored, now);
        else if (decision.Action == HistoryAction.Hold && !Timers.IsTimerActive(update.CapabilityKey))
            Timers.StartSingleTimer(update.CapabilityKey, new ReleaseHeld(update.CapabilityKey), decision.Until - now);

        try { await _stateRepo.UpsertAsync(state); }
        catch (Exception ex) { _log.Warning(ex, "Failed to persist state for device {DeviceId}", update.DeviceId); }

        var mediator = DistributedPubSub.Get(Context.System).Mediator;
        mediator.Tell(new Publish("device-state-changes", new DeviceStateChanged(update.DeviceId, update.CapabilityKey, update.Value, now)));
    }

    private void HandleReleaseHeld(ReleaseHeld msg)
    {
        if (_deviceId is not { } deviceId) return;
        _descriptors.TryGetValue(msg.CapabilityKey, out var descriptor);
        if (_history.Release(msg.CapabilityKey, descriptor, DateTime.UtcNow) is { } held)
            Record(deviceId, msg.CapabilityKey, descriptor, held.Value, held.ReportedAt);
    }

    // Hands a value to every sink without waiting for any of them. A sink that fails is logged
    // and the others still get the value.
    private void Record(Guid deviceId, string capabilityKey, CapabilityDescriptor? descriptor, object? value, DateTime reportedAt)
    {
        var recorded = new RecordedValue(
            deviceId, capabilityKey, descriptor?.Type, descriptor?.Unit, value, reportedAt,
            descriptor?.History?.KeepForever ?? false);
        var log = _log;
        foreach (var sink in _sinks)
        {
            Task write;
            try { write = sink.RecordAsync(recorded); }
            catch (Exception ex) { write = Task.FromException(ex); }
            var name = sink.GetType().Name;
            _ = write.ContinueWith(
                t => log.Warning(t.Exception, "{Sink} failed to record {Capability} of device {DeviceId}", name, capabilityKey, deviceId),
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }
    }

    private async Task HandleDeviceUnhealthy(DeviceUnhealthy msg)
    {
        if (!await IsDeviceAsync()) return;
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
        if (!await IsDeviceAsync()) return;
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
