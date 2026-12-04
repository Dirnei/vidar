using System.Text.Json;
using Akka.Actor;
using Akka.Event;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Core.Plugins;

namespace Vidar.Communication.Loxone;

public sealed class LoxoneBridgeActor : PluginActorBase
{
    protected override string PluginId => "loxone";

    // How this integration presents itself (see PluginManifest). Lists are built with
    // `new List<T> { ... }` on purpose: never a collection expression in a cluster message.
    public static readonly PluginManifest ManifestDefinition = BuildManifest(new List<LoxoneMiniserver>());

    /// <summary>
    /// The manifest for the given set of Miniservers: "remove-miniserver" offers exactly those as
    /// choices and is absent while there is none, so the manifest follows the stored settings.
    /// </summary>
    public static PluginManifest BuildManifest(IReadOnlyList<LoxoneMiniserver> miniservers)
    {
        var actions = new List<PluginAction>
        {
            new("add-miniserver", "Add Miniserver", PluginActionKind.General,
                new List<PluginField>
                {
                    new("host", "Miniserver address", Placeholder: "192.168.1.77 or miniserver.local", Required: true),
                    new("user", "Username", Placeholder: "Loxone user", Required: true),
                    new("password", "Password", PluginFieldType.Password, Placeholder: "Loxone password", Required: true),
                },
                "Sign in to a Miniserver on your network. You can add more than one."),
        };

        if (miniservers.Count > 0)
        {
            var options = new List<PluginFieldOption>();
            foreach (var m in miniservers)
                options.Add(new PluginFieldOption(m.Serial, $"{m.Host} ({m.Serial})"));
            actions.Add(new("remove-miniserver", "Remove Miniserver", PluginActionKind.General,
                new List<PluginField>
                {
                    new("serial", "Miniserver", PluginFieldType.Select, DefaultValue: miniservers[0].Serial,
                        Required: true, Options: options),
                },
                "Stops talking to this Miniserver. Its devices stay configured until you delete them."));
        }

        return new PluginManifest(
            "Loxone",
            "\U0001F7E9",
            "Loxone Miniserver — relays, dimmers, light scenes, presence, smoke, Touch. Use Add Miniserver; you can add more than one.",
            new List<PluginField>(),
            actions);
    }

    // Computed from the stored Miniserver list, so the "remove" choices follow the settings.
    protected override PluginManifest Manifest => BuildManifest(ParseManifest(Settings));

    public static Props Props(string brokerHost, int brokerPort, string baseTopic) =>
        Akka.Actor.Props.Create(() => new LoxoneBridgeActor(brokerHost, brokerPort, baseTopic, null));

    // With the sign-in client (the loxone2mqtt sidecar's /auth endpoint) "add-miniserver" works.
    public static Props Props(string brokerHost, int brokerPort, string baseTopic, ILoxoneSidecar sidecar) =>
        Akka.Actor.Props.Create(() => new LoxoneBridgeActor(brokerHost, brokerPort, baseTopic, sidecar));

    // Ceiling for one Miniserver probe; below the host's 20 s action timeout so the user gets
    // this plugin's own message.
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(15);

    private readonly ILoxoneSidecar? _sidecar;

    // Outcome of an add-miniserver probe, back on the actor thread. Probe is null when it failed.
    private sealed record ProbeCompleted(
        string Host, string User, string Password, LoxoneProbeResult? Probe, Exception? Error, IActorRef ReplyTo);

    // The Miniserver choices last announced with the manifest; re-announce only when they change.
    private string _announcedMiniservers = "";

    private readonly string _brokerHost;
    private readonly int _brokerPort;
    private readonly string _baseTopic;

    // serial -> per-Miniserver child (owns that serial's MQTT connection)
    private readonly Dictionary<string, IActorRef> _children = new();

    // Serials whose own broker connection is down (see LoxoneTransportChanged). Aggregated into
    // plugin health: one flaky Miniserver shouldn't flag the whole integration down, but ALL of
    // them unreachable means this plugin demonstrably cannot deliver device data.
    private readonly HashSet<string> _offlineChildren = new();

    public LoxoneBridgeActor(string brokerHost, int brokerPort, string baseTopic, ILoxoneSidecar? sidecar = null)
    {
        _sidecar = sidecar;
        _brokerHost = brokerHost;

        Receive<ProbeCompleted>(HandleProbeCompleted);

        _brokerPort = brokerPort;
        _baseTopic = baseTopic;

        // The child parsed a fresh structure manifest — discover every control. NativeId is
        // "<serial>/<uuid>". Re-runs on every structure republish (structure re-sync): the host
        // DiscoveryManager absorbs capability changes; the child publishes a manifest snapshot
        // (Task 7) so vanished controls get retired.
        Receive<ControlsDiscovered>(msg =>
        {
            var byUuid = new Dictionary<string, Guid>();

            foreach (var control in msg.Structure.Controls)
            {
                var capabilities = LoxoneControlMapper.Map(control);
                if (capabilities.Count == 0) continue; // present-fields: skip unsupported types

                var nativeId = $"{msg.Serial}/{control.Uuid}";
                var deviceId = GetDeviceId(nativeId) ?? Guid.NewGuid();
                byUuid[control.Uuid] = deviceId;
                var roomName = msg.Structure.Rooms.FirstOrDefault(r => r.Uuid == control.RoomUuid)?.Name ?? "";

                Discover(deviceId, nativeId, capabilities, new Dictionary<string, string>
                {
                    ["serial"] = msg.Serial,
                    ["uuid"] = control.Uuid,
                    ["type"] = control.Type,
                    ["name"] = control.Name,
                    // Generic external-room labels: the platform lists these rooms and maps them
                    // to Vidar rooms. The scope is this Miniserver's serial.
                    [ExternalRoomLabels.RoomId] = control.RoomUuid ?? "",
                    [ExternalRoomLabels.RoomName] = roomName,
                    [ExternalRoomLabels.Scope] = msg.Serial,
                }, LoxoneControlMapper.DeviceClass(control));
            }

            // Reply with the uuid->deviceId map so the child can tag DeviceStateUpdates and route
            // commands without re-deriving id assignment itself (the bridge owns GetDeviceId/Discover).
            Sender.Tell(new ControlIds(msg.Serial, byUuid));

            PublishStatus("running", _children.Count);
        });

        // A child reports its own MQTT broker connectivity; aggregate into plugin health.
        // Edge-triggered: unhealthy only once ALL currently-spawned children have lost the broker,
        // healthy again as soon as any one of them reconnects.
        Receive<LoxoneTransportChanged>(msg =>
        {
            if (!IsEnabled) return; // don't override an explicit "stopped" with error/running

            if (!msg.Online)
            {
                _offlineChildren.Add(msg.Serial);
                if (_children.Count > 0 && _offlineChildren.Count == _children.Count)
                    ReportPluginUnhealthy(msg.Reason ?? $"MQTT broker unreachable ({msg.Serial})");
            }
            else
            {
                var wasFullyOffline = _children.Count > 0 && _offlineChildren.Count == _children.Count;
                _offlineChildren.Remove(msg.Serial);
                if (wasFullyOffline)
                    ReportPluginHealthy();
            }
        });

        // Route a command to the child owning its serial (NativeId = "<serial>/<uuid>").
        Receive<DeviceCommand>(cmd =>
        {
            var serial = cmd.NativeId.Split('/', 2)[0];
            if (_children.TryGetValue(serial, out var child)) child.Forward(cmd);
            else Log.Warning("No Loxone child for serial {Serial} (NativeId {NativeId})", serial, cmd.NativeId);
        });
    }

    // ── Miniserver management ───────────────────────────────────────────────

    // "add-miniserver" probes the Miniserver through the sidecar (off the actor thread; the reply
    // target travels with the result) and stores it; "remove-miniserver" drops one. Both store
    // the complete `miniservers` list through the host, which answers with
    // IntegrationConfigChanged - that is where children are synced and the manifest refreshed.
    // Input values are never logged.
    protected override void OnAction(InvokePluginAction action)
    {
        switch (action.ActionId)
        {
            case "add-miniserver":
            {
                var host = action.Values.GetValueOrDefault("host", "").Trim();
                var user = action.Values.GetValueOrDefault("user", "").Trim();
                var password = action.Values.GetValueOrDefault("password", "");
                if (host.Length == 0 || user.Length == 0 || password.Length == 0)
                {
                    Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "Address, username and password are required"));
                    return;
                }
                if (_sidecar is null)
                {
                    Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "Adding a Miniserver is not available in this worker"));
                    return;
                }

                var replyTo = Sender;
                var sidecar = _sidecar;
                Log.Info("Probing a Loxone Miniserver (add-miniserver)");
                ProbeAsync(sidecar, host, user, password).PipeTo(Self,
                    success: probe => new ProbeCompleted(host, user, password, probe, null, replyTo),
                    failure: ex => new ProbeCompleted(host, user, password, null, ex, replyTo));
                return;
            }
            case "remove-miniserver":
            {
                var serial = action.Values.GetValueOrDefault("serial", "").Trim();
                var miniservers = ParseManifest(Settings);
                var remaining = miniservers.Where(m => m.Serial != serial).ToList();
                if (remaining.Count == miniservers.Count)
                {
                    Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "That Miniserver is not configured."));
                    return;
                }

                // Like adding, removing keeps the integration enabled only while a Miniserver is left.
                SaveSettings(BuildMiniserverSettings(remaining), enabled: remaining.Count > 0);
                Sender.Tell(new PluginActionResult(PluginActionOutcome.Ok, $"Miniserver {serial} removed"));
                return;
            }
            default:
                base.OnAction(action);
                return;
        }
    }

    private static async Task<LoxoneProbeResult> ProbeAsync(ILoxoneSidecar sidecar, string host, string user, string password)
    {
        using var cts = new CancellationTokenSource(ProbeTimeout);
        return await sidecar.ProbeAsync(host, user, password, cts.Token);
    }

    private void HandleProbeCompleted(ProbeCompleted msg)
    {
        if (msg.Probe is null)
        {
            Log.Warning("Loxone add-miniserver probe failed: {Error}", msg.Error?.GetType().Name);
            msg.ReplyTo.Tell(new PluginActionResult(PluginActionOutcome.Error, DescribeProbeError(msg.Error)));
            return;
        }

        // An entry with the same serial is replaced (new address or credentials), never duplicated.
        var miniservers = ParseManifest(Settings)
            .Where(m => m.Serial != msg.Probe.Serial)
            .Append(new LoxoneMiniserver(msg.Probe.Serial, msg.Host, msg.User, msg.Password))
            .ToList();
        SaveSettings(BuildMiniserverSettings(miniservers), enabled: true);

        msg.ReplyTo.Tell(new PluginActionResult(PluginActionOutcome.Ok,
            $"Miniserver {msg.Probe.Serial} added. Its controls appear in Setup shortly.",
            new List<string>
            {
                $"{msg.Host} ({msg.Probe.Serial}): {msg.Probe.ControlCount} control{(msg.Probe.ControlCount == 1 ? "" : "s")}, "
                    + $"{msg.Probe.RoomCount} room{(msg.Probe.RoomCount == 1 ? "" : "s")}",
            }));
    }

    /// <summary>
    /// The settings patch that stores a Miniserver list. The JSON shape is read by
    /// <see cref="ParseManifest"/> here and by load_miniservers_from_mongo in the loxone2mqtt
    /// sidecar - do not drift the field names; existing installations depend on them.
    /// </summary>
    public static Dictionary<string, string> BuildMiniserverSettings(IReadOnlyList<LoxoneMiniserver> miniservers) =>
        new Dictionary<string, string>
        {
            ["miniservers"] = JsonSerializer.Serialize(miniservers.Select(m => new
            {
                serial = m.Serial, host = m.Host, user = m.User, password = m.Password,
            })),
        };

    /// <summary>What the user is told when a Miniserver probe fails, by upstream status.</summary>
    public static string DescribeProbeError(Exception? error) => error switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden } =>
            "The Miniserver rejected the sign-in. Re-check the host/username/password and try again.",
        OperationCanceledException => "The Miniserver did not answer in time. Check the address and try again.",
        HttpRequestException ex => ex.Message,
        _ => "Adding the Miniserver failed unexpectedly. Check the loxone worker's log.",
    };

    /// <summary>The line shown on the application card, derived from the stored Miniserver list.</summary>
    public static string DescribeMiniservers(IReadOnlyList<LoxoneMiniserver> miniservers) =>
        miniservers.Count == 0
            ? "No Miniserver added yet - use Add Miniserver"
            : $"{miniservers.Count} Miniserver{(miniservers.Count == 1 ? "" : "s")}: {string.Join(", ", miniservers.Select(m => m.Host))}";

    // Status detail and the manifest's "remove" choices both follow the stored Miniserver list.
    private void RefreshPresentation(Dictionary<string, string> settings)
    {
        var miniservers = ParseManifest(settings);
        SetStatusDetail(DescribeMiniservers(miniservers));

        var announced = string.Join("|", miniservers.Select(m => $"{m.Serial}@{m.Host}"));
        if (announced == _announcedMiniservers) return;
        _announcedMiniservers = announced;
        AnnounceManifest();
    }

    protected override void OnPluginRegistered(bool enabled,
        Dictionary<string, string> settings, List<RegisterDeviceForPolling> registrations)
    {
        RefreshPresentation(settings);
        SyncChildren(enabled, settings);
        PublishStatus(enabled ? "running" : "stopped", _children.Count);
        ReannounceIfAllChildrenOffline();
    }

    protected override void OnConfigChanged(bool enabled, Dictionary<string, string> settings)
    {
        RefreshPresentation(settings);
        SyncChildren(enabled, settings);
        PublishStatus(enabled ? "running" : "stopped", _children.Count);
        ReannounceIfAllChildrenOffline();
    }

    // Child transport reporting is edge-triggered, so children that are already Offline will never
    // re-send LoxoneTransportChanged. Without this, any config save (or a re-sent PluginRegistered)
    // while the broker is down wedges the plugin at "running" until a child actually reconnects.
    private void ReannounceIfAllChildrenOffline()
    {
        if (_children.Count > 0 && _offlineChildren.Count == _children.Count)
            ReportPluginUnhealthy($"MQTT broker unreachable ({string.Join(", ", _offlineChildren)})");
    }

    // A device registration arrived (bulk on plugin (re)register, or a single freshly-accepted
    // device). The owning child may have already run discovery before this id was known — retained
    // MQTT structure races the cluster registration round-trip — and tagged the control with an
    // ephemeral id, sending its state to a nonexistent twin. Push the resolved id so the child
    // re-tags the control and flushes its last state. NativeId is "<serial>/<uuid>".
    protected override void OnDeviceRegistered(Guid deviceId, string nativeId,
        RegisterDeviceForPolling registration)
    {
        var parts = nativeId.Split('/', 2);
        if (parts.Length == 2 && _children.TryGetValue(parts[0], out var child))
            child.Tell(new ResolveControlId(parts[1], deviceId));
    }

    // Spawn a child per configured Miniserver; stop children whose Miniserver was removed.
    private void SyncChildren(bool enabled, Dictionary<string, string> settings)
    {
        var wanted = enabled
            ? ParseManifest(settings).ToDictionary(m => m.Serial)
            : new Dictionary<string, LoxoneMiniserver>();

        foreach (var (serial, child) in _children.ToList())
        {
            if (!wanted.ContainsKey(serial))
            {
                Context.Stop(child);
                _children.Remove(serial);
                // A removed Miniserver must not keep the aggregate stuck at "all offline".
                _offlineChildren.Remove(serial);
            }
        }

        foreach (var (serial, ms) in wanted)
        {
            if (_children.ContainsKey(serial)) continue;
            var child = Context.ActorOf(
                LoxoneMiniserverActor.Props(ms, _brokerHost, _brokerPort, _baseTopic),
                $"loxone-ms-{serial}");
            _children[serial] = child;
        }
    }

    public static List<LoxoneMiniserver> ParseManifest(IReadOnlyDictionary<string, string> settings)
    {
        var result = new List<LoxoneMiniserver>();
        if (!settings.TryGetValue("miniservers", out var json) || string.IsNullOrWhiteSpace(json))
            return result;
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { return result; }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return result;
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                var serial = Str(e, "serial");
                var host = Str(e, "host");
                if (string.IsNullOrWhiteSpace(serial) || string.IsNullOrWhiteSpace(host)) continue;
                result.Add(new LoxoneMiniserver(serial!, host!, Str(e, "user") ?? "", Str(e, "password") ?? ""));
            }
        }
        return result;

        static string? Str(JsonElement o, string p) =>
            o.TryGetProperty(p, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;
    }
}
