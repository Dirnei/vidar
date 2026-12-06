using System.Net;
using System.Text.Json;
using Akka.Actor;
using Akka.Event;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;

namespace Vidar.Communication.Govee;

/// <summary>The bridge's intervals; tests shorten them.</summary>
public sealed record GoveeBridgeTimings(
    TimeSpan AnnounceDelay,
    TimeSpan AccountRefresh,
    TimeSpan SweepInterval,
    TimeSpan SweepStartDelay,
    TimeSpan BudgetCheck,
    TimeSpan ScanTimeout)
{
    public static readonly GoveeBridgeTimings Default = new(
        // See RepeatAnnouncements: well past cluster settling.
        AnnounceDelay: TimeSpan.FromSeconds(20),
        AccountRefresh: TimeSpan.FromHours(6),
        SweepInterval: TimeSpan.FromMinutes(10),
        SweepStartDelay: TimeSpan.FromSeconds(5),
        BudgetCheck: TimeSpan.FromSeconds(30),
        ScanTimeout: TimeSpan.FromSeconds(3));
}

// Govee lamps over two routes: the lamp's own UDP protocol on the local network, and Govee's
// cloud API for what the lamp only offers there. A lamp is one device whichever way it was found,
// identified by the id it reports on both routes. There are three ways in:
//   - "Add lamp by address": the lamp is asked who it is and published as a discovered device;
//   - an API key: the account's lights are published as discovered devices with their names;
//   - scan ranges: every address is asked regularly, which also follows a lamp to a new address.
// One GoveeLampActor per accepted lamp does the talking; this actor tells it its routes.
public sealed class GoveeBridgeActor : PluginActorBase
{
    protected override string PluginId => "govee";

    public const string ApiKeySetting = "apiKey";
    public const string ScanRangesSetting = "scanRanges";
    /// <summary>Plugin-owned: JSON object lamp id → address, as learned from scan answers.</summary>
    public const string AddressesSetting = "addresses";
    /// <summary>Plugin-owned: "yyyy-MM-dd:count" of today's requests to Govee (UTC).</summary>
    public const string CloudRequestsSetting = "cloudRequests";
    /// <summary>Per-device: an address that wins over the learned one.</summary>
    public const string HostDeviceSetting = "host";

    public const string AddDeviceAction = "add-device";
    public const string RefreshAction = "refresh-devices";

    private const int ScanAttempts = 2;
    private const int AnnounceRepeats = 3;

    // Lists are built with `new List<T> { ... }` on purpose: never a collection expression in a
    // cluster message (see PluginManifest).
    public static readonly PluginManifest ManifestDefinition = new(
        "Govee",
        "\U0001F4A1",
        "Govee lamps over the local network, and through a Govee account for the lights, scenes and snapshots a lamp only offers there.",
        new List<PluginField>
        {
            new(ApiKeySetting, "API key", PluginFieldType.Password, Placeholder: "optional",
                Help: "From the Govee app (Profile → Settings → Apply for API Key). Offers the account's lights for onboarding and adds separate lights, scenes and snapshots."),
            new(ScanRangesSetting, "Scan ranges", Placeholder: "192.168.1.0/24",
                Help: "Network ranges searched for lamps every 10 minutes, comma-separated, each at most /22. A lamp only answers with LAN Control switched on in the Govee app."),
        },
        new List<PluginAction>
        {
            new(AddDeviceAction, "Add lamp by address", PluginActionKind.AddDevice,
                new List<PluginField>
                {
                    new("host", "Lamp address", Placeholder: "Lamp IP (e.g. 192.168.1.70)", Required: true),
                },
                "Enter the lamp's IP address. LAN Control must be switched on for the lamp in the Govee app. No Govee account is needed."),
            new(RefreshAction, "Refresh devices", PluginActionKind.General, new List<PluginField>(),
                "Reads the account's devices, scenes and snapshots again."),
        },
        DeviceSettings: new List<PluginField>
        {
            new(HostDeviceSetting, "Host / IP", Placeholder: "192.168.1.70",
                Help: "The lamp's network address. Leave empty to use the address found by the search."),
        });

    protected override PluginManifest Manifest => ManifestDefinition;

    public static Props Props(IGoveeLan lan, IGoveeCloud cloud, TimeProvider clock, GoveeBridgeTimings? timings = null) =>
        Akka.Actor.Props.Create(() => new GoveeBridgeActor(lan, cloud, clock, timings));

    private sealed class RefreshAccountTick { public static readonly RefreshAccountTick Instance = new(); }
    private sealed class SweepTick { public static readonly SweepTick Instance = new(); }
    private sealed class BudgetTick { public static readonly BudgetTick Instance = new(); }
    private sealed class AnnounceTick { public static readonly AnnounceTick Instance = new(); }
    private sealed record AddProbed(string Host, GoveeScanAnswer? Answer, IActorRef ReplyTo);
    private sealed record AccountLoaded(string ApiKey, IReadOnlyList<GoveeAccountDevice> Devices);
    private sealed record AccountFailed(string ApiKey, GoveeCloudException Error);
    private sealed record SweepDone(IReadOnlyList<GoveeScanAnswer> Answers);

    private sealed class Lamp(Guid deviceId, Dictionary<string, string> settings, IActorRef child)
    {
        public Guid DeviceId { get; } = deviceId;
        public Dictionary<string, string> Settings { get; set; } = settings;
        public IActorRef Child { get; } = child;
    }

    // What is known about a lamp that answered a scan, for announcing it.
    private sealed record Seen(string Sku, string? Firmware);

    private readonly IGoveeLan _lan;
    private readonly IGoveeCloud _cloud;
    private readonly GoveeRequestBudget _budget;
    private readonly GoveeBridgeTimings _timings;

    private readonly Dictionary<string, Lamp> _lamps = new();
    private readonly Dictionary<string, string> _addresses = new();
    private readonly Dictionary<string, Seen> _seen = new();
    private Dictionary<string, GoveeAccountDevice> _account = new();
    // Lamps announced as discovered: the id each was announced under and what was announced, so
    // an unchanged lamp is not published again on every search.
    private readonly Dictionary<string, (Guid Id, string Signature)> _announced = new();
    private int _announceRepeats;
    private int _childCounter;

    private bool _enabled = true;
    private bool _configured;
    private string? _apiKey;
    private string _rangesText = "";
    private GoveeScanPlan _plan = new(Array.Empty<IPAddress>(), Array.Empty<string>());
    private bool _accountLoaded;
    private bool _keyRejected;
    private string? _accountProblem;
    private bool _refreshing;
    private bool _sweeping;
    private IActorRef? _refreshAsker;
    private (string Status, int Count, string? Error)? _publishedStatus;

    public GoveeBridgeActor(IGoveeLan lan, IGoveeCloud cloud, TimeProvider clock, GoveeBridgeTimings? timings = null)
    {
        _lan = lan;
        _cloud = cloud;
        _budget = new GoveeRequestBudget(clock);
        _timings = timings ?? GoveeBridgeTimings.Default;

        Receive<DeviceCommand>(cmd =>
        {
            if (_lamps.TryGetValue(cmd.NativeId, out var lamp)) lamp.Child.Forward(cmd);
            else Log.Warning("No Govee lamp {NativeId}", cmd.NativeId);
        });

        Receive<AddProbed>(OnAddProbed);
        Receive<RefreshAccountTick>(_ => RefreshAccount(byUser: false));
        Receive<AccountLoaded>(OnAccountLoaded);
        Receive<AccountFailed>(OnAccountFailed);
        Receive<SweepTick>(_ => Sweep());
        Receive<SweepDone>(OnSweepDone);
        Receive<AnnounceTick>(_ => RepeatAnnouncements());

        Receive<BudgetTick>(_ =>
        {
            if (_budget.TakeUnsaved() is { } count)
                SaveSettings(new Dictionary<string, string> { [CloudRequestsSetting] = count });
            UpdateStatus();
        });

        Receive<GoveeLampActor.KeyRejected>(_ =>
        {
            if (_keyRejected) return;
            KeyWasRejected();
            ConfigureLamps();
            UpdateStatus();
        });
    }

    protected override void PreStart()
    {
        base.PreStart();
        Timers.StartPeriodicTimer("budget", BudgetTick.Instance, _timings.BudgetCheck, _timings.BudgetCheck);
        Timers.StartPeriodicTimer("announce", AnnounceTick.Instance, _timings.AnnounceDelay, _timings.AnnounceDelay);
    }

    // ── PluginActorBase overrides ───────────────────────────────────────────

    protected override void OnPluginRegistered(bool enabled, Dictionary<string, string> settings,
        List<RegisterDeviceForPolling> registrations)
    {
        // Learned addresses and the day's request count survive a restart in the plugin's settings.
        // What this run has learned since wins over what is stored.
        foreach (var (id, address) in ParseAddresses(settings.GetValueOrDefault(AddressesSetting)))
            _addresses.TryAdd(id, address);
        _budget.Restore(settings.GetValueOrDefault(CloudRequestsSetting));
        ApplySettings(enabled, settings);
    }

    protected override void OnConfigChanged(bool enabled, Dictionary<string, string> settings) =>
        ApplySettings(enabled, settings);

    private void ApplySettings(bool enabled, IReadOnlyDictionary<string, string> settings)
    {
        // Also true when the integration is switched on or off: timers and the account follow.
        var first = !_configured || enabled != _enabled;
        _enabled = enabled;
        _configured = true;

        var apiKey = settings.GetValueOrDefault(ApiKeySetting, "").Trim();
        var key = apiKey.Length == 0 ? null : apiKey;
        if (first || key != _apiKey)
        {
            _apiKey = key;
            _keyRejected = false;
            _accountProblem = null;
            _accountLoaded = false;
            Timers.Cancel("account");
            if (key is null)
            {
                // Without a key the separate lights, scenes and snapshots are not offered.
                _account = new Dictionary<string, GoveeAccountDevice>();
                foreach (var id in _lamps.Keys) Announce(id);
            }
            else if (enabled)
            {
                RefreshAccount(byUser: true);
                Timers.StartPeriodicTimer("account", RefreshAccountTick.Instance, _timings.AccountRefresh, _timings.AccountRefresh);
            }
        }

        var ranges = settings.GetValueOrDefault(ScanRangesSetting, "").Trim();
        if (first || ranges != _rangesText)
        {
            _rangesText = ranges;
            _plan = GoveeScanRanges.Parse(ranges);
            Timers.Cancel("sweep");
            if (enabled && _plan.Addresses.Count > 0)
                Timers.StartPeriodicTimer("sweep", SweepTick.Instance, _timings.SweepStartDelay, _timings.SweepInterval);
        }

        ConfigureLamps();
        UpdateStatus();
    }

    protected override void OnDeviceRegistered(Guid deviceId, string nativeId, RegisterDeviceForPolling registration)
    {
        if (_lamps.TryGetValue(nativeId, out var lamp) && lamp.DeviceId == deviceId)
            lamp.Settings = registration.Settings;
        else
        {
            if (lamp is not null) Context.Stop(lamp.Child);
            var sku = registration.Settings.GetValueOrDefault("model", "");
            var name = registration.Settings.GetValueOrDefault("name", nativeId);
            var child = Context.ActorOf(
                GoveeLampActor.Props(new GoveeLampConfig(nativeId, deviceId, name, sku), _lan, _cloud, _budget),
                $"govee-lamp-{Sanitize(nativeId)}-{++_childCounter}");
            _lamps[nativeId] = new Lamp(deviceId, registration.Settings, child);
        }
        // At a start the registrations arrive before the settings; ApplySettings then tells the
        // lamps their routes, so none briefly reads as having no route.
        if (!_configured) return;
        ConfigureLamp(nativeId);
        // A lamp accepted before the account was known got the local-only capabilities; this
        // publishes the set that is right now.
        Announce(nativeId);
        UpdateStatus();
    }

    protected override void OnAction(InvokePluginAction action)
    {
        switch (action.ActionId)
        {
            case AddDeviceAction: AddByAddress(action); break;
            case RefreshAction: RefreshByUser(); break;
            default: base.OnAction(action); break;
        }
    }

    // ── Add by address ──────────────────────────────────────────────────────

    // The lamp answers within a second or not at all, so the asker gets the real outcome rather
    // than "pending". Input values are not logged.
    private void AddByAddress(InvokePluginAction action)
    {
        var host = action.Values.GetValueOrDefault("host", "").Trim();
        if (host.Length == 0)
        {
            Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "The lamp's address is required"));
            return;
        }
        if (_lan.BindError is { } bindError)
        {
            Sender.Tell(new PluginActionResult(PluginActionOutcome.Error,
                $"Lamps cannot be reached locally: {bindError}. Lamps of the Govee account still work through the account."));
            return;
        }

        var replyTo = Sender;
        ProbeAsync(_lan, host, _timings.ScanTimeout).PipeTo(Self,
            success: answer => new AddProbed(host, answer, replyTo),
            failure: _ => new AddProbed(host, null, replyTo));
    }

    private static async Task<GoveeScanAnswer?> ProbeAsync(IGoveeLan lan, string host, TimeSpan timeout)
    {
        for (var attempt = 0; attempt < ScanAttempts; attempt++)
            if (await lan.ScanAsync(host, timeout) is { } answer) return answer;
        return null;
    }

    private void OnAddProbed(AddProbed m)
    {
        if (m.Answer is not { } answer)
        {
            m.ReplyTo.Tell(new PluginActionResult(PluginActionOutcome.Error,
                $"No Govee lamp answered at {m.Host}. Local control must be switched on for the lamp in the Govee app (device settings → LAN Control)."));
            return;
        }

        var id = answer.Device;
        _seen[id] = new Seen(answer.Sku, answer.WifiVersionSoft);
        // The address the user gave is the one that worked; the lamp's own idea of its address
        // only matters when a name was entered.
        var address = IPAddress.TryParse(m.Host, out _) ? m.Host : answer.Ip;
        if (Learn(id, address)) SaveAddresses();

        if (_lamps.TryGetValue(id, out var known))
        {
            ConfigureLamp(id);
            UpdateStatus();
            var overridden = known.Settings.GetValueOrDefault(HostDeviceSetting, "").Trim();
            m.ReplyTo.Tell(new PluginActionResult(PluginActionOutcome.Ok,
                overridden.Length > 0 && overridden != address
                    ? $"{NameOf(id)} is already a device. Its Host / IP setting ({overridden}) still wins over {address}: change or clear it on the device page."
                    : $"{NameOf(id)} is already a device and now uses {address}."));
            return;
        }

        Announce(id, force: true);
        Log.Info("Discovered Govee lamp {Name} ({NativeId})", NameOf(id), id);
        m.ReplyTo.Tell(new PluginActionResult(PluginActionOutcome.Ok,
            $"Found {NameOf(id)} at {address}. It is now in the discovered devices list."));
    }

    // ── Account ─────────────────────────────────────────────────────────────

    private void RefreshByUser()
    {
        if (_apiKey is null)
        {
            Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "Enter an API key first"));
            return;
        }
        _refreshAsker = Sender;
        RefreshAccount(byUser: true);
    }

    private void RefreshAccount(bool byUser)
    {
        if (_apiKey is not { } key || _refreshing) return;
        // A key Govee refused is not tried again on a timer, only when the user asks.
        if (!byUser && (_keyRejected || !_budget.TryCountBackground())) return;
        if (byUser) _budget.CountCommand();

        _refreshing = true;
        var previous = _account;
        LoadAccountAsync(_cloud, _budget, key, previous).PipeTo(Self,
            success: devices => new AccountLoaded(key, devices),
            failure: ex => new AccountFailed(key, AsCloudError(ex)));
    }

    // The device list is one request, the scenes one more per light. Runs off the actor thread and
    // touches nothing of the actor; the budget is safe to share.
    private static async Task<IReadOnlyList<GoveeAccountDevice>> LoadAccountAsync(IGoveeCloud cloud,
        GoveeRequestBudget budget, string key, IReadOnlyDictionary<string, GoveeAccountDevice> previous)
    {
        var devices = new List<GoveeAccountDevice>();
        var scenesAvailable = true;
        foreach (var declaration in await cloud.GetDevicesAsync(key))
        {
            if (!declaration.IsLight) continue;
            IReadOnlyList<GoveeCloudOption>? scenes = null;
            if (scenesAvailable && declaration.Find(GoveeCloudCommand.SceneInstance) is not null)
            {
                budget.CountCommand();
                try
                {
                    scenes = await cloud.GetScenesAsync(key, declaration.Sku, declaration.Device);
                }
                catch (GoveeCloudException ex)
                {
                    if (ex.Error == GoveeCloudError.LimitReached) budget.MarkLimitReached();
                    // The devices themselves are known; do not lose them over their scenes.
                    if (ex.Error != GoveeCloudError.Failed) scenesAvailable = false;
                }
            }

            var device = scenes is not null
                ? GoveeAccountDevice.From(declaration, scenes)
                // Scenes that could not be read this time stay as they were.
                : GoveeAccountDevice.From(declaration, []) with
                {
                    Scenes = previous.TryGetValue(declaration.Device, out var old)
                        ? old.Scenes
                        : new Dictionary<string, string>(),
                };
            devices.Add(device);
        }
        return devices;
    }

    private void OnAccountLoaded(AccountLoaded m)
    {
        if (m.ApiKey != _apiKey) return;
        _refreshing = false;
        _accountLoaded = true;
        _keyRejected = false;
        _accountProblem = null;
        _account = m.Devices.ToDictionary(d => d.Declaration.Device);

        foreach (var id in _account.Keys.Concat(_lamps.Keys).Distinct().ToList()) Announce(id);
        ConfigureLamps();
        UpdateStatus();
        Log.Info("Govee account: {Count} lights", _account.Count);

        _refreshAsker?.Tell(new PluginActionResult(PluginActionOutcome.Ok,
            _account.Count == 1 ? "1 light in the Govee account" : $"{_account.Count} lights in the Govee account",
            new List<string>(_account.Values.Select(d => $"{NameOf(d.Declaration.Device)} ({d.Declaration.Sku})"))));
        _refreshAsker = null;
    }

    private void OnAccountFailed(AccountFailed m)
    {
        if (m.ApiKey != _apiKey) return;
        _refreshing = false;
        switch (m.Error.Error)
        {
            case GoveeCloudError.KeyRejected: KeyWasRejected(); break;
            case GoveeCloudError.LimitReached: _budget.MarkLimitReached(); break;
            // What was read before stays in use; the lamps keep their account functions.
            default: _accountProblem = m.Error.Message; break;
        }
        Log.Warning("Govee account could not be read: {Reason}", m.Error.Message);
        ConfigureLamps();
        UpdateStatus();

        _refreshAsker?.Tell(new PluginActionResult(PluginActionOutcome.Error, m.Error.Message));
        _refreshAsker = null;
    }

    private void KeyWasRejected()
    {
        _keyRejected = true;
        _accountProblem = "Govee rejected the API key";
    }

    private static GoveeCloudException AsCloudError(Exception ex)
    {
        var inner = ex is AggregateException { InnerException: { } first } ? first : ex;
        return inner as GoveeCloudException ?? new GoveeCloudException(GoveeCloudError.Failed, inner.Message);
    }

    // ── Search ──────────────────────────────────────────────────────────────

    private void Sweep()
    {
        if (_sweeping || _plan.Addresses.Count == 0 || _lan.BindError is not null) return;
        _sweeping = true;
        _lan.SweepAsync(_plan.Addresses).PipeTo(Self,
            success: answers => new SweepDone(answers),
            failure: _ => new SweepDone(Array.Empty<GoveeScanAnswer>()));
    }

    private void OnSweepDone(SweepDone m)
    {
        _sweeping = false;
        var learned = false;
        foreach (var answer in m.Answers)
        {
            _seen[answer.Device] = new Seen(answer.Sku, answer.WifiVersionSoft);
            if (Learn(answer.Device, answer.Ip))
            {
                learned = true;
                Log.Info("Govee lamp {NativeId} found at a new address", answer.Device);
            }
            if (_lamps.ContainsKey(answer.Device)) ConfigureLamp(answer.Device);
            else Announce(answer.Device);
        }
        if (learned) SaveAddresses();
        UpdateStatus();
    }

    // ── Addresses ───────────────────────────────────────────────────────────

    private bool Learn(string id, string address)
    {
        if (_addresses.GetValueOrDefault(id) == address) return false;
        _addresses[id] = address;
        return true;
    }

    private void SaveAddresses() =>
        SaveSettings(new Dictionary<string, string> { [AddressesSetting] = JsonSerializer.Serialize(_addresses) });

    public static Dictionary<string, string> ParseAddresses(string? json)
    {
        var addresses = new Dictionary<string, string>();
        if (string.IsNullOrWhiteSpace(json)) return addresses;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return addresses;
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } address)
                    addresses[p.Name] = address;
        }
        catch (JsonException) { }
        return addresses;
    }

    // The address a lamp is talked to at: the device's own setting when filled, else the learned
    // one. None at all while the socket is not open: the lamp then works through the account.
    private string? AddressOf(string id)
    {
        if (_lan.BindError is not null) return null;
        if (_lamps.TryGetValue(id, out var lamp)
            && lamp.Settings.GetValueOrDefault(HostDeviceSetting, "").Trim() is { Length: > 0 } own)
            return own;
        return _addresses.GetValueOrDefault(id);
    }

    // ── Lamps ───────────────────────────────────────────────────────────────

    private void ConfigureLamps()
    {
        foreach (var id in _lamps.Keys) ConfigureLamp(id);
    }

    private void ConfigureLamp(string id)
    {
        if (!_lamps.TryGetValue(id, out var lamp)) return;
        // A refused key is withheld from the lamps so they do not keep asking with it.
        lamp.Child.Tell(new GoveeLampActor.Configure(AddressOf(id), _keyRejected ? null : _apiKey,
            _account.GetValueOrDefault(id)));
    }

    private string NameOf(string id)
    {
        if (_account.TryGetValue(id, out var account) && account.Declaration.Name.Length > 0)
            return account.Declaration.Name;
        if (_lamps.TryGetValue(id, out var lamp) && lamp.Settings.GetValueOrDefault("name") is { Length: > 0 } name)
            return name;
        return SkuOf(id) is { Length: > 0 } sku ? $"Govee {sku}" : "Govee lamp";
    }

    private string SkuOf(string id)
    {
        if (_account.TryGetValue(id, out var account) && account.Declaration.Sku.Length > 0)
            return account.Declaration.Sku;
        if (_seen.TryGetValue(id, out var seen) && seen.Sku.Length > 0) return seen.Sku;
        return _lamps.TryGetValue(id, out var lamp) ? lamp.Settings.GetValueOrDefault("model", "") : "";
    }

    // ── Announcing ──────────────────────────────────────────────────────────

    // Publishes a lamp with the capabilities that are right now: what the account declares for
    // it, or the local-only set. An accepted lamp is published under its device id with its
    // stored settings (the host then syncs the capabilities); any other as a discovered device.
    private void Announce(string id, bool force = false)
    {
        var capabilities = GoveeCapabilities.Build(_account.GetValueOrDefault(id));
        var accepted = _lamps.GetValueOrDefault(id);
        // While the account has not been read (yet, or it cannot be reached) nothing is known
        // about a lamp's account functions: saying "local only" now would take them away.
        if (accepted is not null && _apiKey is not null && !_accountLoaded) return;
        var signature = (accepted is null ? "new|" : "accepted|") + NameOf(id) + "|" + Signature(capabilities);
        if (!force && _announced.TryGetValue(id, out var before) && before.Signature == signature) return;

        var deviceId = accepted?.DeviceId ?? (_announced.TryGetValue(id, out var earlier) ? earlier.Id : Guid.NewGuid());
        _announced[id] = (deviceId, signature);

        Dictionary<string, string> metadata;
        if (accepted is not null) metadata = accepted.Settings;
        else
        {
            // Becomes the device's settings on accept. The address is deliberately not among
            // them: it stays the learned one, so the search can follow the lamp.
            metadata = new Dictionary<string, string> { ["name"] = NameOf(id), ["model"] = SkuOf(id) };
            if (_seen.TryGetValue(id, out var seen) && seen.Firmware is { Length: > 0 } firmware)
                metadata["firmware"] = firmware;
        }
        Discover(deviceId, id, capabilities, metadata, GoveeCapabilities.DeviceClass);
    }

    // A discovery published right after this node joined can reach nobody: the host's
    // subscription to the topic has to gossip here first, and a publish without a subscriber is
    // dropped silently. There is no acknowledgement either, so everything announced so far is
    // published again a few times, well past cluster settling. The host upserts; repeats are free.
    private void RepeatAnnouncements()
    {
        if (++_announceRepeats >= AnnounceRepeats) Timers.Cancel("announce");
        foreach (var id in _announced.Keys.ToList()) Announce(id, force: true);
    }

    private static string Signature(IEnumerable<CapabilityDescriptor> capabilities) =>
        string.Join(";", capabilities.Select(c =>
            $"{c.Key}:{c.Min}:{c.Max}:{c.Fields?.Count}:{(c.Values is null ? "" : string.Join("/", c.Values))}"));

    // Akka actor names cannot contain the colons of a lamp id.
    private static string Sanitize(string s) =>
        new(s.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());

    // ── Status ──────────────────────────────────────────────────────────────

    private void UpdateStatus()
    {
        var lamps = _lamps.Count;
        var local = _lamps.Keys.Count(id => AddressOf(id) is not null);
        var account = _apiKey is null ? "no account"
            : _keyRejected ? "API key rejected"
            : _accountProblem is not null ? "account unavailable"
            : !_accountLoaded ? "connecting to the account"
            : $"account connected ({(_account.Count == 1 ? "1 light" : $"{_account.Count} lights")})";
        SetStatusDetail($"{(lamps == 1 ? "1 lamp" : $"{lamps} lamps")}, {local} local, {account}");

        var status = PluginStatus.Running;
        var problems = new List<string>();
        if (_keyRejected)
        {
            status = PluginStatus.Error;
            problems.Add("Govee rejected the API key. Lamps with a known address keep working locally.");
        }
        else if (_accountProblem is not null)
        {
            status = PluginStatus.Degraded;
            problems.Add($"The Govee account could not be read: {_accountProblem}.");
        }
        if (_apiKey is not null && _budget.BackgroundStopped)
        {
            if (status == PluginStatus.Running) status = PluginStatus.Degraded;
            problems.Add($"The Govee account's daily request limit is nearly used up ({_budget.Count} requests today): " +
                "background updates are paused until midnight UTC, commands are still sent.");
        }
        if (_lan.BindError is { } bindError)
        {
            if (status == PluginStatus.Running) status = PluginStatus.Degraded;
            problems.Add($"{bindError}: lamps cannot be reached locally and work through the account only.");
        }
        foreach (var rangeError in _plan.Errors)
        {
            if (status == PluginStatus.Running) status = PluginStatus.Degraded;
            problems.Add($"Scan range ignored: {rangeError}.");
        }
        if (!_enabled) (status, problems) = (PluginStatus.Stopped, new List<string>());

        // PublishStatus restarts the heartbeat; only a change is worth that.
        (string Status, int Count, string? Error) published =
            (status.ToWire(), lamps, problems.Count == 0 ? null : string.Join(" ", problems));
        if (published == _publishedStatus) return;
        _publishedStatus = published;
        PublishStatus(published.Status, published.Count, published.Error);
    }
}
