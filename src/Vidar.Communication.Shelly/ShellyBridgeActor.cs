using Akka.Actor;
using Akka.Event;
using System.Text.Json;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;

namespace Vidar.Communication.Shelly;

public sealed class ShellyBridgeActor : PluginActorBase
{
    private readonly ShellyHttpClient _httpClient;
    private readonly Dictionary<string, ShellyDevice> _devices = new();

    // Edge-triggered per-device health: NativeIds currently in a reported-unhealthy episode, so
    // recovery reports ReportDeviceHealthy exactly once instead of on every successful poll/command.
    private readonly HashSet<string> _unhealthyDevices = new();

    private sealed class PollTick { public static readonly PollTick Instance = new(); }

    protected override string PluginId => "shelly";

    // How this integration presents itself (see PluginManifest). Lists are built with
    // `new List<T> { ... }` on purpose: never a collection expression in a cluster message.
    public static readonly PluginManifest ManifestDefinition = new(
        "Shelly",
        "\U0001F50C",
        "HTTP-polled Shelly smart home devices. Discovery is manual via IP on the Setup page.",
        new List<PluginField>(),
        new List<PluginAction>
        {
            new("add-device", "Add Shelly Device by IP", PluginActionKind.AddDevice,
                new List<PluginField>
                {
                    new("host", "IP address", Placeholder: "Shelly IP address (e.g. 192.168.1.42)", Required: true),
                }),
        },
        DeviceSettings: new List<PluginField>
        {
            new("host", "Host / IP", Placeholder: "192.168.1.42",
                Help: "The device's network address. Change it when the device got a new IP."),
        });

    protected override PluginManifest Manifest => ManifestDefinition;

    public static Props Props(ShellyHttpClient httpClient) =>
        Akka.Actor.Props.Create(() => new ShellyBridgeActor(httpClient));

    public ShellyBridgeActor(ShellyHttpClient httpClient)
    {
        _httpClient = httpClient;

        Receive<PollTick>(_ => PollAllDevices());
        Receive<PollSucceeded>(HandlePollSucceeded);
        Receive<PollFailed>(HandlePollFailed);

        Receive<ProbeCompleted>(HandleProbeCompleted);

        ReceiveAsync<DeviceCommand>(async cmd =>
        {
            // Match by NativeId (most specific) or fall back to VidarDeviceId
            var device = _devices.TryGetValue(cmd.NativeId, out var byNative)
                ? byNative
                : _devices.Values.FirstOrDefault(d => d.VidarDeviceId == cmd.DeviceId);

            if (device == null)
            {
                Log.Warning("No Shelly device found for DeviceId {DeviceId} / NativeId {NativeId}",
                    cmd.DeviceId, cmd.NativeId);
                return;
            }

            bool requestSent = false;
            try
            {
                Log.Info("Command value type: {Type}, value: {Value}", cmd.Value?.GetType().FullName ?? "null", cmd.Value);
                var numericValue = cmd.Value != null ? CoerceToInt(cmd.Value) : null;
                var boolValue = cmd.Value != null ? CoerceToBool(cmd.Value) : null;
                Log.Info("Coerced: numeric={Numeric}, bool={Bool}", numericValue?.ToString() ?? "null", boolValue?.ToString() ?? "null");

                // A light command arrives as an object of fields ({on}, {brightness}); the scalar
                // forms handled further down are no longer reachable through the API.
                if (cmd.CapabilityKey == "light" && cmd.Value is IReadOnlyDictionary<string, object> lightFields)
                {
                    var on = lightFields.TryGetValue("on", out var onValue) ? CoerceToBool(onValue) : null;
                    var brightness = lightFields.TryGetValue("brightness", out var brValue) ? CoerceToInt(brValue) : null;
                    if (on.HasValue || brightness.HasValue)
                    {
                        requestSent = true;
                        // Dimming alone switches the light on, as the scalar brightness form did.
                        if (device.Generation == 1)
                            await _httpClient.Gen1SetLightAsync(device.Host, 0, on: on ?? true, brightness: brightness);
                        else
                            await _httpClient.SetLightAsync(device.Host, 0, on: on ?? true, brightness: brightness);
                    }
                }
                else if (device.Generation == 1)
                {
                    if (cmd.CapabilityKey == "switch" && boolValue.HasValue)
                    {
                        requestSent = true;
                        await _httpClient.Gen1SetSwitchAsync(device.Host, 0, boolValue.Value);
                    }
                    else if (cmd.CapabilityKey == "light")
                    {
                        if (boolValue.HasValue)
                        {
                            requestSent = true;
                            await _httpClient.Gen1SetLightAsync(device.Host, 0, on: boolValue.Value, brightness: null);
                        }
                        else if (numericValue.HasValue)
                        {
                            requestSent = true;
                            await _httpClient.Gen1SetLightAsync(device.Host, 0, on: true, brightness: numericValue.Value);
                        }
                    }
                    else if (cmd.CapabilityKey == "cover")
                    {
                        if (numericValue.HasValue)
                        {
                            requestSent = true;
                            var result = await _httpClient.Gen1SetCoverPositionAsync(device.Host, numericValue.Value);
                            Log.Info("Gen1 cover response from {Host}: {Response}", device.Host, result);
                        }
                        else if (cmd.Value is string dir)
                        {
                            if (dir == "open") { requestSent = true; await _httpClient.Gen1OpenCoverAsync(device.Host); }
                            else if (dir == "close") { requestSent = true; await _httpClient.Gen1CloseCoverAsync(device.Host); }
                        }
                    }
                }
                else
                {
                    if (cmd.CapabilityKey == "switch" && boolValue.HasValue)
                    {
                        requestSent = true;
                        await _httpClient.SetSwitchAsync(device.Host, 0, boolValue.Value);
                    }
                    else if (cmd.CapabilityKey == "light")
                    {
                        if (boolValue.HasValue)
                        {
                            requestSent = true;
                            await _httpClient.SetLightAsync(device.Host, 0, on: boolValue.Value, brightness: null);
                        }
                        else if (numericValue.HasValue)
                        {
                            requestSent = true;
                            await _httpClient.SetLightAsync(device.Host, 0, on: true, brightness: numericValue.Value);
                        }
                    }
                    else if (cmd.CapabilityKey == "cover" && numericValue.HasValue)
                    {
                        requestSent = true;
                        await _httpClient.SetCoverPositionAsync(device.Host, device.Channel, numericValue.Value);
                    }
                }

                Log.Info("Executed {CapabilityKey} command on {NativeId} (Gen{Gen})", cmd.CapabilityKey, device.NativeId, device.Generation);

                // Only a request that actually reached the device is evidence of reachability -
                // an unmatched capability/value combo above is a no-op and proves nothing.
                if (requestSent && device.VidarDeviceId.HasValue)
                    MarkDeviceHealthy(device.NativeId, device.VidarDeviceId.Value);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to execute command on Shelly device {Host}", device.Host);
                if (requestSent && device.VidarDeviceId.HasValue)
                    MarkDeviceUnhealthy(device.NativeId, device.VidarDeviceId.Value,
                        $"unreachable at {device.Host}: {ex.Message}");
            }
        });
    }

    // "add-device": probe the address the user entered and publish what answers as discovered.
    // The probe (three HTTP requests) runs off the actor thread; the reply target travels with
    // the result so the asker gets a real outcome instead of a canned text. Action input values
    // are not logged.
    protected override void OnAction(InvokePluginAction action)
    {
        if (action.ActionId != "add-device")
        {
            base.OnAction(action);
            return;
        }

        var host = action.Values.GetValueOrDefault("host", "").Trim();
        if (host.Length == 0)
        {
            Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "IP address is required"));
            return;
        }

        var replyTo = Sender;
        ProbeAsync(host).PipeTo(Self,
            success: devices => new ProbeCompleted(host, replyTo, devices, null),
            failure: ex => new ProbeCompleted(host, replyTo, null, ex));
    }

    private async Task<List<ShellyProbeResult>> ProbeAsync(string host)
    {
        var docs = await _httpClient.ProbeAsync(host);
        using var shelly = docs.Shelly;
        using var status = docs.Status;
        using var nameSource = docs.NameSource;
        return ShellyProbe.Map(host, shelly.RootElement, status?.RootElement, nameSource?.RootElement);
    }

    private void HandleProbeCompleted(ProbeCompleted msg)
    {
        if (msg.Devices is null)
        {
            Log.Warning("Shelly add-device probe failed: {Error}", msg.Error?.GetType().Name);
            msg.ReplyTo.Tell(new PluginActionResult(PluginActionOutcome.Error,
                $"Cannot reach device at {msg.Host}. Check the IP address and ensure the device is powered on."));
            return;
        }

        // Devices (or cover channels) that are already configured are left alone. Re-adding one
        // that is merely in the discovered list is harmless: discovery upserts by native id.
        var added = new List<ShellyProbeResult>();
        var configured = new List<ShellyProbeResult>();
        foreach (var device in msg.Devices)
        {
            if (GetDeviceId(device.NativeId) is not null)
            {
                configured.Add(device);
                continue;
            }

            Discover(Guid.NewGuid(), device.NativeId, device.Capabilities, device.Metadata);
            added.Add(device);
            Log.Info("Shelly device discovered: {NativeId} with capabilities [{Caps}]",
                device.NativeId, string.Join(", ", device.Capabilities.Select(c => c.Key)));
        }

        string message;
        if (added.Count == 0)
            message = configured.Count == 1
                ? $"Device {configured[0].NativeId} is already configured."
                : $"All {configured.Count} channels of this device are already configured.";
        else if (msg.Devices.Count == 1)
            message = $"Device found at {msg.Host}";
        else
            message = $"Device found at {msg.Host}: {added.Count} cover channel{(added.Count == 1 ? "" : "s")} added";

        msg.ReplyTo.Tell(new PluginActionResult(PluginActionOutcome.Ok, message));
    }

    // Per-device hook fired by the base for both the startup batch and devices configured at
    // runtime. Without this, a device added after the bridge started never enters _devices,
    // so it is neither polled nor reachable by commands until the process restarts.
    protected override void OnDeviceRegistered(Guid deviceId, string nativeId,
        RegisterDeviceForPolling registration)
    {
        var channel = ParseChannel(registration.NativeId);
        // Address and generation live in the device's stored settings (written at discovery;
        // the address is editable on the device page). A missing generation means Gen2+.
        var host = registration.Settings.GetValueOrDefault("host", "");
        int.TryParse(registration.Settings.GetValueOrDefault("generation", "0"), out var generation);
        _devices[registration.NativeId] = new ShellyDevice
        {
            NativeId = registration.NativeId,
            Host = host,
            Generation = generation,
            Channel = channel,
            Capabilities = registration.Capabilities,
            VidarDeviceId = registration.DeviceId
        };
        Log.Info("Registered Shelly device for polling: {NativeId} at {Host} (Gen{Gen}, cover/channel {Channel})",
            registration.NativeId, host, generation, channel);
    }

    // Multi-channel devices use a "MAC-<channel>" NativeId. Single-channel devices keep the bare
    // MAC (no suffix) and resolve to channel 0. MACs contain no '-', so the suffix is unambiguous.
    private static int ParseChannel(string nativeId)
    {
        var dash = nativeId.LastIndexOf('-');
        if (dash >= 0 && dash < nativeId.Length - 1 &&
            int.TryParse(nativeId.AsSpan(dash + 1), out var channel))
            return channel;
        return 0;
    }

    protected override void OnPluginRegistered(bool enabled, Dictionary<string, string> settings,
        List<RegisterDeviceForPolling> registrations)
    {
        Log.Info("Plugin registered with {Count} devices, enabled={Enabled}", registrations.Count, enabled);
        PublishStatus("running", _devices.Count);
        if (enabled)
            Timers.StartPeriodicTimer("poll", PollTick.Instance, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
    }

    private void PollAllDevices()
    {
        foreach (var device in _devices.Values)
        {
            if (device.VidarDeviceId == null) continue;
            PollDeviceAsync(device).PipeTo(Self, failure: ex => new PollFailed(device.NativeId, ex));
        }

        PublishStatus("running", _devices.Count);
    }

    // Runs off the actor thread (PipeTo): it only performs the HTTP round-trip and COLLECTS the
    // resulting capability values. Everything that mutates actor state - reporting the values,
    // feeding the watchdog, clearing the unhealthy episode - happens in HandlePollSucceeded on the
    // actor thread, so concurrent polls can't race each other or the poll-failure handler.
    private async Task<PollSucceeded> PollDeviceAsync(ShellyDevice device)
    {
        var updates = device.Generation == 1
            ? await PollGen1DeviceAsync(device)
            : await PollGen2DeviceAsync(device);

        return new PollSucceeded(device.NativeId, device.VidarDeviceId!.Value, updates);
    }

    private async Task<List<ShellyCapabilityValue>> PollGen2DeviceAsync(ShellyDevice device)
    {
        var updates = new List<ShellyCapabilityValue>();
        var doc = await _httpClient.GetStatusAsync(device.Host);
        if (doc == null) return updates;

        var root = doc.RootElement;
        var keys = device.Capabilities.Select(c => c.Key).ToHashSet();

        if (keys.Contains("switch") || keys.Contains("power") || keys.Contains("energy"))
        {
            if (root.TryGetProperty("switch:0", out var sw))
                updates.AddRange(ShellyStateMapper.MapSwitchStatus(sw));
            else if (root.TryGetProperty("pm1:0", out var pm))
                updates.AddRange(ShellyStateMapper.MapSwitchStatus(pm));
        }

        if (keys.Contains("light"))
        {
            if (root.TryGetProperty("light:0", out var light))
                updates.AddRange(ShellyStateMapper.MapLightStatus(light));
        }

        if (keys.Contains("cover"))
        {
            if (root.TryGetProperty($"cover:{device.Channel}", out var cover))
                updates.AddRange(ShellyStateMapper.MapCoverStatus(cover));
        }

        if (keys.Contains("temperature"))
        {
            if (root.TryGetProperty("temperature:0", out var temp))
                updates.AddRange(ShellyStateMapper.MapTemperatureStatus(temp));
        }

        return updates;
    }

    private async Task<List<ShellyCapabilityValue>> PollGen1DeviceAsync(ShellyDevice device)
    {
        var updates = new List<ShellyCapabilityValue>();
        var doc = await _httpClient.GetGen1StatusAsync(device.Host);
        if (doc == null) return updates;

        var root = doc.RootElement;
        var keys = device.Capabilities.Select(c => c.Key).ToHashSet();
        bool temperatureSent = false;

        if (keys.Contains("cover") || keys.Contains("power"))
        {
            if (root.TryGetProperty("rollers", out var rollers) &&
                rollers.ValueKind == JsonValueKind.Array &&
                rollers.GetArrayLength() > 0)
            {
                updates.AddRange(ShellyStateMapper.MapGen1RollerStatus(rollers[0]));
            }
        }

        if (keys.Contains("light"))
        {
            if (root.TryGetProperty("lights", out var lights) &&
                lights.ValueKind == JsonValueKind.Array &&
                lights.GetArrayLength() > 0)
            {
                updates.AddRange(ShellyStateMapper.MapGen1LightStatus(lights[0]));
            }

            if (keys.Contains("power") &&
                root.TryGetProperty("meters", out var meters) &&
                meters.ValueKind == JsonValueKind.Array &&
                meters.GetArrayLength() > 0 &&
                meters[0].TryGetProperty("power", out var meterPower) &&
                meterPower.ValueKind == JsonValueKind.Number)
            {
                updates.Add(new ShellyCapabilityValue("power", meterPower.GetDouble()));
            }
        }

        if (keys.Contains("temperature") && !temperatureSent)
        {
            updates.AddRange(ShellyStateMapper.MapGen1Temperature(root));
            temperatureSent = true;
        }

        return updates;
    }

    private void HandlePollSucceeded(PollSucceeded msg)
    {
        SendUpdates(msg.DeviceId, msg.Updates);
        // Getting here means the HTTP round-trip succeeded (a failure throws and is routed to
        // HandlePollFailed via PipeTo) - clears a previously-reported unhealthy episode.
        MarkDeviceHealthy(msg.NativeId, msg.DeviceId);
    }

    private void SendUpdates(Guid deviceId, List<ShellyCapabilityValue> updates)
    {
        foreach (var u in updates)
            ReportState(deviceId, u.CapabilityKey, u.Value);
    }

    private void HandlePollFailed(PollFailed msg)
    {
        Log.Warning(msg.Exception, "Failed to poll Shelly device {NativeId}", msg.NativeId);
        if (_devices.TryGetValue(msg.NativeId, out var device) && device.VidarDeviceId.HasValue)
        {
            MarkDeviceUnhealthy(device.NativeId, device.VidarDeviceId.Value,
                $"unreachable at {device.Host}: {msg.Exception.Message}");
        }
    }

    // Edge-triggered: report only on the healthy<->unhealthy transition so the base's status
    // heartbeat (not per poll/command) is what re-announces an ongoing failure.
    private void MarkDeviceUnhealthy(string nativeId, Guid deviceId, string reason)
    {
        if (!_unhealthyDevices.Add(nativeId)) return;
        ReportDeviceUnhealthy(deviceId, reason);
    }

    private void MarkDeviceHealthy(string nativeId, Guid deviceId)
    {
        if (!_unhealthyDevices.Remove(nativeId)) return;
        ReportDeviceHealthy(deviceId);
    }

    private static int? CoerceToInt(object value) => value switch
    {
        int i => i,
        long l => (int)l,
        double d => (int)d,
        float f => (int)f,
        decimal m => (int)m,
        System.Text.Json.JsonElement el when el.ValueKind == System.Text.Json.JsonValueKind.Number => el.GetInt32(),
        string s when int.TryParse(s, out var parsed) => parsed,
        _ => null
    };

    private static bool? CoerceToBool(object value) => value switch
    {
        bool b => b,
        System.Text.Json.JsonElement el when el.ValueKind == System.Text.Json.JsonValueKind.True => true,
        System.Text.Json.JsonElement el when el.ValueKind == System.Text.Json.JsonValueKind.False => false,
        string s when bool.TryParse(s, out var parsed) => parsed,
        _ => null
    };

    private sealed record PollSucceeded(string NativeId, Guid DeviceId, List<ShellyCapabilityValue> Updates);

    private sealed record PollFailed(string NativeId, Exception Exception);

    // Outcome of an add-device probe, back on the actor thread. Devices is null when it failed.
    private sealed record ProbeCompleted(
        string Host, IActorRef ReplyTo, List<ShellyProbeResult>? Devices, Exception? Error);
}
