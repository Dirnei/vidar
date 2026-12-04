using System.Text.Json;
using Vidar.Core.Capabilities;

namespace Vidar.Communication.Shelly;

/// <summary>One device a probe found: what to publish as discovered.</summary>
public sealed record ShellyProbeResult(
    string NativeId,
    List<CapabilityDescriptor> Capabilities,
    Dictionary<string, string> Metadata);

/// <summary>
/// Turns the documents a Shelly answers with into the devices to publish as discovered. Pure — no
/// I/O — so every device family is covered by plain unit tests. Port of the host's former
/// add-by-IP probe: Gen1 and Gen2, single and multi-channel covers, device naming.
///
/// Inputs: <c>/shelly</c> (both generations), the status document (Gen2
/// <c>/rpc/Shelly.GetStatus</c>, Gen1 <c>/status</c>; null when unreadable) and the name source
/// (Gen2 <c>/rpc/Shelly.GetDeviceInfo</c>, Gen1 <c>/settings</c>; null when unreadable).
/// </summary>
public static class ShellyProbe
{
    /// <summary>Gen2+ devices report <c>gen</c> in <c>/shelly</c>; Gen1 devices do not.</summary>
    public static int Generation(JsonElement shelly) =>
        shelly.TryGetProperty("gen", out var gen) ? gen.GetInt32() : 1;

    public static List<ShellyProbeResult> Map(
        string host, JsonElement shelly, JsonElement? status, JsonElement? nameSource)
    {
        var generation = Generation(shelly);
        var metadata = new Dictionary<string, string> { ["host"] = host, ["generation"] = generation.ToString() };
        var nativeId = host;

        if (shelly.TryGetProperty("mac", out var macProp))
            nativeId = macProp.GetString() ?? host;
        if (shelly.TryGetProperty("type", out var typeProp))
            metadata["type"] = typeProp.GetString() ?? "";
        if (shelly.TryGetProperty("model", out var modelProp))
            metadata["model"] = modelProp.GetString() ?? "";
        if (shelly.TryGetProperty("fw", out var fwProp))
            metadata["firmware"] = fwProp.GetString() ?? "";

        string? deviceName = null;
        if (nameSource is { ValueKind: JsonValueKind.Object } nameRoot &&
            nameRoot.TryGetProperty("name", out var nameProp) &&
            nameProp.ValueKind == JsonValueKind.String)
        {
            var name = nameProp.GetString();
            if (!string.IsNullOrWhiteSpace(name))
                deviceName = name;
        }

        if (deviceName != null)
            metadata["name"] = deviceName;

        var capabilities = new List<CapabilityDescriptor>();

        if (generation >= 2 && status is { } root)
        {
            // Cover channels (cover:0, cover:1, …). A multi-channel cover is modelled as one Vidar
            // device per channel, each addressed by a "MAC-<channel>" NativeId.
            var coverChannels = new List<int>();
            for (var ch = 0; root.TryGetProperty($"cover:{ch}", out _); ch++)
                coverChannels.Add(ch);

            if (coverChannels.Count > 1)
            {
                var channels = new List<ShellyProbeResult>();
                foreach (var ch in coverChannels)
                {
                    root.TryGetProperty($"cover:{ch}", out var coverEl);

                    var channelCaps = new List<CapabilityDescriptor> { Cover() };
                    if (HasProperty(coverEl, "apower"))
                        AddPowerAndEnergy(channelCaps);

                    var channelMeta = new Dictionary<string, string>(metadata)
                    {
                        ["channel"] = ch.ToString(),
                        ["name"] = deviceName != null ? $"{deviceName} {ch + 1}" : $"Cover {ch + 1}",
                    };

                    channels.Add(new ShellyProbeResult($"{nativeId}-{ch}", channelCaps, channelMeta));
                }
                return channels;
            }

            if (root.TryGetProperty("switch:0", out _))
            {
                capabilities.Add(new CapabilityDescriptor { Key = "switch", Label = "Switch", Unit = UnitType.OnOff, Commandable = true });
                AddPowerAndEnergy(capabilities);
            }
            if (root.TryGetProperty("pm1:0", out _) && !HasPower(capabilities))
                AddPowerAndEnergy(capabilities);
            if (root.TryGetProperty("light:0", out var light0))
            {
                capabilities.Add(new CapabilityDescriptor { Key = "light", Label = "Light", Unit = UnitType.OnOff, Commandable = true });
                if (HasProperty(light0, "apower") && !HasPower(capabilities))
                    AddPowerAndEnergy(capabilities);
            }
            if (coverChannels.Count == 1)
            {
                root.TryGetProperty("cover:0", out var coverEl);
                capabilities.Add(Cover());
                if (HasProperty(coverEl, "apower") && !HasPower(capabilities))
                    AddPowerAndEnergy(capabilities);
            }
            if (root.TryGetProperty("temperature:0", out _))
                capabilities.Add(new CapabilityDescriptor { Key = "temperature", Label = "Temperature", Unit = UnitType.Celsius });
            if (root.TryGetProperty("humidity:0", out _))
                capabilities.Add(new CapabilityDescriptor { Key = "humidity", Label = "Humidity", Unit = UnitType.Percent });
        }
        else
        {
            // Gen1: detect from the /shelly response and /status. A dimmer reports num_outputs like
            // a relay, so detect it first via the /status lights array and skip the switch mapping.
            var isGen1Dimmer = status is { } gen1Status &&
                gen1Status.TryGetProperty("lights", out var gen1Lights) &&
                gen1Lights.ValueKind == JsonValueKind.Array &&
                gen1Lights.GetArrayLength() > 0;
            if (isGen1Dimmer)
                capabilities.Add(new CapabilityDescriptor { Key = "light", Label = "Light", Unit = UnitType.OnOff, Commandable = true });

            if (shelly.TryGetProperty("num_rollers", out var rollers) && rollers.GetInt32() > 0)
                capabilities.Add(Cover());
            if (!isGen1Dimmer && shelly.TryGetProperty("num_outputs", out var outputs) && outputs.GetInt32() > 0 &&
                capabilities.All(c => c.Key != "cover"))
            {
                capabilities.Add(new CapabilityDescriptor { Key = "switch", Label = "Switch", Unit = UnitType.OnOff, Commandable = true });
                AddPowerAndEnergy(capabilities);
            }
            if (shelly.TryGetProperty("num_meters", out var meters) && meters.GetInt32() > 0 && !HasPower(capabilities))
                capabilities.Add(new CapabilityDescriptor { Key = "power", Label = "Power", Unit = UnitType.Watts });

            if (status is { } statusRoot)
            {
                if (statusRoot.TryGetProperty("temperature", out _) || statusRoot.TryGetProperty("tmp", out _))
                    capabilities.Add(new CapabilityDescriptor { Key = "temperature", Label = "Temperature", Unit = UnitType.Celsius });
                if (statusRoot.TryGetProperty("hum", out _))
                    capabilities.Add(new CapabilityDescriptor { Key = "humidity", Label = "Humidity", Unit = UnitType.Percent });
            }
        }

        return new List<ShellyProbeResult> { new(nativeId, capabilities, metadata) };
    }

    private static CapabilityDescriptor Cover() =>
        new() { Key = "cover", Label = "Cover", Unit = UnitType.Percent, Commandable = true, Min = 0, Max = 100 };

    // Energy is declared in kWh, as the host's probe did (that is what live devices carry today).
    private static void AddPowerAndEnergy(List<CapabilityDescriptor> capabilities)
    {
        capabilities.Add(new CapabilityDescriptor { Key = "power", Label = "Power", Unit = UnitType.Watts });
        capabilities.Add(new CapabilityDescriptor { Key = "energy", Label = "Energy", Unit = UnitType.KilowattHours });
    }

    private static bool HasPower(List<CapabilityDescriptor> capabilities) =>
        capabilities.Any(c => c.Key == "power");

    private static bool HasProperty(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out _);
}
