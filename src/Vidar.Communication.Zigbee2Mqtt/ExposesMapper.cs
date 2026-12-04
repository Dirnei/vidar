using System.Text.Json;
using Vidar.Core.Capabilities;

namespace Vidar.Communication.Zigbee2Mqtt;

public static class ExposesMapper
{
    private static readonly Dictionary<string, Func<CapabilityDescriptor>> DescriptorMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["state"] = () => new() { Key = "switch", Label = "Switch", Unit = UnitType.OnOff, Commandable = true },
        ["brightness"] = () => new() { Key = "dimmer", Label = "Dimmer", Unit = UnitType.Percent, Commandable = true, Min = 0, Max = 254 },
        ["position"] = () => new() { Key = "cover", Label = "Cover", Unit = UnitType.Percent, Commandable = true, Min = 0, Max = 100 },
        ["temperature"] = () => new() { Key = "temperature", Label = "Temperature", Unit = UnitType.Celsius },
        ["occupancy"] = () => new() { Key = "motion", Label = "Motion", Unit = UnitType.Detected },
        ["power"] = () => new() { Key = "power", Label = "Power", Unit = UnitType.Watts },
        ["energy"] = () => new() { Key = "energy", Label = "Energy", Unit = UnitType.WattHours },
        ["humidity"] = () => new() { Key = "humidity", Label = "Humidity", Unit = UnitType.Percent },
        ["contact"] = () => new() { Key = "contact", Label = "Contact", Unit = UnitType.OpenClosed },
        ["action"] = () => new() { Key = "action", Label = "Action", Unit = UnitType.Text },
        ["battery"] = () => new() { Key = "battery", Label = "Battery", Unit = UnitType.Percent, Min = 0, Max = 100 },
        ["illuminance_lux"] = () => new() { Key = "illuminance", Label = "Illuminance", Unit = UnitType.Lux },
    };

    public static List<CapabilityDescriptor> MapCapabilities(JsonElement exposesArray)
    {
        var result = new Dictionary<string, CapabilityDescriptor>();
        var lightFeatureNames = new HashSet<string>();
        var actionValues = new List<string>();
        MapExposesArray(exposesArray, result, lightFeatureNames, actionValues);

        // The remote's action is one of a known set of texts: declare it as an enum.
        if (actionValues.Count > 0 && result.TryGetValue("action", out var action))
            result["action"] = new CapabilityDescriptor
            {
                Key = action.Key, Label = action.Label, Unit = action.Unit, Type = CapabilityTypes.Button,
                Kind = ValueKind.Enum, Values = actionValues.Distinct().ToList(),
            };

        return [.. result.Values];
    }

    // The OTA `update` capability: its state is an object, and installing is commanded through
    // the `state` field ({"state":"update"}), which is why the capability is commandable.
    public static CapabilityDescriptor UpdateCapability() => new()
    {
        Key = "update", Label = "Update", Unit = UnitType.Text, Commandable = true,
        Type = CapabilityTypes.Update, Kind = ValueKind.Composite,
        Fields = new List<CapabilityField>
        {
            new() { Key = "state", Label = "State", Kind = ValueKind.String, Unit = UnitType.Text, Commandable = true },
            new() { Key = "installed_version", Label = "Installed Version", Kind = ValueKind.String, Unit = UnitType.Text },
            new() { Key = "latest_version", Label = "Latest Version", Kind = ValueKind.String, Unit = UnitType.Text },
            new() { Key = "progress", Label = "Progress", Kind = ValueKind.Numeric, Unit = UnitType.Percent, Min = 0, Max = 100 },
        },
    };

    // Builds the composite light's fields from what the light exposes. The field keys are exactly
    // the state keys Zigbee2MqttStateMapper produces, so the stored state does not change.
    // Colour temperature is in mired, with the device's own range when it reports one.
    private static List<CapabilityField> BuildLightFields(JsonElement features)
    {
        var fields = new List<CapabilityField>();
        var hasColor = false;
        var hasColorXy = false;
        var hasMode = false;

        foreach (var feature in features.EnumerateArray())
        {
            if (!feature.TryGetProperty("name", out var nameProp)) continue;
            switch (nameProp.GetString())
            {
                case "state":
                    fields.Add(new CapabilityField { Key = "on", Label = "On", Kind = ValueKind.Boolean, Unit = UnitType.OnOff, Commandable = true });
                    break;
                case "brightness":
                    fields.Add(new CapabilityField
                    {
                        Key = "brightness", Label = "Brightness", Kind = ValueKind.Numeric, Unit = UnitType.Percent,
                        Commandable = true, Min = 0, Max = 100,
                    });
                    break;
                case "color_temp":
                    fields.Add(new CapabilityField
                    {
                        Key = "color_temp", Label = "Color Temperature", Kind = ValueKind.Numeric, Unit = UnitType.Number,
                        Commandable = true, Min = NumberOrNull(feature, "value_min"), Max = NumberOrNull(feature, "value_max"),
                    });
                    hasMode = true;
                    break;
                case "color_xy":
                    hasColor = true;
                    hasColorXy = true;
                    hasMode = true;
                    break;
                case "color_hs":
                    hasColor = true;
                    hasMode = true;
                    break;
            }
        }

        if (hasColor)
        {
            // Colour is commanded as hue/saturation whichever colour space the light speaks
            // (zigbee2mqtt converts); xy is reported back read-only.
            fields.Add(new CapabilityField { Key = "color_h", Label = "Hue", Kind = ValueKind.Numeric, Unit = UnitType.Degrees, Commandable = true, Min = 0, Max = 360 });
            fields.Add(new CapabilityField { Key = "color_s", Label = "Saturation", Kind = ValueKind.Numeric, Unit = UnitType.Percent, Commandable = true, Min = 0, Max = 100 });
        }
        if (hasColorXy)
        {
            fields.Add(new CapabilityField { Key = "color_x", Label = "Color X", Kind = ValueKind.Numeric, Unit = UnitType.Number });
            fields.Add(new CapabilityField { Key = "color_y", Label = "Color Y", Kind = ValueKind.Numeric, Unit = UnitType.Number });
        }
        if (hasMode)
            fields.Add(new CapabilityField { Key = "color_mode", Label = "Color Mode", Kind = ValueKind.String, Unit = UnitType.Text });

        return fields;
    }

    private static double? NumberOrNull(JsonElement element, string property) =>
        element.TryGetProperty(property, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : null;

    public static HashSet<string> ExtractLightFeatures(JsonElement exposesArray)
    {
        var result = new Dictionary<string, CapabilityDescriptor>();
        var lightFeatureNames = new HashSet<string>();
        var actionValues = new List<string>();
        MapExposesArray(exposesArray, result, lightFeatureNames, actionValues);
        return lightFeatureNames;
    }

    public static List<string> ExtractActionValues(JsonElement exposesArray)
    {
        var result = new Dictionary<string, CapabilityDescriptor>();
        var lightFeatureNames = new HashSet<string>();
        var actionValues = new List<string>();
        MapExposesArray(exposesArray, result, lightFeatureNames, actionValues);
        return actionValues;
    }

    private static void MapExposesArray(JsonElement array, Dictionary<string, CapabilityDescriptor> result, HashSet<string> lightFeatures, List<string> actionValues)
    {
        foreach (var item in array.EnumerateArray())
            MapExposesItem(item, result, lightFeatures, actionValues);
    }

    private static void MapExposesItem(JsonElement item, Dictionary<string, CapabilityDescriptor> result, HashSet<string> lightFeatures, List<string> actionValues)
    {
        var type = item.TryGetProperty("type", out var typeProp) ? typeProp.GetString() : null;

        switch (type)
        {
            case "light":
                {
                    // Without a feature list the fields stay undeclared and the platform's
                    // default (on + brightness) applies.
                    var fields = item.TryGetProperty("features", out var ff) && ff.ValueKind == JsonValueKind.Array
                        ? BuildLightFields(ff)
                        : null;
                    result.TryAdd("light", new CapabilityDescriptor
                    {
                        Key = "light", Label = "Light", Unit = UnitType.OnOff, Commandable = true,
                        Type = CapabilityTypes.Light, Kind = ValueKind.Composite,
                        Fields = fields is { Count: > 0 } ? fields : null,
                    });
                }
                if (item.TryGetProperty("features", out var lf))
                {
                    foreach (var feature in lf.EnumerateArray())
                    {
                        if (feature.TryGetProperty("name", out var fn))
                            lightFeatures.Add(fn.GetString() ?? "");
                    }
                }
                break;

            case "cover":
                result.TryAdd("cover", new CapabilityDescriptor { Key = "cover", Label = "Cover", Unit = UnitType.Percent, Commandable = true, Min = 0, Max = 100 });
                if (item.TryGetProperty("features", out var coverFeatures))
                    MapExposesArray(coverFeatures, result, lightFeatures, actionValues);
                break;

            case "update":
                result.TryAdd("update", UpdateCapability());
                break;

            default:
                if (item.TryGetProperty("features", out var features))
                    MapExposesArray(features, result, lightFeatures, actionValues);

                if (item.TryGetProperty("name", out var nameProp))
                {
                    var name = nameProp.GetString();
                    if (name != null && DescriptorMap.TryGetValue(name, out var factory))
                    {
                        var descriptor = factory();
                        result.TryAdd(descriptor.Key, descriptor);
                        if (descriptor.Key == "action" &&
                            item.TryGetProperty("values", out var vals) &&
                            vals.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var v in vals.EnumerateArray())
                            {
                                var s = v.GetString();
                                if (s != null) actionValues.Add(s);
                            }
                        }
                    }
                }
                break;
        }
    }
}
