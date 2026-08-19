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

    public static Props Props(ShellyHttpClient httpClient) =>
        Akka.Actor.Props.Create(() => new ShellyBridgeActor(httpClient));

    public ShellyBridgeActor(ShellyHttpClient httpClient)
    {
        _httpClient = httpClient;

        Receive<RegisterShellyDevice>(msg =>
        {
            _devices[msg.Device.NativeId] = msg.Device;
            Log.Info("Registered Shelly device: {NativeId} at {Host}", msg.Device.NativeId, msg.Device.Host);
        });

        Receive<PollTick>(_ => PollAllDevices());
        Receive<PollSucceeded>(HandlePollSucceeded);
        Receive<PollFailed>(HandlePollFailed);

        ReceiveAsync<DiscoverShellyDevice>(async msg =>
        {
            Log.Info("Manual Shelly discovery requested for host {Host}", msg.Host);
            try
            {
                var statusDoc = await _httpClient.GetStatusAsync(msg.Host);
                var infoDoc = await _httpClient.GetDeviceInfoAsync(msg.Host);

                if (statusDoc == null)
                {
                    Log.Warning("Could not reach Shelly device at {Host}", msg.Host);
                    return;
                }

                var root = statusDoc.RootElement;
                var capabilities = new List<CapabilityDescriptor>();

                if (root.TryGetProperty("switch:0", out _))
                {
                    capabilities.Add(new CapabilityDescriptor { Key = "switch", Label = "Switch", Unit = UnitType.OnOff, Commandable = true });
                    capabilities.Add(new CapabilityDescriptor { Key = "power", Label = "Power", Unit = UnitType.Watts });
                    capabilities.Add(new CapabilityDescriptor { Key = "energy", Label = "Energy", Unit = UnitType.WattHours });
                }
                if (root.TryGetProperty("light:0", out var light0))
                {
                    capabilities.Add(new CapabilityDescriptor { Key = "light", Label = "Light", Unit = UnitType.OnOff, Commandable = true });
                    if (light0.TryGetProperty("apower", out _))
                    {
                        capabilities.Add(new CapabilityDescriptor { Key = "power", Label = "Power", Unit = UnitType.Watts });
                        capabilities.Add(new CapabilityDescriptor { Key = "energy", Label = "Energy", Unit = UnitType.WattHours });
                    }
                }
                if (root.TryGetProperty("cover:0", out _))
                    capabilities.Add(new CapabilityDescriptor { Key = "cover", Label = "Cover", Unit = UnitType.Percent, Commandable = true, Min = 0, Max = 100 });
                if (root.TryGetProperty("temperature:0", out _))
                    capabilities.Add(new CapabilityDescriptor { Key = "temperature", Label = "Temperature", Unit = UnitType.Celsius });
                if (root.TryGetProperty("humidity:0", out _))
                    capabilities.Add(new CapabilityDescriptor { Key = "humidity", Label = "Humidity", Unit = UnitType.Percent });

                var metadata = new Dictionary<string, string> { ["host"] = msg.Host };
                string nativeId = msg.Host;

                if (infoDoc != null)
                {
                    var info = infoDoc.RootElement;
                    if (info.TryGetProperty("id", out var idProp))
                        nativeId = idProp.GetString() ?? msg.Host;
                    if (info.TryGetProperty("model", out var model))
                        metadata["model"] = model.GetString() ?? string.Empty;
                    if (info.TryGetProperty("fw_id", out var fw))
                        metadata["firmware"] = fw.GetString() ?? string.Empty;
                }

                var deviceId = Guid.NewGuid();
                Discover(deviceId, nativeId, capabilities, metadata);

                var device = new ShellyDevice
                {
                    NativeId = nativeId,
                    Host = msg.Host,
                    Capabilities = capabilities,
                    VidarDeviceId = deviceId
                };
                Self.Tell(new RegisterShellyDevice(device));

                Log.Info("Shelly device discovered at {Host}: NativeId={NativeId}, Capabilities={Caps}",
                    msg.Host, nativeId, string.Join(",", capabilities.Select(c => c.Key)));
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to probe Shelly device at {Host}", msg.Host);
            }
        });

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

                if (device.Generation == 1)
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

    // Per-device hook fired by the base for both the startup batch and devices configured at
    // runtime. Without this, a device added after the bridge started never enters _devices,
    // so it is neither polled nor reachable by commands until the process restarts.
    protected override void OnDeviceRegistered(Guid deviceId, string nativeId,
        RegisterDeviceForPolling registration)
    {
        var channel = ParseChannel(registration.NativeId);
        _devices[registration.NativeId] = new ShellyDevice
        {
            NativeId = registration.NativeId,
            Host = registration.Host,
            Generation = registration.Generation,
            Channel = channel,
            Capabilities = registration.Capabilities,
            VidarDeviceId = registration.DeviceId
        };
        Log.Info("Registered Shelly device for polling: {NativeId} at {Host} (Gen{Gen}, cover/channel {Channel})",
            registration.NativeId, registration.Host, registration.Generation, channel);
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
}

public sealed record RegisterShellyDevice(ShellyDevice Device);
