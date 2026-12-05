using Akka.Actor;
using Akka.Event;
using Akka.Hosting;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Core.Wire;
using Vidar.Host.Persistence;

namespace Vidar.Host.Actors;

public sealed class PluginRegistryActor : ReceiveActor
{
    private readonly ILoggingAdapter _log = Context.GetLogger();
    private readonly IDeviceRepository _deviceRepo;
    private readonly IApplicationConfigRepository _appRepo;
    private readonly IPluginManifestRepository _manifestRepo;
    private readonly Dictionary<string, IActorRef> _plugins = new();
    // Looked up when needed: the status actor is started after this singleton.
    private readonly ActorRegistry _actorRegistry = ActorRegistry.For(Context.System);

    public static Props Props(IDeviceRepository deviceRepo, IApplicationConfigRepository appRepo,
        IPluginManifestRepository manifestRepo) =>
        Akka.Actor.Props.Create(() => new PluginRegistryActor(deviceRepo, appRepo, manifestRepo));

    public PluginRegistryActor(IDeviceRepository deviceRepo, IApplicationConfigRepository appRepo,
        IPluginManifestRepository manifestRepo)
    {
        _deviceRepo = deviceRepo;
        _appRepo = appRepo;
        _manifestRepo = manifestRepo;

        ReceiveAsync<RegisterPlugin>(HandleRegisterPlugin);
        ReceiveAsync<UpdatePluginSettings>(HandleUpdatePluginSettings);

        Receive<RouteToPlugin>(msg =>
        {
            if (_plugins.TryGetValue(msg.PluginId, out var plugin))
                plugin.Forward(msg.Message);   // preserve original sender so Ask replies route back
            else if (msg.Message is InvokePluginAction)
                // An action is an Ask from the API: answer right away instead of letting the
                // caller run into its timeout.
                Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "integration is not available"));
            else if (msg.Message is CaptureSnapshot)
                // Same for a snapshot: no plugin, no image.
                Sender.Tell(new SnapshotResult(null, "integration is not available"));
            else if (msg.Message is DeviceResourceRequest)
                // And for a device resource: unavailable, not a timeout.
                Sender.Tell(DeviceResourceResult.Error(503, "integration is not available"));
            else if (msg.Message is GetUiAsset asset)
                // And for a UI asset: the asker learns at once that it cannot be had.
                Sender.Tell(new UiAssetChunk(asset.Asset, Array.Empty<byte>(), 0, "", false));
            else
                _log.Warning("RouteToPlugin for '{PluginId}' dropped — not registered", msg.PluginId);
        });

        Receive<Terminated>(t =>
        {
            var removed = _plugins.Where(kv => kv.Value.Equals(t.ActorRef))
                .Select(kv => kv.Key).ToList();
            foreach (var key in removed)
                _plugins.Remove(key);
            if (removed.Count > 0)
                _log.Info("Plugin(s) terminated, removed: {Plugins}", string.Join(", ", removed));
        });
    }

    private async Task HandleRegisterPlugin(RegisterPlugin msg)
    {
        // Handshake: only a plugin built for this platform's protocol version is registered. Any
        // other is told why, shown as failed on its application card, and gets neither devices
        // nor commands (RouteToPlugin finds no registration for it).
        if (msg.ProtocolVersion != WireProtocol.Version)
        {
            var reason = $"Built for plugin protocol {msg.ProtocolVersion}; this platform uses {WireProtocol.Version}";
            if (_plugins.TryGetValue(msg.PluginId, out var registered) && registered.Equals(msg.PluginActor))
            {
                _plugins.Remove(msg.PluginId);
                if (!_plugins.Values.Any(v => v.Equals(registered)))
                    Context.Unwatch(registered);
            }
            _log.Warning("Refused plugin '{PluginId}': {Reason}", msg.PluginId, reason);
            msg.PluginActor.Tell(new PluginRejected(msg.PluginId, reason));
            TellStatusActor(new ApplicationStatusActor.PluginRefused(msg.PluginId, reason));
            return;
        }

        var previousExists = _plugins.TryGetValue(msg.PluginId, out var previous);
        if (previousExists && !previous!.Equals(msg.PluginActor))
        {
            _log.Info("Plugin '{PluginId}' re-registered by new actor, unwatching previous", msg.PluginId);
            if (!_plugins.Values.Any(v => v.Equals(previous) && _plugins.First(kv => kv.Value.Equals(v)).Key != msg.PluginId))
                Context.Unwatch(previous!);
        }

        _plugins[msg.PluginId] = msg.PluginActor;
        Context.Watch(msg.PluginActor);

        // Persist the manifest as last-known so the applications API can render the plugin while
        // it is stopped. A registration without one (older worker) leaves the stored manifest alone.
        if (msg.Manifest is not null)
        {
            try
            {
                await _manifestRepo.UpsertAsync(msg.PluginId, msg.Manifest);
            }
            catch (Exception ex)
            {
                _log.Warning(ex, "Could not persist manifest of plugin '{PluginId}'", msg.PluginId);
            }
        }

        // A running plugin re-announcing its manifest: stored above, nothing else to do. Answering
        // with PluginRegistered would make it register every device again.
        if (msg.ManifestOnly)
        {
            _log.Debug("Plugin '{PluginId}' refreshed its manifest", msg.PluginId);
            return;
        }

        var config = await _appRepo.GetByIdAsync(msg.PluginId);
        var devices = await _deviceRepo.GetAllAsync();

        var registrations = BuildRegistrations(msg.PluginId, devices);

        msg.PluginActor.Tell(new PluginRegistered(
            msg.PluginId,
            config?.Enabled ?? false,
            config?.Settings ?? new Dictionary<string, string>(),
            registrations));
        TellStatusActor(new ApplicationStatusActor.PluginAccepted(msg.PluginId));

        _log.Info("Plugin '{PluginId}' registered with {RegCount} device registrations, enabled={Enabled}",
            msg.PluginId, registrations.Count, config?.Enabled ?? false);
    }

    // A plugin stores a patch to its own settings (tokens, device lists, …). Merge it into the
    // stored config and hand the result back the same way a user's save reaches the plugin.
    // Keys and values are never logged: they are credentials more often than not.
    private async Task HandleUpdatePluginSettings(UpdatePluginSettings msg)
    {
        var sender = Sender;
        var config = await _appRepo.GetByIdAsync(msg.PluginId);
        if (config is null)
        {
            config = new ApplicationConfig
            {
                Id = msg.PluginId,
                // The display name comes from the manifest; the id is the stable fallback.
                Name = msg.PluginId,
                ApplicationType = ApplicationType.Provider,
            };
        }

        var settings = new Dictionary<string, string>(config.Settings);
        if (msg.Remove is not null)
            foreach (var key in msg.Remove)
                settings.Remove(key);
        foreach (var (key, value) in msg.Set)
            settings[key] = value;
        config.Settings = settings;
        if (msg.Enabled is bool enabled)
            config.Enabled = enabled;

        await _appRepo.UpsertAsync(config);

        var changed = new IntegrationConfigChanged(msg.PluginId, config.Enabled, config.Settings);
        if (_plugins.TryGetValue(msg.PluginId, out var plugin))
            plugin.Tell(changed);
        else if (!sender.IsNobody())
            sender.Tell(changed);

        _log.Info("Plugin '{PluginId}' stored {Count} setting(s) of its own, enabled={Enabled}",
            msg.PluginId, msg.Set.Count, config.Enabled);
    }

    private void TellStatusActor(object message)
    {
        if (_actorRegistry.TryGet<ApplicationStatusActor>(out var statusActor))
            statusActor.Tell(message, ActorRefs.NoSender);
    }

    private static List<RegisterDeviceForPolling> BuildRegistrations(
        string pluginId, IReadOnlyList<DeviceConfiguration> devices)
    {
        var registrations = new List<RegisterDeviceForPolling>();
        foreach (var d in devices)
        {
            if (d.CommunicationType != pluginId) continue;

            // Everything a plugin needs to reach the device (address, generation, access code, …)
            // is in the device's own settings; the host does not interpret any of it.
            registrations.Add(new RegisterDeviceForPolling(
                d.Id, d.CommunicationType, d.NativeId, d.Capabilities, d.Settings));
        }
        return registrations;
    }
}
