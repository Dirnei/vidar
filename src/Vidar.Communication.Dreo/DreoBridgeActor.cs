using System.Text.Json;
using Akka.Actor;
using Akka.Event;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;

namespace Vidar.Communication.Dreo;

public sealed class DreoBridgeActor : PluginActorBase
{
    protected override string PluginId => "dreo";

    // How this integration presents itself (see PluginManifest). Lists are built with
    // `new List<T> { ... }` on purpose: never a collection expression in a cluster message.
    public static readonly PluginManifest ManifestDefinition = new(
        "Dreo",
        "\U0001F4A8",
        "Dreo smart ceiling fans via your Dreo account. Use Sign in to connect your account.",
        new List<PluginField>(),
        new List<PluginAction>
        {
            new("sign-in", "Sign in", PluginActionKind.General,
                new List<PluginField>
                {
                    new("email", "Dreo account email", Placeholder: "you@example.com", Required: true),
                    new("password", "Password", PluginFieldType.Password, Placeholder: "Dreo account password", Required: true),
                },
                "Sign in with your Dreo account. Your fans then appear in Setup."),
        });

    protected override PluginManifest Manifest => ManifestDefinition;

    public static Akka.Actor.Props Props(string brokerHost, int brokerPort, string baseTopic) =>
        Akka.Actor.Props.Create(() => new DreoBridgeActor(brokerHost, brokerPort, baseTopic, null));

    // With the sign-in client (the dreo2mqtt sidecar's /auth endpoint) the "sign-in" action works.
    public static Akka.Actor.Props Props(string brokerHost, int brokerPort, string baseTopic, IDreoAuth auth) =>
        Akka.Actor.Props.Create(() => new DreoBridgeActor(brokerHost, brokerPort, baseTopic, auth));

    // Ceiling for one sign-in round-trip; below the host's 20 s action timeout so the user gets
    // this plugin's own message.
    private static readonly TimeSpan SignInTimeout = TimeSpan.FromSeconds(15);

    private readonly IDreoAuth? _auth;

    // Outcome of a sign-in, back on the actor thread. Result is null when it failed.
    private sealed record SignInCompleted(string Email, DreoAuthResult? Result, Exception? Error, IActorRef ReplyTo);

    private readonly string _brokerHost;
    private readonly int _brokerPort;
    private readonly string _baseTopic;

    // Manifest cache: serial → (credential, display name)
    private readonly Dictionary<string, (DreoDeviceCredential Cred, string Name)> _manifest = new();

    // Live children: serial → actor ref
    private readonly Dictionary<string, IActorRef> _children = new();

    // Deferred-restart state: ActorRef → serial (for Terminated lookup)
    private readonly Dictionary<IActorRef, string> _childSerials = new();
    // Pending restarts waiting for old child to terminate: serial → (new cred, deviceId)
    private readonly Dictionary<string, (DreoDeviceCredential Cred, Guid DeviceId)> _pendingRestarts = new();

    // Serials of currently-spawned children whose own broker connection is down (see
    // DreoDeviceTransportChanged). No periodic republish cadence exists to watchdog against —
    // dreo2mqtt only pushes on change, so device-data freshness isn't a meaningful signal here;
    // "can this plugin reach the broker at all" is, which is what this aggregates.
    private readonly HashSet<string> _offlineChildren = new();

    public DreoBridgeActor(string brokerHost, int brokerPort, string baseTopic, IDreoAuth? auth = null)
    {
        _auth = auth;
        _brokerHost = brokerHost;
        _brokerPort = brokerPort;
        _baseTopic = baseTopic;

        Receive<DeviceCommand>(cmd =>
        {
            if (_children.TryGetValue(cmd.NativeId, out var child))
                child.Forward(cmd);
            else
                Log.Warning("No Dreo child actor for NativeId {NativeId}", cmd.NativeId);
        });

        // A child reports its own MQTT broker connectivity; aggregate into plugin health.
        // Edge-triggered: unhealthy only once ALL currently-spawned children have lost the
        // broker (a single flaky device shouldn't flag the whole account down), healthy again
        // as soon as any one of them reconnects.
        Receive<DreoDeviceTransportChanged>(msg =>
        {
            if (!IsEnabled) return; // don't override an explicit "stopped" with error/running

            if (msg.Transport == DreoTransport.Offline)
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

        Receive<SignInCompleted>(HandleSignInCompleted);

        // Spawn the replacement child only AFTER the old one has fully terminated.
        Receive<Terminated>(msg =>
        {
            if (!_childSerials.TryGetValue(msg.ActorRef, out var serial))
                return;

            _childSerials.Remove(msg.ActorRef);
            // The old actor is gone; a replacement (if any) reports its own fresh transport
            // status once it connects. Don't let a stale offline flag linger forever.
            _offlineChildren.Remove(serial);

            if (_pendingRestarts.TryGetValue(serial, out var pending))
            {
                _pendingRestarts.Remove(serial);
                SpawnChild(serial, pending.Cred, pending.DeviceId);
                Log.Info("Replacement DreoDeviceActor spawned for {Serial} after old child terminated", serial);
            }
            else if (_children.TryGetValue(serial, out var existingRef) && existingRef.Equals(msg.ActorRef))
            {
                _children.Remove(serial);
                Log.Warning("DreoDeviceActor for {Serial} terminated unexpectedly (no pending restart)", serial);
            }
        });
    }

    // ── Sign-in ─────────────────────────────────────────────────────────────

    // "sign-in": exchange email + password for a token through the sidecar, off the actor thread.
    // The reply target travels with the result. Input values are never logged.
    protected override void OnAction(InvokePluginAction action)
    {
        if (action.ActionId != "sign-in")
        {
            base.OnAction(action);
            return;
        }

        var email = action.Values.GetValueOrDefault("email", "").Trim();
        var password = action.Values.GetValueOrDefault("password", "");
        if (email.Length == 0 || password.Length == 0)
        {
            Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "Email and password are required"));
            return;
        }
        if (_auth is null)
        {
            Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "Sign-in is not available in this worker"));
            return;
        }

        var replyTo = Sender;
        var auth = _auth;
        Log.Info("Signing in to Dreo");
        SignInAsync(auth, email, password).PipeTo(Self,
            success: result => new SignInCompleted(email, result, null, replyTo),
            failure: ex => new SignInCompleted(email, null, ex, replyTo));
    }

    private static async Task<DreoAuthResult> SignInAsync(IDreoAuth auth, string email, string password)
    {
        using var cts = new CancellationTokenSource(SignInTimeout);
        return await auth.PasswordLoginAsync(email, password, cts.Token);
    }

    private void HandleSignInCompleted(SignInCompleted msg)
    {
        if (msg.Result is null)
        {
            Log.Warning("Dreo sign-in failed: {Error}", msg.Error?.GetType().Name);
            msg.ReplyTo.Tell(new PluginActionResult(PluginActionOutcome.Error, DescribeSignInError(msg.Error)));
            return;
        }

        // Stored through the host; the result comes back as IntegrationConfigChanged, which is
        // where the manifest is re-read and the devices are announced (OnConfigChanged).
        SaveSettings(BuildAccountSettings(msg.Email, msg.Result), enabled: true);

        var count = msg.Result.Devices.Count;
        var details = new List<string>();
        foreach (var d in msg.Result.Devices)
            details.Add(string.IsNullOrWhiteSpace(d.Model) ? d.Name : $"{d.Name} ({d.Model})");
        msg.ReplyTo.Tell(new PluginActionResult(PluginActionOutcome.Ok,
            $"Dreo connected. Found {count} device{(count == 1 ? "" : "s")} - configure {(count == 1 ? "it" : "each")} in Setup to assign it to a room.",
            details));
    }

    /// <summary>
    /// The settings a successful sign-in stores. Keys and value shapes are what the bridge and the
    /// dreo2mqtt sidecar read; do not rename them - existing accounts depend on them.
    /// </summary>
    public static Dictionary<string, string> BuildAccountSettings(string email, DreoAuthResult result) =>
        new Dictionary<string, string>
        {
            ["account.email"] = email,
            ["account.token"] = result.TokenJson,
            ["account.region"] = result.Region,
            ["account.manifest"] = JsonSerializer.Serialize(result.Devices.Select(d => new
            {
                serial = d.Serial, model = d.Model, name = d.Name,
            })),
        };

    /// <summary>What the user is told when a sign-in fails, by upstream status.</summary>
    public static string DescribeSignInError(Exception? error) => error switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } =>
            "Dreo temporarily rate-limited the request. Wait a few minutes and try again.",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden } =>
            "Dreo rejected the sign-in. Re-check the email/password and try again.",
        OperationCanceledException => "Dreo did not answer in time. Try again in a moment.",
        HttpRequestException ex => ex.Message,
        _ => "The Dreo sign-in failed unexpectedly. Check the dreo worker's log.",
    };

    /// <summary>The line shown on the application card, derived from the stored account.</summary>
    public static string DescribeAccount(bool enabled, IReadOnlyDictionary<string, string> settings)
    {
        if (!enabled || !settings.TryGetValue("account.email", out var email) || string.IsNullOrWhiteSpace(email))
            return "Account not connected - use Sign in";
        var count = 0;
        if (settings.TryGetValue("account.manifest", out var m) && !string.IsNullOrWhiteSpace(m))
            try { using var doc = JsonDocument.Parse(m); count = doc.RootElement.GetArrayLength(); } catch { }
        return $"Connected as {email} \u00B7 {count} device{(count == 1 ? "" : "s")}";
    }

    // ── PluginActorBase overrides ───────────────────────────────────────────

    protected override void OnPluginRegistered(bool enabled, Dictionary<string, string> settings,
        List<RegisterDeviceForPolling> registrations)
    {
        SetStatusDetail(DescribeAccount(enabled, settings));
        RefreshManifest(settings);

        // Restore accepted devices that were persisted before this actor started
        foreach (var reg in registrations)
            SpawnOrRestartChild(reg.NativeId, reg.DeviceId);

        if (enabled)
            DiscoverAll();

        PublishStatus("running", _children.Count);
        ReannounceIfAllChildrenOffline();
    }

    protected override void OnConfigChanged(bool enabled, Dictionary<string, string> settings)
    {
        SetStatusDetail(DescribeAccount(enabled, settings));
        if (!enabled)
        {
            // Children are about to stop reporting; a stale offline set must not survive a
            // disable/enable cycle and wedge the plugin at error.
            _offlineChildren.Clear();
            PublishStatus("stopped", 0);
            return;
        }

        RefreshManifest(settings);
        DiscoverAll();
        PublishStatus("running", _children.Count);
        ReannounceIfAllChildrenOffline();
    }

    // Child transport reporting is edge-triggered, so children that are already Offline will never
    // re-send DreoDeviceTransportChanged. Without this, any config save (or a re-sent
    // PluginRegistered) while the broker is down wedges the plugin at "running" until a child
    // actually reconnects.
    private void ReannounceIfAllChildrenOffline()
    {
        if (_children.Count > 0 && _offlineChildren.Count == _children.Count)
            ReportPluginUnhealthy($"MQTT broker unreachable ({string.Join(", ", _offlineChildren)})");
    }

    // Called by base after it records the device in _configuredDevices
    protected override void OnDeviceRegistered(Guid deviceId, string nativeId,
        RegisterDeviceForPolling registration)
    {
        // During startup, OnPluginRegistered hasn't run RefreshManifest yet, so _manifest is
        // empty. Return silently — the OnPluginRegistered restoration loop will spawn children
        // for all stored registrations once the manifest is populated.
        if (_manifest.Count == 0)
            return;

        SpawnOrRestartChild(nativeId, deviceId);
        PublishStatus("running", _children.Count);
    }

    // ── Manifest / discovery helpers ────────────────────────────────────────

    private void RefreshManifest(Dictionary<string, string> settings)
    {
        _manifest.Clear();
        foreach (var (cred, name) in ParseManifest(settings))
            _manifest[cred.Serial] = (cred, name);
    }

    private void DiscoverAll()
    {
        foreach (var (serial, (cred, name)) in _manifest)
        {
            var deviceId = GetDeviceId(serial) ?? Guid.NewGuid();
            var capabilities = BuildCapabilities(cred.Model);

            Discover(deviceId, serial, capabilities, new Dictionary<string, string>
            {
                ["serial"] = serial,
                ["model"] = cred.Model,
                ["name"] = name,
            }, DreoModelRegistry.DeviceClass);

            Log.Info("Discovered Dreo device {Serial} ({Model})", serial, cred.Model);
        }
    }

    private void SpawnOrRestartChild(string serial, Guid deviceId)
    {
        if (!_manifest.TryGetValue(serial, out var entry))
        {
            Log.Warning("RegisterDeviceForPolling for unknown serial {Serial} — no manifest entry", serial);
            return;
        }

        var cred = entry.Cred;

        // A restart is already in flight for this serial (old child still terminating).
        // Update the pending credential; the Terminated handler will spawn the replacement.
        if (_pendingRestarts.ContainsKey(serial))
        {
            _pendingRestarts[serial] = (cred, deviceId);
            return;
        }

        // If an existing child is running, watch it and stop it, then store the new credential
        // in _pendingRestarts. The Receive<Terminated> handler spawns the replacement only
        // after the old actor's name slot is fully released.
        if (_children.TryGetValue(serial, out var existing))
        {
            _pendingRestarts[serial] = (cred, deviceId);
            _children.Remove(serial);
            Context.Watch(existing);
            Context.Stop(existing);
            Log.Info("Stopping existing DreoDeviceActor for {Serial}; replacement deferred until Terminated", serial);
            return;
        }

        // No existing child — spawn immediately
        SpawnChild(serial, cred, deviceId);
    }

    // Akka actor names must not contain '/' etc.; Dreo serials use letters/digits — safe
    private void SpawnChild(string serial, DreoDeviceCredential cred, Guid deviceId)
    {
        var childName = $"dreo-device-{serial}";
        var child = Context.ActorOf(DreoDeviceActor.Props(cred, deviceId, _brokerHost, _brokerPort, _baseTopic), childName);
        _children[serial] = child;
        _childSerials[child] = serial;

        Log.Info("Spawned DreoDeviceActor for {Serial}", serial);
    }

    // ── Static helpers (public for unit tests) ──────────────────────────────

    /// <summary>
    /// Parses <c>account.manifest</c> into (credential, display name) pairs.
    /// Malformed entries (missing serial) are skipped rather than throwing.
    /// </summary>
    public static List<(DreoDeviceCredential Cred, string Name)> ParseManifest(
        IReadOnlyDictionary<string, string> settings)
    {
        var result = new List<(DreoDeviceCredential, string)>();
        if (!settings.TryGetValue("account.manifest", out var json) || string.IsNullOrWhiteSpace(json))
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
                if (!e.TryGetProperty("serial", out var serialEl) || serialEl.ValueKind != JsonValueKind.String)
                    continue;
                var serial = serialEl.GetString();
                if (string.IsNullOrWhiteSpace(serial)) continue;

                var model = e.TryGetProperty("model", out var mEl) && mEl.ValueKind == JsonValueKind.String
                    ? mEl.GetString() ?? "" : "";
                var name = e.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String
                    ? nEl.GetString() ?? serial : serial;

                result.Add((new DreoDeviceCredential(serial, model), name));
            }
        }
        return result;
    }

    private static List<CapabilityDescriptor> BuildCapabilities(string model) =>
        DreoModelRegistry.BuildDescriptors(model);
}
