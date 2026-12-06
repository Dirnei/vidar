using Akka.Actor;
using Akka.Event;
using Akka.Hosting;
using Vidar.Core.Messages;
using Vidar.Core.Sharding;
using Vidar.Core.Wire;

namespace Vidar.Communication.Govee;

/// <summary>What never changes about a lamp while its actor lives.</summary>
public sealed record GoveeLampConfig(string NativeId, Guid DeviceId, string Name, string Sku);

// One actor per accepted lamp. It knows up to two routes: the lamp's address (local UDP) and the
// account (Govee's cloud), and is told by the bridge whenever either changes (Configure).
//
// On/off, brightness, colour and colour temperature go to the lamp directly whenever its address
// is known, otherwise through the account. A lamp's separate lights, scenes and snapshots only
// exist in the account. A local command has no answer on the wire, so the lamp is asked for its
// state shortly afterwards; when it does not answer, or still shows something else, the command is
// sent once more through the account.
//
// All I/O runs off the actor thread and comes back as a message (PipeTo).
public sealed class GoveeLampActor : ReceiveActor, IWithTimers
{
    public ITimerScheduler Timers { get; set; } = null!;

    public static readonly TimeSpan LocalPollInterval = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan UnreachablePollInterval = TimeSpan.FromSeconds(30);
    /// <summary>How long after a local command the lamp is asked whether it took effect.</summary>
    public static readonly TimeSpan ConfirmDelay = TimeSpan.FromMilliseconds(400);
    // A lamp that answers but still shows the old state gets a second look before the command is
    // repeated through the account: the real H60B0 was only verified to show a change after 1 s.
    public static readonly TimeSpan ConfirmRecheckDelay = TimeSpan.FromMilliseconds(600);
    /// <summary>Account state of a lamp that also answers locally: only its separate lights.</summary>
    public static readonly TimeSpan CloudTogglePollInterval = TimeSpan.FromMinutes(10);
    /// <summary>Account state of a lamp without an address: everything.</summary>
    public static readonly TimeSpan CloudFullPollInterval = TimeSpan.FromSeconds(60);
    /// <summary>The account showed a change 3 s after a command on the real lamp.</summary>
    public static readonly TimeSpan CloudRereadDelay = TimeSpan.FromSeconds(3);

    public const int MissedPollsUntilUnreachable = 3;
    public const int MissedConfirmsUntilRetry = 2;
    private const int FailedCloudPollsUntilUnhealthy = 3;

    public const string NoRouteReason = "no address and no API key";

    /// <summary>Bridge → lamp: the routes as they are now. A null host means no local route, a
    /// null key no account.</summary>
    public sealed record Configure(string? Host, string? ApiKey, GoveeAccountDevice? Account);

    /// <summary>Lamp → bridge: Govee refused the API key on a request for this lamp.</summary>
    public sealed class KeyRejected
    {
        public static readonly KeyRejected Instance = new();
    }

    private sealed class LocalPoll { public static readonly LocalPoll Instance = new(); }
    private sealed class ConfirmPoll { public static readonly ConfirmPoll Instance = new(); }
    private sealed class CloudPoll { public static readonly CloudPoll Instance = new(); }
    private sealed class CloudReread { public static readonly CloudReread Instance = new(); }
    private sealed record LocalAnswer(string Host, GoveeLanStatus? Status, bool Confirming);
    private sealed record CloudStateAnswer(GoveeCloudState? State, GoveeCloudException? Error);
    private sealed record CloudCommandDone(string What, GoveeCloudException? Error, string? ChoiceKey, string? ChoiceName);

    // A local command still to be confirmed: what the lamp must show, and the same command for
    // the account in case it does not.
    private sealed record Pending(Func<GoveeLanStatus, bool> Shown, GoveeCloudCommand Retry, string What);

    private readonly ILoggingAdapter _log = Context.GetLogger();
    private readonly GoveeLampConfig _cfg;
    private readonly IGoveeLan _lan;
    private readonly IGoveeCloud _cloud;
    private readonly GoveeRequestBudget _budget;
    private readonly IActorRef? _shardProxy;

    private string? _host;
    private string? _apiKey;
    private GoveeAccountDevice? _account;
    private IReadOnlyList<GoveeToggle> _toggles = Array.Empty<GoveeToggle>();
    // The route the timers were last set up for; they are only restarted when it changes.
    private (string? Host, bool Cloud, bool Toggles)? _route;

    private int _missedPolls;
    private bool _slowPolling;
    private bool? _reachable;
    private int _failedCloudPolls;
    private bool _valueSinceHealth;

    private readonly Dictionary<string, Pending> _pending = new();
    private int _missedConfirms;
    private bool _rechecked;

    private GoveeLanStatus? _lastLocal;
    private bool _on;
    private int _brightness;
    private (int Rgb, int Kelvin)? _lastCloudColor;
    private readonly Dictionary<string, CapabilityValue> _reported = new();

    public static Props Props(GoveeLampConfig cfg, IGoveeLan lan, IGoveeCloud cloud, GoveeRequestBudget budget) =>
        Akka.Actor.Props.Create(() => new GoveeLampActor(cfg, lan, cloud, budget));

    public GoveeLampActor(GoveeLampConfig cfg, IGoveeLan lan, IGoveeCloud cloud, GoveeRequestBudget budget)
    {
        _cfg = cfg;
        _lan = lan;
        _cloud = cloud;
        _budget = budget;
        ActorRegistry.For(Context.System).TryGet<DeviceTwinRegion>(out _shardProxy);

        Receive<Configure>(OnConfigure);
        Receive<DeviceCommand>(OnCommand);

        Receive<LocalPoll>(_ => AskLamp(confirming: false));
        Receive<ConfirmPoll>(_ => AskLamp(confirming: true));
        Receive<LocalAnswer>(OnLocalAnswer);

        Receive<CloudPoll>(_ =>
        {
            // Background request: held back once the day's budget is nearly used up.
            if (CloudRoute && _budget.TryCountBackground()) AskAccount();
        });
        Receive<CloudReread>(_ =>
        {
            if (!CloudRoute) return;
            _budget.CountCommand();
            AskAccount();
        });
        Receive<CloudStateAnswer>(OnCloudState);
        Receive<CloudCommandDone>(OnCloudCommandDone);
    }

    private string Sku => _account?.Declaration.Sku is { Length: > 0 } sku ? sku : _cfg.Sku;

    private bool CloudRoute => _apiKey is not null && Sku.Length > 0;

    // ── Routes ──────────────────────────────────────────────────────────────

    private void OnConfigure(Configure m)
    {
        _host = string.IsNullOrWhiteSpace(m.Host) ? null : m.Host.Trim();
        _apiKey = string.IsNullOrWhiteSpace(m.ApiKey) ? null : m.ApiKey;
        _account = m.Account;
        _toggles = _account is null ? Array.Empty<GoveeToggle>() : GoveeCapabilities.Toggles(_account.Declaration);

        var route = (_host, CloudRoute, _toggles.Count > 0);
        if (route == _route) return;
        _route = route;

        Timers.CancelAll();
        _pending.Clear();
        _missedPolls = 0;
        _slowPolling = false;
        _failedCloudPolls = 0;

        if (_host is not null)
        {
            Self.Tell(LocalPoll.Instance);
            Timers.StartPeriodicTimer("local-poll", LocalPoll.Instance, LocalPollInterval, LocalPollInterval);
        }

        // With an address the lamp itself reports everything but its separate lights, so the
        // account is only asked when the lamp has some.
        if (CloudRoute && (_host is null || _toggles.Count > 0))
        {
            var interval = _host is null ? CloudFullPollInterval : CloudTogglePollInterval;
            Self.Tell(CloudPoll.Instance);
            Timers.StartPeriodicTimer("cloud-poll", CloudPoll.Instance, interval, interval);
        }

        if (_host is null && !CloudRoute)
            ReportHealth(false, $"Govee lamp {_cfg.Name}: {NoRouteReason}");
    }

    // ── Commands ────────────────────────────────────────────────────────────

    private void OnCommand(DeviceCommand cmd)
    {
        switch (cmd.CapabilityKey)
        {
            case GoveeCapabilities.LightKey:
                OnLightCommand(cmd.Value);
                break;

            case GoveeCapabilities.ColorKey:
                if (!cmd.Value.TryGetText(out var hex) || !GoveeCapabilities.TryParseHex(hex, out var r, out var g, out var b))
                {
                    _log.Warning("Govee lamp {Name}: colour must be #rrggbb", _cfg.Name);
                    break;
                }
                ClearChoices();
                Basic("color", "colour", GoveeLanMessages.Color(r, g, b),
                    s => s.Kelvin == 0 && s.R == r && s.G == g && s.B == b, GoveeCloudCommand.Color(r, g, b));
                break;

            case GoveeCapabilities.ColorTemperatureKey:
                if (cmd.Value.AsInt32() is not { } requested)
                {
                    _log.Warning("Govee lamp {Name}: colour temperature must be a number", _cfg.Name);
                    break;
                }
                var range = _account?.Declaration.Find(GoveeCloudCommand.ColorTemperatureInstance);
                var kelvin = Math.Clamp(requested,
                    range?.Min ?? GoveeCapabilities.DefaultMinKelvin, range?.Max ?? GoveeCapabilities.DefaultMaxKelvin);
                ClearChoices();
                Basic("color", "colour temperature", GoveeLanMessages.ColorTemperature(kelvin),
                    s => s.Kelvin == kelvin, GoveeCloudCommand.ColorTemperature(kelvin));
                break;

            case GoveeCapabilities.SceneKey:
                OnChoice(cmd.Value, GoveeCapabilities.SceneKey, _account?.Scenes, GoveeCloudCommand.Scene);
                break;

            case GoveeCapabilities.SnapshotKey:
                OnChoice(cmd.Value, GoveeCapabilities.SnapshotKey, _account?.Snapshots, GoveeCloudCommand.Snapshot);
                break;

            default:
                if (_toggles.FirstOrDefault(t => t.Key == cmd.CapabilityKey) is { } toggle)
                {
                    if (cmd.Value.TryGetBoolean(out var on)) AccountOnly(GoveeCloudCommand.Toggle(toggle.Instance, on), toggle.Label);
                    else _log.Warning("Govee lamp {Name}: {Light} takes true or false", _cfg.Name, toggle.Label);
                }
                else _log.Warning("Govee lamp {Name} has no capability {Key}", _cfg.Name, cmd.CapabilityKey);
                break;
        }
    }

    // {on, brightness}: off wins; a brightness also switches a lamp on that is off.
    private void OnLightCommand(CapabilityValue value)
    {
        bool? on = null;
        int? brightness = null;
        if (value.Kind == CapabilityValueKind.Object)
        {
            if (value.TryGetField("on", out var o) && o.TryGetBoolean(out var ob)) on = ob;
            if (value.TryGetField("brightness", out var br)) brightness = br.AsInt32();
        }
        else if (value.TryGetBoolean(out var b)) on = b;
        else brightness = value.AsInt32();

        if (on is null && brightness is null)
        {
            _log.Warning("Govee lamp {Name}: a light command needs on or brightness", _cfg.Name);
            return;
        }

        if (on == false)
        {
            Basic("turn", "off", GoveeLanMessages.Turn(false), s => !s.On, GoveeCloudCommand.Power(false));
            return;
        }
        if (on == true || !_on)
            Basic("turn", "on", GoveeLanMessages.Turn(true), s => s.On, GoveeCloudCommand.Power(true));
        if (brightness is { } requested)
        {
            var percent = Math.Clamp(requested, 1, 100);
            Basic("brightness", "brightness", GoveeLanMessages.Brightness(percent),
                s => s.Brightness == percent, GoveeCloudCommand.Brightness(percent));
        }
    }

    // On/off, brightness, colour, colour temperature: to the lamp when its address is known,
    // through the account otherwise.
    private void Basic(string kind, string what, string localMessage, Func<GoveeLanStatus, bool> shown,
        GoveeCloudCommand viaAccount)
    {
        if (_host is { } host)
        {
            _lan.SendAsync(host, localMessage);
            // A newer command of the same kind replaces the one still waiting to be confirmed,
            // so a retry never brings back a value the user has already moved on from.
            _pending[kind] = new Pending(shown, viaAccount, what);
            _missedConfirms = 0;
            _rechecked = false;
            Timers.StartSingleTimer("confirm", ConfirmPoll.Instance, ConfirmDelay);
        }
        else if (CloudRoute) SendToAccount(viaAccount, what);
        else NoRoute(what);
    }

    private void AccountOnly(GoveeCloudCommand command, string what, string? choiceKey = null, string? choiceName = null)
    {
        if (CloudRoute) SendToAccount(command, what, choiceKey, choiceName);
        else if (_host is null) NoRoute(what);
        else _log.Warning("Govee lamp {Name}: {What} needs an API key", _cfg.Name, what);
    }

    private void OnChoice(CapabilityValue value, string key, IReadOnlyDictionary<string, string>? choices,
        Func<string, GoveeCloudCommand> command)
    {
        if (!value.TryGetText(out var name) || choices is null || !choices.TryGetValue(name, out var valueJson))
        {
            _log.Warning("Govee lamp {Name}: unknown {Key}", _cfg.Name, key);
            return;
        }
        AccountOnly(command(valueJson), $"{key} {name}", key, name);
    }

    // A command has no answer channel; the reason shows as the device's health.
    private void NoRoute(string what)
    {
        _log.Warning("Govee lamp {Name}: {What} failed ({Reason})", _cfg.Name, what, NoRouteReason);
        ReportHealth(false, $"Govee lamp {_cfg.Name}: {NoRouteReason}");
    }

    private void SendToAccount(GoveeCloudCommand command, string what, string? choiceKey = null, string? choiceName = null)
    {
        _budget.CountCommand();
        _cloud.ControlAsync(_apiKey!, Sku, _cfg.NativeId, command).PipeTo(Self,
            success: () => new CloudCommandDone(what, null, choiceKey, choiceName),
            failure: ex => new CloudCommandDone(what, AsCloudError(ex), choiceKey, choiceName));
    }

    private void OnCloudCommandDone(CloudCommandDone m)
    {
        if (m.Error is not null)
        {
            _log.Warning("Govee lamp {Name}: {What} through the account failed ({Reason})", _cfg.Name, m.What, m.Error.Message);
            NoteCloudError(m.Error);
            // A command has no answer channel: a lamp only the account reaches shows why
            // nothing happened as its health.
            if (_host is null && m.Error.Error == GoveeCloudError.Failed)
                ReportHealth(false, $"Govee lamp {_cfg.Name}: {m.What} failed ({m.Error.Message})");
            return;
        }
        if (m.ChoiceKey is not null)
        {
            // The lamp does not report its scene: the state is the one activated last from here.
            ClearChoices();
            Report(m.ChoiceKey, m.ChoiceName);
        }
        // Never assumed: a lamp may change other lights on a switch command (the H60B0 allows
        // two of its three at once), so the state is read back.
        Timers.StartSingleTimer("cloud-reread", CloudReread.Instance, CloudRereadDelay);
    }

    // ── Local state ─────────────────────────────────────────────────────────

    private void AskLamp(bool confirming)
    {
        if (_host is not { } host) return;
        _lan.StatusAsync(host).PipeTo(Self,
            success: s => new LocalAnswer(host, s, confirming),
            failure: _ => new LocalAnswer(host, null, confirming));
    }

    private void OnLocalAnswer(LocalAnswer m)
    {
        if (m.Host != _host) return;

        if (m.Status is not { } status)
        {
            _missedPolls++;
            if (m.Confirming && _pending.Count > 0)
            {
                if (++_missedConfirms >= MissedConfirmsUntilRetry)
                {
                    LampUnreachable();
                    RetryThroughAccount(_pending.Values.ToList(), "the lamp does not answer");
                }
                else Timers.StartSingleTimer("confirm", ConfirmPoll.Instance, ConfirmDelay);
            }
            if (_missedPolls >= MissedPollsUntilUnreachable) LampUnreachable();
            return;
        }

        _missedPolls = 0;
        ReportHealth(true, null);
        if (_slowPolling)
        {
            _slowPolling = false;
            Timers.StartPeriodicTimer("local-poll", LocalPoll.Instance, LocalPollInterval, LocalPollInterval);
        }
        ApplyLocal(status);

        if (!m.Confirming || _pending.Count == 0) return;
        _missedConfirms = 0;
        var notShown = _pending.Values.Where(p => !p.Shown(status)).ToList();
        if (notShown.Count == 0) _pending.Clear();
        else if (!_rechecked)
        {
            _rechecked = true;
            Timers.StartSingleTimer("confirm", ConfirmPoll.Instance, ConfirmRecheckDelay);
        }
        else RetryThroughAccount(notShown, "the lamp did not apply it");
    }

    private void RetryThroughAccount(IReadOnlyList<Pending> commands, string why)
    {
        _pending.Clear();
        foreach (var p in commands)
        {
            if (CloudRoute)
            {
                _log.Info("Govee lamp {Name}: {What} sent through the account because {Why}", _cfg.Name, p.What, why);
                SendToAccount(p.Retry, p.What);
            }
            else _log.Warning("Govee lamp {Name}: {What} failed ({Why}; no API key to retry with)", _cfg.Name, p.What, why);
        }
    }

    private void LampUnreachable()
    {
        ReportHealth(false, $"Govee lamp {_cfg.Name} does not answer at {_host} (is LAN Control switched on for it in the Govee app?)");
        if (_slowPolling) return;
        _slowPolling = true;
        Timers.StartPeriodicTimer("local-poll", LocalPoll.Instance, UnreachablePollInterval, UnreachablePollInterval);
    }

    private void ApplyLocal(GoveeLanStatus status)
    {
        // A colour or colour temperature that changed without a command from here (the Govee
        // app, a scene ending) means the scene shown as active no longer is.
        if (_lastLocal is { } last && (last.Kelvin != status.Kelvin || last.R != status.R || last.G != status.G || last.B != status.B))
            ClearChoices();
        _lastLocal = status;

        ReportLight(status.On, status.Brightness);
        ReportColor(status.R, status.G, status.B, status.Kelvin);
    }

    // ── Account state ───────────────────────────────────────────────────────

    private void AskAccount() =>
        _cloud.GetStateAsync(_apiKey!, Sku, _cfg.NativeId).PipeTo(Self,
            success: s => new CloudStateAnswer(s, null),
            failure: ex => new CloudStateAnswer(null, AsCloudError(ex)));

    private void OnCloudState(CloudStateAnswer m)
    {
        if (m.State is not { } state)
        {
            NoteCloudError(m.Error!);
            // Only a lamp without an address depends on the account for its reachability.
            if (_host is null && m.Error!.Error == GoveeCloudError.Failed
                && ++_failedCloudPolls >= FailedCloudPollsUntilUnhealthy)
                ReportHealth(false, $"Govee lamp {_cfg.Name}: {m.Error.Message}");
            return;
        }
        _failedCloudPolls = 0;

        foreach (var toggle in _toggles)
            if (state.Toggles.TryGetValue(toggle.Instance, out var on)) Report(toggle.Key, on);

        // With an address the lamp's own answers are the state; the account only adds the lights.
        if (_host is not null) return;

        if (state.On is not null || state.Brightness is not null)
            ReportLight(state.On ?? _on, state.Brightness ?? _brightness);
        if (state.ColorRgb is not null || state.Kelvin is not null)
        {
            var color = (Rgb: state.ColorRgb ?? 0, Kelvin: state.Kelvin ?? 0);
            if (_lastCloudColor is { } last && last != color) ClearChoices();
            _lastCloudColor = color;
            ReportColor((color.Rgb >> 16) & 0xFF, (color.Rgb >> 8) & 0xFF, color.Rgb & 0xFF, color.Kelvin);
        }
        // Last: the host takes every reported value as a sign of life, and what the account
        // remembers of a lamp it has lost is not one.
        if (state.Online is { } online)
            ReportHealth(online, online ? null : OfflineReason);
    }

    private string OfflineReason =>
        $"Govee lamp {_cfg.Name} is offline according to the Govee account and has no local address "
        + "(is it on the Wi-Fi, with LAN Control switched on in the Govee app?)";

    private void NoteCloudError(GoveeCloudException error)
    {
        switch (error.Error)
        {
            case GoveeCloudError.LimitReached: _budget.MarkLimitReached(); break;
            case GoveeCloudError.KeyRejected: Context.Parent.Tell(KeyRejected.Instance); break;
        }
    }

    private static GoveeCloudException AsCloudError(Exception ex)
    {
        var inner = ex is AggregateException { InnerException: { } first } ? first : ex;
        return inner as GoveeCloudException ?? new GoveeCloudException(GoveeCloudError.Failed, inner.Message);
    }

    // ── Reporting ───────────────────────────────────────────────────────────

    private void ReportLight(bool on, int brightness)
    {
        _on = on;
        _brightness = brightness;
        Report(GoveeCapabilities.LightKey, CapabilityValue.Object(new Dictionary<string, CapabilityValue>
        {
            ["on"] = on,
            ["brightness"] = brightness,
        }));
    }

    // Colour temperature 0 means the lamp shows a colour; otherwise it shows white of that
    // temperature and its colour (0/0/0 then) says nothing.
    private void ReportColor(int r, int g, int b, int kelvin)
    {
        // The lamp is in one of the two modes; the other's last value is cleared, also on the
        // first report after a start, so a stored value from the earlier mode does not linger.
        if (kelvin > 0)
        {
            Report(GoveeCapabilities.ColorTemperatureKey, kelvin);
            Report(GoveeCapabilities.ColorKey, CapabilityValue.None);
        }
        else
        {
            Report(GoveeCapabilities.ColorKey, GoveeCapabilities.ToHex(r, g, b));
            Report(GoveeCapabilities.ColorTemperatureKey, CapabilityValue.None);
        }
    }

    private void ClearChoices()
    {
        foreach (var key in new[] { GoveeCapabilities.SceneKey, GoveeCapabilities.SnapshotKey })
            if (_reported.TryGetValue(key, out var shown) && !shown.IsNone) Report(key, CapabilityValue.None);
    }

    // Only changes are reported: the lamp is asked every few seconds and mostly says the same.
    private void Report(string key, CapabilityValue value)
    {
        if (_reported.TryGetValue(key, out var last) && last == value) return;
        _reported[key] = value;
        _valueSinceHealth = true;
        _shardProxy?.Tell(new DeviceStateUpdate(_cfg.DeviceId, key, value));
    }

    // Edge-triggered; the first observation always reports, so a lamp that is away at start does
    // not read as reachable.
    private void ReportHealth(bool reachable, string? reason)
    {
        // The host clears a device's unhealth on every value it gets, so an unreachable lamp is
        // reported again after one.
        if (_reachable == reachable && (reachable || !_valueSinceHealth)) return;
        _reachable = reachable;
        _valueSinceHealth = false;
        _shardProxy?.Tell(reachable
            ? new DeviceHealthy(_cfg.DeviceId)
            : new DeviceUnhealthy(_cfg.DeviceId, reason ?? "unreachable"));
    }
}
