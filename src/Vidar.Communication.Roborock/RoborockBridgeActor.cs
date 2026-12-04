using System.Text.Json;
using Akka.Actor;
using Akka.Event;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;

namespace Vidar.Communication.Roborock;

public sealed class RoborockBridgeActor : PluginActorBase
{
    protected override string PluginId => "roborock";

    // How this integration presents itself (see PluginManifest). Lists are built with
    // `new List<T> { ... }` on purpose: never a collection expression in a cluster message.
    public static readonly PluginManifest ManifestDefinition = new(
        "Roborock",
        "\U0001F9F9",
        "Roborock vacuums via your Roborock account. Sign in with your password or an emailed code; control runs locally with the cloud used once to pair.",
        new List<PluginField>(),
        new List<PluginAction>
        {
            new("sign-in", "Sign in", PluginActionKind.General,
                new List<PluginField>
                {
                    new("email", "Roborock account email", Placeholder: "you@example.com", Required: true),
                    new("password", "Password", PluginFieldType.Password, Placeholder: "Roborock account password", Required: true),
                },
                "Sign in with your Roborock account password."),
            new("sign-in-code", "Sign in with email code", PluginActionKind.General,
                new List<PluginField>
                {
                    new("email", "Roborock account email", Placeholder: "you@example.com", Required: true),
                },
                "Roborock emails a one-time code to this address; enter it in the next step."),
            new("enter-code", "Enter code", PluginActionKind.Step,
                new List<PluginField>
                {
                    new("code", "One-time code", Placeholder: "Code from email", Required: true),
                },
                "Enter the code Roborock emailed you."),
        });

    protected override PluginManifest Manifest => ManifestDefinition;

    public static Props Props(string brokerHost, int brokerPort, string baseTopic) =>
        Akka.Actor.Props.Create(() => new RoborockBridgeActor(brokerHost, brokerPort, baseTopic, null));

    // With the sign-in client (the roborock2mqtt sidecar's /auth endpoints) the sign-in actions work.
    public static Props Props(string brokerHost, int brokerPort, string baseTopic, IRoborockAuth auth) =>
        Akka.Actor.Props.Create(() => new RoborockBridgeActor(brokerHost, brokerPort, baseTopic, auth));

    // Ceiling for one sign-in round-trip; below the host's 20 s action timeout so the user gets
    // this plugin's own message.
    private static readonly TimeSpan SignInTimeout = TimeSpan.FromSeconds(15);

    private readonly IRoborockAuth? _auth;

    // Outcomes of the sign-in calls, back on the actor thread.
    private sealed record SignInCompleted(string Email, RoborockAuthResult? Result, Exception? Error, IActorRef ReplyTo);
    private sealed record CodeRequested(string Email, Exception? Error, IActorRef ReplyTo);

    private readonly string _brokerHost;
    private readonly int _brokerPort;
    private readonly string _baseTopic;

    private readonly Dictionary<string, (RoborockDeviceCredential Cred, string Name)> _manifest = new();
    private readonly Dictionary<string, IActorRef> _children = new();
    private readonly Dictionary<IActorRef, string> _childDuids = new();
    private readonly Dictionary<string, (RoborockDeviceCredential Cred, Guid DeviceId)> _pendingRestarts = new();

    public RoborockBridgeActor(string brokerHost, int brokerPort, string baseTopic, IRoborockAuth? auth = null)
    {
        _auth = auth;
        _brokerHost = brokerHost;
        _brokerPort = brokerPort;
        _baseTopic = baseTopic;

        Receive<DeviceCommand>(cmd =>
        {
            if (_children.TryGetValue(cmd.NativeId, out var child)) child.Forward(cmd);
            else Log.Warning("No Roborock child actor for NativeId {NativeId}", cmd.NativeId);
        });

        Receive<SignInCompleted>(HandleSignInCompleted);
        Receive<CodeRequested>(HandleCodeRequested);

        Receive<Terminated>(msg =>
        {
            if (!_childDuids.TryGetValue(msg.ActorRef, out var duid)) return;
            _childDuids.Remove(msg.ActorRef);
            if (_pendingRestarts.TryGetValue(duid, out var pending))
            {
                _pendingRestarts.Remove(duid);
                SpawnChild(duid, pending.Cred, pending.DeviceId);
            }
            else if (_children.TryGetValue(duid, out var existing) && existing.Equals(msg.ActorRef))
            {
                _children.Remove(duid);
                Log.Warning("RoborockDeviceActor for {Duid} terminated unexpectedly", duid);
            }
        });
    }

    // ── Sign-in ─────────────────────────────────────────────────────────────

    // Three actions: "sign-in" (email + password), "sign-in-code" (asks Roborock to email a code,
    // then names "enter-code" as follow-up carrying the email) and "enter-code". The calls go to
    // the sidecar off the actor thread; the reply target travels with the result. Input values
    // are never logged.
    protected override void OnAction(InvokePluginAction action)
    {
        if (action.ActionId is not ("sign-in" or "sign-in-code" or "enter-code"))
        {
            base.OnAction(action);
            return;
        }

        var email = action.Values.GetValueOrDefault("email", "").Trim();
        if (email.Length == 0)
        {
            Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "Email is required"));
            return;
        }
        if (_auth is null)
        {
            Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "Sign-in is not available in this worker"));
            return;
        }

        var replyTo = Sender;
        var auth = _auth;

        switch (action.ActionId)
        {
            case "sign-in":
            {
                var password = action.Values.GetValueOrDefault("password", "");
                if (password.Length == 0)
                {
                    Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "Password is required"));
                    return;
                }
                Log.Info("Signing in to Roborock (password)");
                WithTimeout(ct => auth.PasswordLoginAsync(email, password, ct)).PipeTo(Self,
                    success: result => new SignInCompleted(email, result, null, replyTo),
                    failure: ex => new SignInCompleted(email, null, ex, replyTo));
                break;
            }
            case "sign-in-code":
                Log.Info("Requesting a Roborock sign-in code");
                RequestCodeAsync(auth, email).PipeTo(Self,
                    success: () => new CodeRequested(email, null, replyTo),
                    failure: ex => new CodeRequested(email, ex, replyTo));
                break;
            default: // enter-code
            {
                var code = action.Values.GetValueOrDefault("code", "").Trim();
                if (code.Length == 0)
                {
                    Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "Code is required"));
                    return;
                }
                Log.Info("Signing in to Roborock (email code)");
                WithTimeout(ct => auth.CodeLoginAsync(email, code, ct)).PipeTo(Self,
                    success: result => new SignInCompleted(email, result, null, replyTo),
                    failure: ex => new SignInCompleted(email, null, ex, replyTo));
                break;
            }
        }
    }

    private static async Task<RoborockAuthResult> WithTimeout(Func<CancellationToken, Task<RoborockAuthResult>> call)
    {
        using var cts = new CancellationTokenSource(SignInTimeout);
        return await call(cts.Token);
    }

    private static async Task RequestCodeAsync(IRoborockAuth auth, string email)
    {
        using var cts = new CancellationTokenSource(SignInTimeout);
        await auth.RequestCodeAsync(email, cts.Token);
    }

    private void HandleCodeRequested(CodeRequested msg)
    {
        if (msg.Error is not null)
        {
            Log.Warning("Roborock code request failed: {Error}", msg.Error.GetType().Name);
            msg.ReplyTo.Tell(new PluginActionResult(PluginActionOutcome.Error, DescribeSignInError(msg.Error)));
            return;
        }

        msg.ReplyTo.Tell(new PluginActionResult(PluginActionOutcome.Ok,
            $"Code sent to {msg.Email}",
            Next: new PluginActionNext("enter-code", new Dictionary<string, string> { ["email"] = msg.Email })));
    }

    private void HandleSignInCompleted(SignInCompleted msg)
    {
        if (msg.Result is null)
        {
            Log.Warning("Roborock sign-in failed: {Error}", msg.Error?.GetType().Name);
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
            $"Roborock connected. Found {count} device{(count == 1 ? "" : "s")} - configure {(count == 1 ? "it" : "each")} in Setup to assign it to a room.",
            details));
    }

    /// <summary>
    /// The settings a successful sign-in stores. Keys and value shapes are what the bridge and the
    /// roborock2mqtt sidecar read; do not rename them - existing accounts depend on them.
    /// </summary>
    public static Dictionary<string, string> BuildAccountSettings(string email, RoborockAuthResult result) =>
        new Dictionary<string, string>
        {
            ["account.email"] = email,
            ["account.userData"] = result.UserDataJson,
            ["account.manifest"] = JsonSerializer.Serialize(result.Devices.Select(d => new
            {
                duid = d.Duid, name = d.Name, model = d.Model, localKey = d.LocalKey, ip = d.Ip,
            })),
        };

    /// <summary>What the user is told when a sign-in call fails, by upstream status.</summary>
    public static string DescribeSignInError(Exception? error) => error switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } =>
            "Roborock temporarily rate-limited the request. Wait a few minutes and try again.",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden } =>
            "Roborock rejected the sign-in. Re-check the email/password (or code) and try again.",
        OperationCanceledException => "Roborock did not answer in time. Try again in a moment.",
        HttpRequestException ex => ex.Message,
        _ => "The Roborock sign-in failed unexpectedly. Check the roborock worker's log.",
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

    protected override void OnPluginRegistered(bool enabled, Dictionary<string, string> settings,
        List<RegisterDeviceForPolling> registrations)
    {
        SetStatusDetail(DescribeAccount(enabled, settings));
        RefreshManifest(settings);
        foreach (var reg in registrations) SpawnOrRestartChild(reg.NativeId, reg.DeviceId);
        if (enabled) DiscoverAll();
        PublishStatus("running", _children.Count);
    }

    protected override void OnConfigChanged(bool enabled, Dictionary<string, string> settings)
    {
        SetStatusDetail(DescribeAccount(enabled, settings));
        if (!enabled) { PublishStatus("stopped", 0); return; }
        RefreshManifest(settings);
        DiscoverAll();
        PublishStatus("running", _children.Count);
    }

    protected override void OnDeviceRegistered(Guid deviceId, string nativeId,
        RegisterDeviceForPolling registration)
    {
        if (_manifest.Count == 0) return;
        SpawnOrRestartChild(nativeId, deviceId);
        PublishStatus("running", _children.Count);
    }

    private void RefreshManifest(Dictionary<string, string> settings)
    {
        _manifest.Clear();
        foreach (var (cred, name) in ParseManifest(settings)) _manifest[cred.Duid] = (cred, name);
    }

    private void DiscoverAll()
    {
        foreach (var (duid, (cred, name)) in _manifest)
        {
            var deviceId = GetDeviceId(duid) ?? Guid.NewGuid();
            Discover(deviceId, duid, RoborockModelRegistry.Capabilities(cred.Model).ToList(),
                new Dictionary<string, string>
                {
                    ["duid"] = duid, ["model"] = cred.Model, ["name"] = name,
                }, RoborockModelRegistry.DeviceClass);
            Log.Info("Discovered Roborock device {Duid} ({Model})", duid, cred.Model);
        }
    }

    private void SpawnOrRestartChild(string duid, Guid deviceId)
    {
        if (!_manifest.TryGetValue(duid, out var entry))
        {
            Log.Warning("RegisterDeviceForPolling for unknown duid {Duid}", duid);
            return;
        }
        var cred = entry.Cred;
        if (_pendingRestarts.ContainsKey(duid)) { _pendingRestarts[duid] = (cred, deviceId); return; }
        if (_children.TryGetValue(duid, out var existing))
        {
            _pendingRestarts[duid] = (cred, deviceId);
            _children.Remove(duid);
            Context.Watch(existing);
            Context.Stop(existing);
            return;
        }
        SpawnChild(duid, cred, deviceId);
    }

    private void SpawnChild(string duid, RoborockDeviceCredential cred, Guid deviceId)
    {
        var child = Context.ActorOf(
            RoborockDeviceActor.Props(cred, deviceId, _brokerHost, _brokerPort, _baseTopic),
            $"roborock-device-{duid}");
        _children[duid] = child;
        _childDuids[child] = duid;
        Log.Info("Spawned RoborockDeviceActor for {Duid}", duid);
    }

    // ── Static helpers (public for tests) ───────────────────────────────────
    public static List<(RoborockDeviceCredential Cred, string Name)> ParseManifest(
        IReadOnlyDictionary<string, string> settings)
    {
        if (!settings.TryGetValue("account.manifest", out var json) || string.IsNullOrWhiteSpace(json))
            return new();
        using var doc = JsonDocument.Parse(json);
        var result = new List<(RoborockDeviceCredential, string)>();
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var model = e.GetProperty("model").GetString() ?? "";
            if (!RoborockModelRegistry.IsSupported(model)) continue;
            var duid = e.GetProperty("duid").GetString()!;
            var name = e.TryGetProperty("name", out var n) ? n.GetString() ?? duid : duid;
            var localKey = e.GetProperty("localKey").GetString() ?? "";
            var ip = e.TryGetProperty("ip", out var ipp) ? ipp.GetString() ?? "" : "";
            result.Add((new RoborockDeviceCredential(duid, model, name, localKey, ip), name));
        }
        return result;
    }

    public static string? AccountUserData(IReadOnlyDictionary<string, string> settings) =>
        settings.TryGetValue("account.userData", out var t) && !string.IsNullOrWhiteSpace(t) ? t : null;
}
