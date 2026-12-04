using Akka.Actor;
using Akka.Event;
using MQTTnet;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;

namespace Vidar.Communication.Bambu;

// Local, add-by-IP integration modelled on ShellyBridgeActor (NOT a cloud-account manifest like
// Dyson). A printer is probed by IP + access code, its serial is read off the local MQTT stream,
// and it enters the standard discovered-devices pipeline. On accept, the per-device settings
// (host, accessCode) arrive via RegisterDeviceForPolling.Settings and one child actor is spawned.
public sealed class BambuBridgeActor : PluginActorBase
{
    protected override string PluginId => "bambu";

    // How this integration presents itself (see PluginManifest). Lists are built with
    // `new List<T> { ... }` on purpose: never a collection expression in a cluster message.
    public static readonly PluginManifest ManifestDefinition = new(
        "Bambu Lab",
        "\U0001F5A8\uFE0F",
        "Bambu Lab 3D printers over local MQTT (LAN Mode). Add a printer by IP + access code on the Setup page.",
        new List<PluginField>(),
        new List<PluginAction>
        {
            new("add-device", "Add Bambu Printer by IP", PluginActionKind.AddDevice,
                new List<PluginField>
                {
                    new("host", "Printer IP", Placeholder: "Printer IP (e.g. 192.168.1.50)", Required: true),
                    new("accessCode", "Access code", Placeholder: "Access code (from printer LAN screen)", Secret: true, Required: true),
                }),
        },
        DeviceSettings: new List<PluginField>
        {
            new("host", "Host / IP", Placeholder: "192.168.1.50",
                Help: "The printer's network address. Change it when the printer got a new IP."),
        });

    // The device card this plugin delivers itself (ui/card.tsx, built to ui/dist/card.js and
    // embedded as `ui.card.js`). It applies to all of this integration's devices — every printer —
    // and presents every capability. Declared only when the module is embedded: a worker built
    // without its UI announces no card and its devices get the platform's own controls.
    public static readonly PluginUiCard UiCard = new("card.js");

    protected override PluginManifest Manifest => ManifestDefinition with { Ui = EmbeddedUi(UiCard) };

    public static Akka.Actor.Props Props() => Akka.Actor.Props.Create(() => new BambuBridgeActor());

    // Test seam: lets a test stand in for the real MQTT probe.
    public static Akka.Actor.Props Props(Func<string, string, Task<ProbeResult>> probe) =>
        Akka.Actor.Props.Create(() => new BambuBridgeActor(probe));

    private readonly Dictionary<string, IActorRef> _children = new();    // serial -> child
    private readonly Dictionary<IActorRef, string> _childSerials = new();
    private readonly Dictionary<string, (BambuConfig Cfg, Guid DeviceId)> _pending = new();

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(15);

    // Hard ceiling for a whole probe (connect + waiting for the first report). It stays below the
    // host's 20 s action timeout so the user gets the probe's own error instead of a generic
    // "integration did not answer".
    private static readonly TimeSpan ProbeDeadline = TimeSpan.FromSeconds(18);

    // ReplyTo is whoever invoked the add-device action; it travels with the probe result so the
    // answer is sent once the probe has actually finished.
    public sealed record ProbeResult(
        string Host, string AccessCode, string? Serial, string? Model, string? ReportJson, string? Error,
        IActorRef? ReplyTo = null);

    private readonly Func<string, string, Task<ProbeResult>> _probe;

    public BambuBridgeActor() : this(ProbeAsync) { }

    public BambuBridgeActor(Func<string, string, Task<ProbeResult>> probe)
    {
        _probe = probe;

        Receive<DeviceCommand>(cmd =>
        {
            if (_children.TryGetValue(cmd.NativeId, out var child)) child.Forward(cmd);
            else Log.Warning("No Bambu child for {NativeId}", cmd.NativeId);
        });

        Receive<ProbeResult>(r =>
        {
            if (r.Serial is null || r.ReportJson is null)
            {
                var error = r.Error ?? "no report";
                Log.Warning("Bambu add-device probe failed: {Error}", error);
                r.ReplyTo?.Tell(new PluginActionResult(PluginActionOutcome.Error,
                    $"Could not add the printer at {r.Host}: {error}"));
                return;
            }

            var deviceId = GetDeviceId(r.Serial) ?? Guid.NewGuid();
            var name = string.IsNullOrEmpty(r.Model) ? r.Serial : $"{r.Model} ({r.Serial})";
            Discover(deviceId, r.Serial, BambuStateMapper.BuildCapabilities(r.ReportJson), new Dictionary<string, string>
            {
                ["serial"] = r.Serial,
                ["host"] = r.Host,
                ["accessCode"] = r.AccessCode,
                ["model"] = r.Model ?? "",
                ["name"] = name,
            }, BambuStateMapper.DeviceClass);
            Log.Info("Discovered Bambu printer {Serial}", r.Serial);
            r.ReplyTo?.Tell(new PluginActionResult(PluginActionOutcome.Ok, $"Printer {name} found at {r.Host}"));
        });

        Receive<Terminated>(t =>
        {
            if (!_childSerials.TryGetValue(t.ActorRef, out var serial)) return;
            _childSerials.Remove(t.ActorRef);
            if (_pending.TryGetValue(serial, out var p)) { _pending.Remove(serial); SpawnChild(serial, p.Cfg, p.DeviceId); }
            else if (_children.TryGetValue(serial, out var cur) && cur.Equals(t.ActorRef)) _children.Remove(serial);
        });
    }

    // ── PluginActorBase overrides ───────────────────────────────────────────

    // "add-device": probe the printer off the actor thread and answer the asker when the probe
    // completes. Neither input is logged — the access code is a secret.
    protected override void OnAction(InvokePluginAction action)
    {
        if (action.ActionId != "add-device")
        {
            base.OnAction(action);
            return;
        }

        var host = action.Values.GetValueOrDefault("host", "").Trim();
        var accessCode = action.Values.GetValueOrDefault("accessCode", "").Trim();
        if (host.Length == 0 || accessCode.Length == 0)
        {
            Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "Printer IP and access code are required"));
            return;
        }

        var replyTo = Sender;
        Log.Info("Probing a Bambu printer (add-device)");
        _probe(host, accessCode).PipeTo(Self,
            success: r => r with { ReplyTo = replyTo },
            failure: ex => new ProbeResult(host, accessCode, null, null, null, ex.Message, replyTo));
    }

    protected override void OnCaptureSnapshot(CaptureSnapshot request)
    {
        if (_children.TryGetValue(request.NativeId, out var child)) child.Forward(request); // preserve ask sender
        else Sender.Tell(new SnapshotResult(null, "Printer is not connected"));
    }

    protected override void OnPluginRegistered(bool enabled, Dictionary<string, string> settings,
        List<RegisterDeviceForPolling> registrations)
    {
        // Children are spawned by OnDeviceRegistered, which the base invokes for each registration.
        PublishStatus("running", _children.Count);
    }

    protected override void OnConfigChanged(bool enabled, Dictionary<string, string> settings)
    {
        // A Bambu "config" is per-device (via discovery), not a plugin-wide broker setting, so there
        // is nothing to re-read here — just report status. Enable/disable is a no-op for now.
        PublishStatus(enabled ? "running" : "stopped", _children.Count);
    }

    protected override void OnDeviceRegistered(Guid deviceId, string nativeId, RegisterDeviceForPolling registration)
    {
        SpawnOrRestart(nativeId, deviceId, ConfigFromRegistration(registration));
        PublishStatus("running", _children.Count);
    }

    // ── Spawn / restart ─────────────────────────────────────────────────────

    private void SpawnOrRestart(string serial, Guid deviceId, BambuConfig cfg)
    {
        if (_pending.ContainsKey(serial)) { _pending[serial] = (cfg, deviceId); return; }
        if (_children.TryGetValue(serial, out var existing))
        {
            _pending[serial] = (cfg, deviceId);
            _children.Remove(serial);
            Context.Watch(existing);
            Context.Stop(existing);
            return;
        }
        SpawnChild(serial, cfg, deviceId);
    }

    private void SpawnChild(string serial, BambuConfig cfg, Guid deviceId)
    {
        var child = Context.ActorOf(BambuDeviceActor.Props(cfg, deviceId), $"bambu-device-{serial}");
        _children[serial] = child;
        _childSerials[child] = serial;
    }

    private static BambuConfig ConfigFromRegistration(RegisterDeviceForPolling reg)
    {
        var s = reg.Settings;
        return new BambuConfig(
            s.GetValueOrDefault("host", ""),
            reg.NativeId, // serial
            s.GetValueOrDefault("accessCode", ""),
            s.GetValueOrDefault("model", ""),
            s.GetValueOrDefault("name", reg.NativeId));
    }

    // ── Probe (static: no actor state) ──────────────────────────────────────

    // Connects to the printer's local MQTT, subscribes to the wildcard report topic, and returns the
    // serial (from the topic "device/{serial}/report") plus the first report payload — without needing
    // to know the serial in advance. Bambu printers publish reports periodically in LAN mode.
    private static async Task<ProbeResult> ProbeAsync(string host, string accessCode)
    {
        var factory = new MqttClientFactory();
        using var client = factory.CreateMqttClient();
        var tcs = new TaskCompletionSource<(string Serial, string Report)>(TaskCreationOptions.RunContinuationsAsynchronously);

        client.ApplicationMessageReceivedAsync += e =>
        {
            var parts = e.ApplicationMessage.Topic.Split('/');
            if (parts.Length >= 3 && parts[0] == "device" && parts[2] == "report" && parts[1].Length > 0)
                tcs.TrySetResult((parts[1], e.ApplicationMessage.ConvertPayloadToString() ?? "{}"));
            return Task.CompletedTask;
        };

        using var deadline = new CancellationTokenSource(ProbeDeadline);
        try
        {
            var connect = await client.ConnectAsync(BambuMqttOptions.Build(host, 8883, accessCode), deadline.Token);
            if (connect.ResultCode != MqttClientConnectResultCode.Success)
                return new ProbeResult(host, accessCode, null, null, null, $"connect failed: {connect.ResultCode}");

            await client.SubscribeAsync(new MqttTopicFilterBuilder()
                .WithTopic("device/+/report").WithAtMostOnceQoS().Build(), deadline.Token);

            var done = await Task.WhenAny(tcs.Task, Task.Delay(ProbeTimeout, deadline.Token));
            if (done != tcs.Task)
                return new ProbeResult(host, accessCode, null, null, null,
                    "no report received (is the printer in LAN Mode and the access code correct?)");

            var (serial, report) = await tcs.Task;
            return new ProbeResult(host, accessCode, serial, null, report, null);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            return new ProbeResult(host, accessCode, null, null, null,
                "the printer did not answer in time (check the IP address and that it is powered on)");
        }
        finally
        {
            try { await client.DisconnectAsync(); } catch { /* best effort */ }
        }
    }
}
