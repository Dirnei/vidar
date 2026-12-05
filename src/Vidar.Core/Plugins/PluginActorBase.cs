using Akka.Actor;
using Akka.Cluster;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Event;
using Akka.Hosting;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Core.Sharding;
using Vidar.Core.Wire;

namespace Vidar.Core.Plugins;

public abstract class PluginActorBase : ReceiveActor, IWithTimers
{
    protected ILoggingAdapter Log { get; } = Context.GetLogger();
    protected IActorRef ShardProxy { get; }
    protected IActorRef PluginRegistry { get; }
    protected IActorRef Mediator { get; }
    public ITimerScheduler Timers { get; set; } = null!;

    private readonly Dictionary<string, Guid> _configuredDevices = new();
    private bool _enabled;
    private Dictionary<string, string> _settings = new();

    // Last status published; re-announced on a heartbeat (see PublishStatus).
    private string _lastStatus = "starting";
    private int _lastDeviceCount;
    private string? _lastError;
    private string? _statusDetail;
    private bool _statusPublished;

    // Set while the platform refuses this plugin (protocol version mismatch); see PluginRejected.
    private bool _rejected;
    // WireProtocol.Version, unless the test-only VIDAR_TEST_PROTOCOL_VERSION switch overrides it.
    private readonly int _protocolVersion = WireProtocol.AnnouncedVersion();

    private sealed class RetryRegistration { public static readonly RetryRegistration Instance = new(); }
    private sealed class RepublishStatus { public static readonly RepublishStatus Instance = new(); }
    private sealed class DataWatchdogCheck { public static readonly DataWatchdogCheck Instance = new(); }

    // Data-freshness watchdog (ExpectDataEvery): trips to a synthesized error when no data
    // lands within 3x the declared interval. The explicitly-set status above is never
    // overwritten by the watchdog, so recovery restores it exactly.
    private TimeSpan? _dataInterval;
    private DateTime _lastData;
    private bool _watchdogTripped;
    // Coarse elapsed text carried by the last publish, so a tripped watchdog republishes only when
    // that text actually changes rather than once per (possibly 2 s) check.
    private string? _lastPublishedElapsed;

    protected abstract string PluginId { get; }

    // A plugin declares its own kind. Providers expose devices; consumers act on them.
    // Consumer plugins override this; the host reads it off the status announcement and
    // never classifies plugins itself.
    protected virtual ApplicationType AppType => ApplicationType.Provider;

    // How this plugin presents itself: name, icon, description, settings fields and actions.
    // Sent with every registration. Build the lists with `new List<T> { ... }`, never a
    // collection expression — see PluginManifest.
    protected virtual PluginManifest Manifest => PluginManifest.Default(PluginId);

    /// <summary>Size of one <see cref="UiAssetChunk"/>; well below the default remoting frame.</summary>
    public const int UiAssetChunkSize = 48 * 1024;

    // Embedded UI assets of this plugin's assembly by asset name, read once on first use.
    private Dictionary<string, (byte[] Data, string Version)>? _uiAssets;

    private Dictionary<string, (byte[] Data, string Version)> UiAssets => _uiAssets ??= LoadUiAssets();

    // A UI asset is a manifest resource named "ui.<asset>" in the assembly of the concrete plugin
    // (csproj: <EmbeddedResource Include="ui/dist/card.js" LogicalName="ui.card.js" />). Its
    // version is the first 16 hex characters of the SHA-256 of its content.
    private Dictionary<string, (byte[] Data, string Version)> LoadUiAssets()
    {
        const string prefix = "ui.";
        var assets = new Dictionary<string, (byte[] Data, string Version)>();
        var assembly = GetType().Assembly;
        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || name.Length == prefix.Length) continue;
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream is null) continue;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            var data = buffer.ToArray();
            var version = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data))[..16].ToLowerInvariant();
            assets[name[prefix.Length..]] = (data, version);
        }
        return assets;
    }

    /// <summary>The UI assets embedded in this plugin's assembly: asset name → version.</summary>
    protected IReadOnlyDictionary<string, string> EmbeddedUiAssets =>
        UiAssets.ToDictionary(kv => kv.Key, kv => kv.Value.Version);

    /// <summary>
    /// Builds the manifest's UI section from the given card declarations, keeping only the cards
    /// whose asset is actually embedded and stamping each with its asset's version. Returns null
    /// when none is, so a worker built without its UI simply declares no card.
    /// </summary>
    protected PluginUi? EmbeddedUi(params PluginUiCard[] cards)
    {
        var present = new List<PluginUiCard>();
        foreach (var card in cards)
            if (UiAssets.TryGetValue(card.Asset, out var asset))
                present.Add(card with { Version = asset.Version });
        return present.Count == 0 ? null : new PluginUi(present);
    }

    private void HandleGetUiAsset(GetUiAsset msg)
    {
        if (!UiAssets.TryGetValue(msg.Asset, out var asset))
        {
            Sender.Tell(new UiAssetChunk(msg.Asset, Array.Empty<byte>(), 0, "", false));
            return;
        }
        var offset = Math.Clamp(msg.Offset, 0, asset.Data.Length);
        var length = Math.Min(UiAssetChunkSize, asset.Data.Length - offset);
        var data = new byte[length];
        Buffer.BlockCopy(asset.Data, offset, data, 0, length);
        Sender.Tell(new UiAssetChunk(msg.Asset, data, asset.Data.Length, asset.Version, true));
    }

    protected PluginActorBase()
    {
        var actorRegistry = ActorRegistry.For(Context.System);
        PluginRegistry = actorRegistry.Get<PluginRegistry>();
        ShardProxy = actorRegistry.Get<DeviceTwinRegion>();
        Mediator = DistributedPubSub.Get(Context.System).Mediator;

        Receive<ClusterEvent.CurrentClusterState>(_ => { });
        Receive<ClusterEvent.MemberUp>(msg =>
        {
            // A refused plugin only retries on its slow timer, never on cluster events.
            if (msg.Member.HasRole("host") && !_rejected)
                Register();
        });

        Receive<PluginRejected>(msg =>
        {
            _rejected = true;
            Log.Error("The platform refused to register plugin '{PluginId}': {Reason}. Retrying in {Retry}.",
                PluginId, msg.Reason, RejectedRetryInterval);
            Timers.StartSingleTimer("registration-retry", RetryRegistration.Instance, RejectedRetryInterval);
        });

        Receive<RetryRegistration>(_ => Register());

        Receive<PluginRegistered>(msg =>
        {
            _rejected = false;
            Timers.Cancel("registration-retry");
            foreach (var reg in msg.Registrations)
            {
                _configuredDevices[reg.NativeId] = reg.DeviceId;
                OnDeviceRegistered(reg.DeviceId, reg.NativeId, reg);
            }
            _enabled = msg.Enabled;
            _settings = msg.Settings;
            OnPluginRegistered(msg.Enabled, msg.Settings, msg.Registrations);
        });

        Receive<IntegrationConfigChanged>(msg =>
        {
            if (msg.IntegrationId != PluginId) return;
            _enabled = msg.Enabled;
            _settings = msg.Settings;
            OnConfigChanged(msg.Enabled, msg.Settings);
        });

        Receive<RegisterDeviceForPolling>(msg =>
        {
            if (msg.CommunicationType != PluginId) return;
            _configuredDevices[msg.NativeId] = msg.DeviceId;
            OnDeviceRegistered(msg.DeviceId, msg.NativeId, msg);
        });

        // Heartbeat: re-announce the last status so presence survives the application-status
        // pubsub subscription race on a freshly-started node and host/status-actor restarts.
        Receive<RepublishStatus>(_ => DoPublishStatus());

        Receive<DataWatchdogCheck>(_ => CheckDataFreshness());

        // Manifest action invoked through the host's generic action endpoint. Input values are
        // deliberately not logged: they can be secrets.
        Receive<InvokePluginAction>(msg => OnAction(msg));

        // Snapshot request relayed by the host for a device of this plugin.
        Receive<CaptureSnapshot>(msg => OnCaptureSnapshot(msg));

        // Resource request relayed by the host for a device of this plugin.
        Receive<DeviceResourceRequest>(msg => OnDeviceResource(msg));

        // The host pulls an embedded UI asset chunk by chunk and caches it.
        Receive<GetUiAsset>(HandleGetUiAsset);
    }

    protected override void PreStart()
    {
        base.PreStart();
        Cluster.Get(Context.System).Subscribe(Self, typeof(ClusterEvent.MemberUp));
        Register();
    }

    // The protocol version rides on every registration; the platform refuses any but its own.
    private void Register() =>
        PluginRegistry.Tell(new RegisterPlugin(PluginId, Self, Manifest, ProtocolVersion: _protocolVersion));

    /// <summary>How long a refused plugin waits before it asks to be registered again.</summary>
    protected virtual TimeSpan RejectedRetryInterval => TimeSpan.FromSeconds(60);

    protected void Discover(Guid deviceId, string nativeId,
        List<CapabilityDescriptor> capabilities, Dictionary<string, string> metadata,
        string? deviceClass = null)
    {
        var msg = new DeviceDiscovered(deviceId, PluginId, nativeId, capabilities, metadata, deviceClass);
        Mediator.Tell(new Publish("device-discovered", msg));
    }

    /// <summary>Reports a device's state. Numbers, booleans and strings convert implicitly.</summary>
    protected void ReportState(Guid deviceId, string capabilityKey, CapabilityValue value)
    {
        ShardProxy.Tell(new DeviceStateUpdate(deviceId, capabilityKey, value));
        DataReceived();
    }

    /// <summary>
    /// Convenience for a value a mapper holds as <c>object</c> (a dictionary of fields, a list, a
    /// boxed number). Throws an <see cref="ArgumentException"/> naming the type when it is not a
    /// capability value; nothing is reported then.
    /// </summary>
    protected void ReportState(Guid deviceId, string capabilityKey, object? value) =>
        ReportState(deviceId, capabilityKey, CapabilityValue.From(value));

    /// <summary>
    /// Declares that this plugin produces device data at least every <paramref name="interval"/>.
    /// When no data (ReportState or DataReceived) lands within 3x the interval, the plugin is
    /// reported as <c>error</c> with a "no data received for ..." reason; the next data restores
    /// the last explicitly-set status. Call again (e.g. from OnConfigChanged) to re-arm with a
    /// new interval.
    /// </summary>
    protected void ExpectDataEvery(TimeSpan interval)
    {
        _dataInterval = interval;
        _lastData = DateTime.UtcNow;
        _watchdogTripped = false;
        Timers.StartPeriodicTimer("data-watchdog", DataWatchdogCheck.Instance, interval, interval);
    }

    /// <summary>Disarms the freshness watchdog (e.g. when the plugin is disabled).</summary>
    protected void StopExpectingData()
    {
        _dataInterval = null;
        Timers.Cancel("data-watchdog");
        if (!_watchdogTripped) return;
        _watchdogTripped = false;
        DoPublishStatus();
    }

    /// <summary>
    /// Feeds the freshness watchdog without reporting device state — for bridges that dedupe
    /// unchanged data before ReportState: a successful-but-unchanged poll cycle still counts
    /// as received data.
    /// </summary>
    protected void DataReceived()
    {
        _lastData = DateTime.UtcNow;
        if (!_watchdogTripped) return;
        _watchdogTripped = false;
        Log.Info("Data resumed after watchdog trip; restoring status '{Status}'", _lastStatus);
        DoPublishStatus();
    }

    private void CheckDataFreshness()
    {
        if (_dataInterval is not { } interval) return;
        var elapsed = DateTime.UtcNow - _lastData;
        if (elapsed < interval * 3) return;
        if (!_watchdogTripped)
        {
            _watchdogTripped = true;
            Log.Warning("No data received for {Elapsed} (expected every {Interval}); reporting error",
                elapsed, interval);
            DoPublishStatus();
            return;
        }
        // While tripped, republish only when the coarse reason text has actually changed: the
        // announced elapsed time stays fresh without one cluster-wide publish per check for as
        // long as the outage lasts (a 2 s polling interval means days of them).
        if (FormatElapsed(elapsed) != _lastPublishedElapsed)
            DoPublishStatus();
    }

    private static string FormatElapsed(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours}h"
        : t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m"
        : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m"
        : $"{Math.Max(0, (int)t.TotalSeconds)}s";

    protected void ReportOffline(Guid deviceId)
    {
        ShardProxy.Tell(new DeviceOffline(deviceId));
    }

    /// <summary>Reports a single device unreachable/broken with a reason; recover with <see cref="ReportDeviceHealthy"/>.</summary>
    protected void ReportDeviceUnhealthy(Guid deviceId, string reason)
    {
        ShardProxy.Tell(new DeviceUnhealthy(deviceId, reason));
    }

    /// <summary>Reports a previously unhealthy device reachable again.</summary>
    protected void ReportDeviceHealthy(Guid deviceId)
    {
        ShardProxy.Tell(new DeviceHealthy(deviceId));
    }

    protected void PublishStatus(string status, int deviceCount, string? error = null)
    {
        _lastStatus = status;
        _lastDeviceCount = deviceCount;
        _lastError = error;
        _statusPublished = true;
        DoPublishStatus();

        // The application-status pubsub is fire-and-forget: a fresh node's publish can arrive
        // before the host's subscription has gossiped to this node's mediator (silently lost as
        // dead letters), and the host holds status only in memory. Re-announce on a heartbeat so
        // the application reliably appears (and reappears after a host/status-actor restart).
        // Idempotent — the host just overwrites the latest status per application id.
        Timers.StartPeriodicTimer("status-heartbeat", RepublishStatus.Instance,
            TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(15));
    }

    /// <summary>Reports the plugin healthy (<c>running</c>), preserving the last announced device count.</summary>
    protected void ReportPluginHealthy() =>
        PublishStatus(PluginStatus.Running.ToWire(), _lastDeviceCount);

    /// <summary>Reports the plugin unhealthy (<c>error</c>) with a reason, preserving the last announced device count.</summary>
    protected void ReportPluginUnhealthy(string reason) =>
        PublishStatus(PluginStatus.Error.ToWire(), _lastDeviceCount, reason);

    private void DoPublishStatus()
    {
        // A tripped watchdog overrides the explicitly-set status on the wire (but never
        // overwrites it): recovery announces the explicit status again unchanged.
        var elapsedText = _watchdogTripped ? FormatElapsed(DateTime.UtcNow - _lastData) : null;
        var (status, error) = _watchdogTripped
            ? (PluginStatus.Error.ToWire(), $"no data received for {elapsedText}")
            : (_lastStatus, _lastError);
        _lastPublishedElapsed = elapsedText;
        Mediator.Tell(new Publish("application-status",
            new ApplicationStatusUpdate(PluginId, status, _lastDeviceCount, error, AppType, _statusDetail)));
    }

    /// <summary>
    /// Attaches a short detail line to this plugin's status ("Connected as a@b.c · 3 devices"),
    /// shown on its card; null clears it. Republished right away and on every heartbeat.
    /// </summary>
    protected void SetStatusDetail(string? detail)
    {
        if (_statusDetail == detail) return;
        _statusDetail = detail;
        // Before the plugin announced any status there is nothing to republish; the detail then
        // rides on the first PublishStatus.
        if (_statusPublished) DoPublishStatus();
    }

    /// <summary>
    /// Asks the host to store a patch to this plugin's own settings. The host merges it and
    /// answers with <see cref="IntegrationConfigChanged"/>, so the plugin reacts in
    /// <see cref="OnConfigChanged"/> exactly as for a change made by a user. Never log the values.
    /// </summary>
    protected void SaveSettings(Dictionary<string, string> set, List<string>? remove = null, bool? enabled = null) =>
        PluginRegistry.Tell(new UpdatePluginSettings(PluginId, set, remove, enabled));

    /// <summary>
    /// Re-announces the current <see cref="Manifest"/> while running (e.g. after the choices of a
    /// Select input changed). Does not trigger a new <see cref="PluginRegistered"/>.
    /// </summary>
    protected void AnnounceManifest() =>
        PluginRegistry.Tell(new RegisterPlugin(PluginId, Self, Manifest, ManifestOnly: true,
            ProtocolVersion: _protocolVersion));

    protected Guid? GetDeviceId(string nativeId) =>
        _configuredDevices.TryGetValue(nativeId, out var id) ? id : null;

    protected int ConfiguredDeviceCount => _configuredDevices.Count;
    protected bool IsEnabled => _enabled;
    protected IReadOnlyDictionary<string, string> Settings => _settings;

    protected virtual void OnPluginRegistered(bool enabled, Dictionary<string, string> settings,
        List<RegisterDeviceForPolling> registrations) { }

    protected virtual void OnConfigChanged(bool enabled, Dictionary<string, string> settings) { }

    protected virtual void OnDeviceRegistered(Guid deviceId, string nativeId,
        RegisterDeviceForPolling registration) { }

    /// <summary>
    /// Handles a manifest action. Answer the asker with a <see cref="PluginActionResult"/>:
    /// <c>Sender.Tell(...)</c> directly, or capture <c>Sender</c> and answer when an async probe
    /// completes. Never log <see cref="InvokePluginAction.Values"/>.
    /// </summary>
    protected virtual void OnAction(InvokePluginAction action) =>
        Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "unknown action"));

    /// <summary>
    /// Handles a snapshot request for one of this plugin's devices. Answer the asker with a
    /// <see cref="SnapshotResult"/>. The default says "no image", so a plugin without cameras
    /// yields "not available" instead of a timeout.
    /// </summary>
    protected virtual void OnCaptureSnapshot(CaptureSnapshot request) =>
        Sender.Tell(new SnapshotResult(null));

    /// <summary>
    /// Handles a resource request for one of this plugin's devices (an image, a list that is not
    /// stored as state, an upload). Answer the asker with a <see cref="DeviceResourceResult"/>:
    /// directly, or capture <c>Sender</c> (or <c>Forward</c> to a device actor) and answer later.
    /// The default says "not found", so a plugin without resources yields 404 instead of a timeout.
    /// </summary>
    protected virtual void OnDeviceResource(DeviceResourceRequest request) =>
        Sender.Tell(DeviceResourceResult.Error(404, "This device has no such resource"));
}
