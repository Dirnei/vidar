using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Event;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Host.Persistence;

namespace Vidar.Host.Actors;

public sealed class DiscoveryManagerActor : ReceiveActor
{
    private readonly ILoggingAdapter _log = Context.GetLogger();

    public static Props Props(IDiscoveredDeviceRepository discoveredRepo, IDeviceRepository deviceRepo, IActorRef shardProxy) =>
        Akka.Actor.Props.Create(() => new DiscoveryManagerActor(discoveredRepo, deviceRepo, shardProxy));

    public DiscoveryManagerActor(IDiscoveredDeviceRepository discoveredRepo, IDeviceRepository deviceRepo, IActorRef shardProxy)
    {
        ReceiveAsync<DeviceDiscovered>(async msg =>
        {
            // Descriptors from workers built before the semantic model carry no type/shape: fill
            // the gaps here, once, so everything stored (and validated against) is complete.
            // Declared values are never touched.
            var capabilities = CapabilityUpgrade.UpgradeAll(msg.Capabilities);
            var deviceClass = string.IsNullOrWhiteSpace(msg.DeviceClass)
                ? DeviceClassInference.Infer(capabilities, msg.Metadata)
                : msg.DeviceClass;

            var existing = await discoveredRepo.GetByNativeIdAsync(msg.CommunicationType, msg.NativeId);
            var discovered = new DiscoveredDevice
            {
                Id = existing?.Id ?? msg.DeviceId,
                CommunicationType = msg.CommunicationType,
                NativeId = msg.NativeId,
                Capabilities = capabilities,
                Metadata = msg.Metadata,
                DiscoveredAt = existing?.DiscoveredAt ?? DateTime.UtcNow,
                DeviceClass = deviceClass
            };
            await discoveredRepo.UpsertAsync(discovered);

            // Sync capabilities to already-configured devices
            var allDevices = await deviceRepo.GetAllAsync();
            var configured = allDevices.FirstOrDefault(d =>
                d.NativeId == msg.NativeId && d.CommunicationType == msg.CommunicationType);
            if (configured != null)
            {
                // Re-sync when anything about the descriptors changed — not just the key set. A
                // capability can change its unit, commandable flag, or range between plugin
                // versions (e.g. a vacuum action moving from OnOff to Action); a key-only check
                // would leave the configured device on stale metadata.
                if (CapabilitiesSignature(capabilities) != CapabilitiesSignature(configured.Capabilities)
                    || configured.DeviceClass != deviceClass)
                {
                    configured.Capabilities.Clear();
                    configured.Capabilities.AddRange(capabilities);
                    configured.DeviceClass = deviceClass;
                    await deviceRepo.UpdateAsync(configured);
                    // The twin read its configuration when it started; without this it would keep
                    // recording by the old declarations until the host restarts.
                    shardProxy.Tell(new ReloadDeviceConfiguration(configured.Id));
                    _log.Info("Synced capabilities for configured device {NativeId} ({Class}): {Caps}",
                        msg.NativeId, deviceClass, string.Join(",", capabilities.Select(c => c.Key)));
                }
            }
        });

        ReceiveAsync<DeviceManifestSnapshot>(async msg =>
        {
            var present = new HashSet<string>(msg.NativeIds, StringComparer.Ordinal);

            // Scope = devices of this CommunicationType whose NativeId is under this ScopeKey. For
            // Loxone the nativeId is "<serial>/<uuid>", so the scope prefix is "<ScopeKey>/".
            // Providers whose ScopeKey isn't a nativeId prefix can pass ScopeKey="" to scope by
            // CommunicationType alone.
            bool InScope(string nativeId) =>
                msg.ScopeKey.Length == 0 || nativeId.StartsWith(msg.ScopeKey + "/", StringComparison.Ordinal);

            // Prune discovered-but-absent
            var discovered = await discoveredRepo.GetAllAsync();
            foreach (var d in discovered)
            {
                if (d.CommunicationType != msg.CommunicationType) continue;
                if (!InScope(d.NativeId)) continue;
                if (present.Contains(d.NativeId)) continue;
                await discoveredRepo.DeleteAsync(d.Id);
                _log.Info("Retired discovered device {NativeId} (absent from {Type}/{Scope} manifest)",
                    d.NativeId, msg.CommunicationType, msg.ScopeKey);
            }

            // Mark accepted-but-absent offline
            var allDevices = await deviceRepo.GetAllAsync();
            foreach (var dev in allDevices)
            {
                if (dev.CommunicationType != msg.CommunicationType) continue;
                if (!InScope(dev.NativeId)) continue;
                if (present.Contains(dev.NativeId)) continue;
                shardProxy.Tell(new DeviceOffline(dev.Id));
                _log.Info("Marked accepted device {NativeId} offline (absent from manifest)", dev.NativeId);
            }
        });
    }

    // Structural fingerprint of a capability set — order-independent, covering every field that
    // affects how a capability is rendered or commanded, so any descriptor change triggers a re-sync.
    internal static string CapabilitiesSignature(IEnumerable<CapabilityDescriptor> caps) =>
        string.Join(";", caps
            .OrderBy(c => c.Key, StringComparer.Ordinal)
            .Select(c => $"{c.Key}|{c.Label}|{c.Unit}|{c.Commandable}|{c.Min}|{c.Max}|" +
                OptionsSignature(c.Options) +
                $"|{c.Type}|{c.Kind}|{c.Step}|{ValuesSignature(c.Values)}|" +
                (c.Fields is null ? "" : string.Join(",", c.Fields.Select(f =>
                    $"{f.Key}:{f.Label}:{f.Kind}:{f.Unit}:{f.Commandable}:{f.Min}:{f.Max}:{f.Step}:" +
                    $"{ValuesSignature(f.Values)}:{OptionsSignature(f.Options)}"))) +
                "|" + HistorySignature(c.History)));

    private static string HistorySignature(CapabilityHistory? h) =>
        h is null ? "" : $"{h.Record}:{h.Tolerance}:{h.MinIntervalSeconds}:{h.KeepForever}";

    private static string OptionsSignature(IEnumerable<CapabilityOption>? options) =>
        options is null ? "" : string.Join(",", options.Select(o => $"{o.Value}:{o.Label}"));

    private static string ValuesSignature(IEnumerable<string>? values) =>
        values is null ? "" : string.Join("/", values);

    protected override void PreStart()
    {
        base.PreStart();
        var mediator = DistributedPubSub.Get(Context.System).Mediator;
        mediator.Tell(new Subscribe("device-discovered", Self));
        mediator.Tell(new Subscribe("device-manifest", Self));
    }
}
