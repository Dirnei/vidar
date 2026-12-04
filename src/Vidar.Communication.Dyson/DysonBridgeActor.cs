using System.Text.Json;
using Akka.Actor;
using Akka.Event;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;

namespace Vidar.Communication.Dyson;

public sealed class DysonBridgeActor : PluginActorBase
{
    protected override string PluginId => "dyson";

    // How this integration presents itself (see PluginManifest). Lists are built with
    // `new List<T> { ... }` on purpose: never a collection expression in a cluster message.
    public static readonly PluginManifest ManifestDefinition = new(
        "Dyson",
        "\U0001F300",
        "Dyson Connected devices via Dyson cloud account. Use Sign in to authenticate and add your fans and purifiers.",
        new List<PluginField>(),
        new List<PluginAction>
        {
            new("sign-in", "Sign in", PluginActionKind.General,
                new List<PluginField>
                {
                    // Dyson's `country` parameter expects an ISO 3166-1 alpha-2 country code, not a
                    // region grouping; an invalid value is rejected with an empty 400. China uses a
                    // separate API host and is intentionally absent.
                    new("region", "Region", PluginFieldType.Select, DefaultValue: "DE", Required: true,
                        Options: new List<PluginFieldOption>
                        {
                            new("DE", "Germany"), new("AT", "Austria"), new("CH", "Switzerland"),
                            new("GB", "United Kingdom"), new("IE", "Ireland"), new("FR", "France"),
                            new("NL", "Netherlands"), new("BE", "Belgium"), new("IT", "Italy"),
                            new("ES", "Spain"), new("SE", "Sweden"), new("NO", "Norway"),
                            new("DK", "Denmark"), new("FI", "Finland"), new("PL", "Poland"),
                            new("US", "United States"), new("CA", "Canada"), new("AU", "Australia"),
                            new("NZ", "New Zealand"), new("JP", "Japan"), new("SG", "Singapore"),
                        }),
                    new("email", "Dyson account email", Placeholder: "you@example.com", Required: true),
                },
                "Dyson will email a one-time code to verify your account."),
            new("verify", "Verify", PluginActionKind.Step,
                new List<PluginField>
                {
                    new("password", "Password", PluginFieldType.Password, Placeholder: "Dyson account password", Required: true),
                    new("otp", "One-time code", Placeholder: "6-digit code from email", Required: true),
                },
                "Enter your Dyson account password and the code from the email."),
        });

    protected override PluginManifest Manifest => ManifestDefinition;

    public static Akka.Actor.Props Props(string brokerHost, int brokerPort, string baseTopic) =>
        Akka.Actor.Props.Create(() => new DysonBridgeActor(brokerHost, brokerPort, baseTopic, null));

    // With the MyDyson cloud client the "sign-in" / "verify" actions work.
    public static Akka.Actor.Props Props(string brokerHost, int brokerPort, string baseTopic, DysonCloudClient cloud) =>
        Akka.Actor.Props.Create(() => new DysonBridgeActor(brokerHost, brokerPort, baseTopic, cloud));

    // Ceiling for one sign-in step; below the host's 20 s action timeout so the user gets this
    // plugin's own message.
    private static readonly TimeSpan SignInTimeout = TimeSpan.FromSeconds(15);

    private readonly DysonCloudClient? _cloud;

    // Outcomes of the two sign-in steps, back on the actor thread.
    private sealed record ChallengeIssued(string Region, string Email, string? ChallengeId, Exception? Error, IActorRef ReplyTo);
    private sealed record VerifyCompleted(string Email, string? Token, IReadOnlyList<DysonDevice>? Devices, Exception? Error, IActorRef ReplyTo);

    private readonly string _brokerHost;
    private readonly int _brokerPort;
    private readonly string _baseTopic;

    // Manifest cache: serial → (credential, display name)
    private readonly Dictionary<string, (DysonDeviceCredential Cred, string Name)> _manifest = new();

    // Live children: serial → actor ref
    private readonly Dictionary<string, IActorRef> _children = new();

    // Deferred-restart state: ActorRef → serial (for Terminated lookup)
    private readonly Dictionary<IActorRef, string> _childSerials = new();
    // Pending restarts waiting for old child to terminate: serial → (new cred, deviceId)
    private readonly Dictionary<string, (DysonDeviceCredential Cred, Guid DeviceId)> _pendingRestarts = new();

    // Whether the MyDyson account has been onboarded (a token is present in settings).
    // Kept as a field so status can be republished from callbacks that have no settings.
    private bool _onboarded;

    public DysonBridgeActor(string brokerHost, int brokerPort, string baseTopic, DysonCloudClient? cloud = null)
    {
        _cloud = cloud;
        _brokerHost = brokerHost;
        _brokerPort = brokerPort;
        _baseTopic = baseTopic;

        Receive<DeviceCommand>(cmd =>
        {
            if (_children.TryGetValue(cmd.NativeId, out var child))
                child.Forward(cmd);
            else
                Log.Warning("No Dyson child actor for NativeId {NativeId}", cmd.NativeId);
        });

        Receive<ChallengeIssued>(HandleChallengeIssued);
        Receive<VerifyCompleted>(HandleVerifyCompleted);

        // Finding 1 fix: spawn the replacement child only AFTER the old one has fully terminated
        Receive<Terminated>(msg =>
        {
            if (!_childSerials.TryGetValue(msg.ActorRef, out var serial))
                return;

            _childSerials.Remove(msg.ActorRef);

            if (_pendingRestarts.TryGetValue(serial, out var pending))
            {
                _pendingRestarts.Remove(serial);
                SpawnChild(serial, pending.Cred, pending.DeviceId);
                Log.Info("Replacement DysonDeviceActor spawned for {Serial} after old child terminated", serial);
            }
            else if (_children.TryGetValue(serial, out var existingRef) && existingRef.Equals(msg.ActorRef))
            {
                _children.Remove(serial);
                Log.Warning("DysonDeviceActor for {Serial} terminated unexpectedly (no pending restart)", serial);
            }
        });
    }

    // ── Sign-in ─────────────────────────────────────────────────────────────

    // Two steps. "sign-in" asks Dyson to email a one-time code and names "verify" as follow-up,
    // carrying region, email and the challenge id through the client. "verify" exchanges password
    // + code for the account token and reads the account's devices. Both run off the actor
    // thread; the reply target travels with the result. Input values are never logged.
    protected override void OnAction(InvokePluginAction action)
    {
        if (action.ActionId is not ("sign-in" or "verify"))
        {
            base.OnAction(action);
            return;
        }

        var region = action.Values.GetValueOrDefault("region", "").Trim();
        var email = action.Values.GetValueOrDefault("email", "").Trim();
        if (region.Length == 0 || email.Length == 0)
        {
            Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "Region and email are required"));
            return;
        }
        if (_cloud is null)
        {
            Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "Sign-in is not available in this worker"));
            return;
        }

        var replyTo = Sender;
        var cloud = _cloud;

        if (action.ActionId == "sign-in")
        {
            Log.Info("Requesting a MyDyson sign-in code");
            BeginAsync(cloud, region, email).PipeTo(Self,
                success: challengeId => new ChallengeIssued(region, email, challengeId, null, replyTo),
                failure: ex => new ChallengeIssued(region, email, null, ex, replyTo));
            return;
        }

        var password = action.Values.GetValueOrDefault("password", "");
        var otp = action.Values.GetValueOrDefault("otp", "").Trim();
        var challengeId = action.Values.GetValueOrDefault("challengeId", "").Trim();
        if (password.Length == 0 || otp.Length == 0)
        {
            Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "Password and one-time code are required"));
            return;
        }
        if (challengeId.Length == 0)
        {
            Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "The sign-in was not started. Start again with Sign in."));
            return;
        }

        Log.Info("Verifying the MyDyson sign-in");
        VerifyAsync(cloud, region, email, password, challengeId, otp).PipeTo(Self,
            success: r => new VerifyCompleted(email, r.Token, r.Devices, null, replyTo),
            failure: ex => new VerifyCompleted(email, null, null, ex, replyTo));
    }

    private static async Task<string> BeginAsync(DysonCloudClient cloud, string region, string email)
    {
        using var cts = new CancellationTokenSource(SignInTimeout);
        return await cloud.BeginLoginAsync(region, email, cts.Token);
    }

    private static async Task<(string Token, IReadOnlyList<DysonDevice> Devices)> VerifyAsync(
        DysonCloudClient cloud, string region, string email, string password, string challengeId, string otp)
    {
        using var cts = new CancellationTokenSource(SignInTimeout);
        var token = await cloud.VerifyLoginAsync(region, email, password, challengeId, otp, cts.Token);
        var devices = await cloud.GetDevicesAsync(token, cts.Token);
        return (token, devices);
    }

    private void HandleChallengeIssued(ChallengeIssued msg)
    {
        if (msg.ChallengeId is null)
        {
            Log.Warning("MyDyson sign-in (begin) failed: {Error}", msg.Error?.GetType().Name);
            msg.ReplyTo.Tell(new PluginActionResult(PluginActionOutcome.Error, DescribeSignInError(msg.Error)));
            return;
        }

        msg.ReplyTo.Tell(new PluginActionResult(PluginActionOutcome.Ok,
            $"Code sent to {msg.Email}",
            Next: new PluginActionNext("verify", new Dictionary<string, string>
            {
                ["region"] = msg.Region,
                ["email"] = msg.Email,
                ["challengeId"] = msg.ChallengeId,
            })));
    }

    private void HandleVerifyCompleted(VerifyCompleted msg)
    {
        if (msg.Token is null || msg.Devices is null)
        {
            Log.Warning("MyDyson sign-in (verify) failed: {Error}", msg.Error?.GetType().Name);
            msg.ReplyTo.Tell(new PluginActionResult(PluginActionOutcome.Error, DescribeVerifyError(msg.Error)));
            return;
        }

        // Stored through the host; the result comes back as IntegrationConfigChanged, which is
        // where the manifest is re-read and the devices are announced (OnConfigChanged).
        SaveSettings(BuildAccountSettings(msg.Email, msg.Token, msg.Devices), enabled: true);

        var count = msg.Devices.Count;
        var details = new List<string>();
        foreach (var d in msg.Devices)
            details.Add($"{d.Name} ({d.ProductType})");
        msg.ReplyTo.Tell(new PluginActionResult(PluginActionOutcome.Ok,
            $"Dyson connected. Found {count} Dyson device{(count == 1 ? "" : "s")} - configure {(count == 1 ? "it" : "each")} in Setup to assign it to a room.",
            details));
    }

    /// <summary>
    /// The settings a successful sign-in stores. Keys and value shapes are what the bridge and the
    /// dyson2mqtt sidecar read; do not rename them - existing accounts depend on them.
    /// </summary>
    public static Dictionary<string, string> BuildAccountSettings(
        string email, string token, IReadOnlyList<DysonDevice> devices) =>
        new Dictionary<string, string>
        {
            ["account.token"] = token,
            ["account.email"] = email,
            ["account.manifest"] = JsonSerializer.Serialize(devices.Select(d => new
            {
                serial = d.Serial, productType = d.ProductType, name = d.Name, variant = d.Variant,
            })),
        };

    /// <summary>What the user is told when a sign-in step fails, by upstream status.</summary>
    public static string DescribeSignInError(Exception? error) => error switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } =>
            "Dyson temporarily rate-limited the request. Wait a few minutes and try again.",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden } =>
            "Dyson rejected the sign-in request. Re-check the email/region, or wait a moment and retry.",
        OperationCanceledException => "Dyson cloud is unreachable. Check your network connection and try again.",
        HttpRequestException { StatusCode: null } => "Dyson cloud is unreachable. Check your network connection and try again.",
        HttpRequestException ex => ex.Message,
        _ => "The Dyson sign-in failed unexpectedly. Check the dyson worker's log.",
    };

    /// <summary>As <see cref="DescribeSignInError"/>, but a rejection at this step means a wrong password or code.</summary>
    public static string DescribeVerifyError(Exception? error) => error switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden } =>
            "Wrong password or code. Check your credentials and the email code.",
        _ => DescribeSignInError(error),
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

        PublishRunState();
    }

    protected override void OnConfigChanged(bool enabled, Dictionary<string, string> settings)
    {
        SetStatusDetail(DescribeAccount(enabled, settings));
        if (!enabled)
        {
            PublishStatus("stopped", 0);
            return;
        }

        RefreshManifest(settings);
        DiscoverAll();
        PublishRunState();
    }

    // Called by base after it records the device in _configuredDevices
    protected override void OnDeviceRegistered(Guid deviceId, string nativeId,
        RegisterDeviceForPolling registration)
    {
        // Finding 2 fix: during startup, OnPluginRegistered hasn't run RefreshManifest yet,
        // so _manifest is empty. Return silently — the OnPluginRegistered restoration loop
        // will spawn children for all stored registrations once the manifest is populated.
        if (_manifest.Count == 0)
            return;

        SpawnOrRestartChild(nativeId, deviceId);
        PublishRunState();
    }

    // ── Manifest / discovery helpers ────────────────────────────────────────

    private void RefreshManifest(Dictionary<string, string> settings)
    {
        _onboarded = AccountToken(settings) is not null;
        _manifest.Clear();
        foreach (var (cred, name) in ParseManifestInternal(settings))
            _manifest[cred.Serial] = (cred, name);
    }

    // Without an account token nothing can work - dyson2mqtt sits idle waiting for
    // onboarding - so report "unconfigured" instead of "running". The frontend already
    // renders that status and the accompanying message on the applications page.
    private void PublishRunState()
    {
        if (_onboarded)
            PublishStatus("running", _children.Count);
        else
            PublishStatus("unconfigured", 0, "Not onboarded - sign in to MyDyson");
    }

    private void DiscoverAll()
    {
        foreach (var (serial, (cred, name)) in _manifest)
        {
            var deviceId = GetDeviceId(serial) ?? Guid.NewGuid();
            var capabilities = BuildCapabilities(cred.ProductType);

            Discover(deviceId, serial, capabilities, new Dictionary<string, string>
            {
                ["serial"] = serial,
                ["productType"] = cred.ProductType,
                ["name"] = name,
            }, DysonModelRegistry.DeviceClass);

            Log.Info("Discovered Dyson device {Serial} ({ProductType})", serial, cred.ProductType);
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

        // Finding 1 fix: if an existing child is running, watch it and stop it, then store the
        // new credential in _pendingRestarts. The Receive<Terminated> handler spawns the
        // replacement only after the old actor's name slot is fully released.
        if (_children.TryGetValue(serial, out var existing))
        {
            _pendingRestarts[serial] = (cred, deviceId);
            _children.Remove(serial);
            Context.Watch(existing);
            Context.Stop(existing);
            Log.Info("Stopping existing DysonDeviceActor for {Serial}; replacement deferred until Terminated", serial);
            return;
        }

        // No existing child — spawn immediately
        SpawnChild(serial, cred, deviceId);
    }

    // Akka actor names must not contain '/' etc.; Dyson serials use letters, digits, dashes — safe
    private void SpawnChild(string serial, DysonDeviceCredential cred, Guid deviceId)
    {
        var childName = $"dyson-device-{serial}";
        var child = Context.ActorOf(DysonDeviceActor.Props(cred, deviceId, _brokerHost, _brokerPort, _baseTopic), childName);
        _children[serial] = child;
        _childSerials[child] = serial;

        Log.Info("Spawned DysonDeviceActor for {Serial}", serial);
    }

    // ── Static helpers (public for unit tests) ──────────────────────────────

    /// <summary>
    /// Parses <c>account.manifest</c> from <paramref name="settings"/>, filters out robots,
    /// and returns one <see cref="DysonDeviceCredential"/> per supported device.
    /// </summary>
    public static List<DysonDeviceCredential> ParseManifest(IReadOnlyDictionary<string, string> settings)
    {
        if (!settings.TryGetValue("account.manifest", out var json) || string.IsNullOrWhiteSpace(json))
            return new();

        using var doc = JsonDocument.Parse(json);
        var result = new List<DysonDeviceCredential>();
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var productType = e.GetProperty("productType").GetString()!;
            if (!DysonModelRegistry.IsSupported(productType)) continue;
            result.Add(new DysonDeviceCredential(e.GetProperty("serial").GetString()!, productType));
        }
        return result;
    }

    public static string? AccountToken(IReadOnlyDictionary<string, string> settings) =>
        settings.TryGetValue("account.token", out var t) && !string.IsNullOrWhiteSpace(t) ? t : null;

    private static List<(DysonDeviceCredential Cred, string Name)> ParseManifestInternal(
        IReadOnlyDictionary<string, string> settings)
    {
        if (!settings.TryGetValue("account.manifest", out var json) || string.IsNullOrWhiteSpace(json))
            return new();

        using var doc = JsonDocument.Parse(json);
        var result = new List<(DysonDeviceCredential, string)>();

        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var productType = e.GetProperty("productType").GetString()!;
            if (!DysonModelRegistry.IsSupported(productType))
                continue;

            var serial = e.GetProperty("serial").GetString()!;
            var name = e.TryGetProperty("name", out var nameProp)
                ? nameProp.GetString() ?? serial
                : serial;

            result.Add((new DysonDeviceCredential(serial, productType), name));
        }

        return result;
    }

    private static List<CapabilityDescriptor> BuildCapabilities(string productType) =>
        DysonModelRegistry.BuildDescriptors(productType);
}
