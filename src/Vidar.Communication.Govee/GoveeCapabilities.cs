using System.Globalization;
using System.Text;
using Vidar.Core.Capabilities;

namespace Vidar.Communication.Govee;

/// <summary>One separately switchable light of a lamp: its capability key, label and cloud instance.</summary>
public sealed record GoveeToggle(string Key, string Label, string Instance);

/// <summary>
/// What the account knows about one lamp: its declaration, and the scenes and snapshots by name
/// with the value that activates each.
/// </summary>
public sealed record GoveeAccountDevice(GoveeCloudDevice Declaration,
    IReadOnlyDictionary<string, string> Scenes, IReadOnlyDictionary<string, string> Snapshots)
{
    public static GoveeAccountDevice From(GoveeCloudDevice declaration, IEnumerable<GoveeCloudOption> scenes) =>
        new(declaration, ByName(scenes), ByName(declaration.Find(GoveeCloudCommand.SnapshotInstance)?.Options ?? []));

    // Insertion order is the order Govee lists them in; a repeated name keeps its first value.
    private static Dictionary<string, string> ByName(IEnumerable<GoveeCloudOption> options)
    {
        var byName = new Dictionary<string, string>();
        foreach (var o in options) byName.TryAdd(o.Name, o.ValueJson);
        return byName;
    }
}

// Capabilities follow what the account declares for a model, so other Govee lights work without
// per-model code. Light, colour and colour temperature use the same keys and shapes as the Loxone
// lights, so the built-in light card applies. Descriptors cross the cluster: lists are built with
// `new List<T> { ... }`, never a collection expression.
public static class GoveeCapabilities
{
    public const string DeviceClass = DeviceClasses.Light;

    public const string LightKey = "light";
    public const string ColorKey = "light_color";
    public const string ColorTemperatureKey = "light_color_temp";
    public const string SceneKey = "scene";
    public const string SnapshotKey = "snapshot";

    public const int DefaultMinKelvin = 2700;
    public const int DefaultMaxKelvin = 6500;

    // Belongs to the TV-backlight mode, not to lighting.
    private const string DreamViewInstance = "dreamViewToggle";
    private const string ToggleSuffix = "Toggle";

    /// <summary>What the local protocol alone offers: on/off, brightness, colour, colour temperature.</summary>
    public static List<CapabilityDescriptor> LocalOnly() => new List<CapabilityDescriptor>
    {
        Light(brightness: true),
        Color(),
        ColorTemperature(DefaultMinKelvin, DefaultMaxKelvin),
    };

    /// <summary>The capabilities of a lamp; the local-only set while the account says nothing about it.</summary>
    public static List<CapabilityDescriptor> Build(GoveeAccountDevice? account)
    {
        if (account is null) return LocalOnly();
        var declaration = account.Declaration;

        var caps = new List<CapabilityDescriptor>
        {
            Light(brightness: declaration.Find(GoveeCloudCommand.BrightnessInstance) is not null),
        };
        if (declaration.Find(GoveeCloudCommand.ColorRgbInstance) is not null) caps.Add(Color());
        if (declaration.Find(GoveeCloudCommand.ColorTemperatureInstance) is { } temperature)
            caps.Add(ColorTemperature(temperature.Min ?? DefaultMinKelvin, temperature.Max ?? DefaultMaxKelvin));

        foreach (var toggle in Toggles(declaration))
            caps.Add(new CapabilityDescriptor
            {
                Key = toggle.Key, Label = toggle.Label, Unit = UnitType.OnOff, Commandable = true,
                Type = CapabilityTypes.Switch, Kind = ValueKind.Boolean,
            });

        // A choice without entries is not declared.
        if (account.Scenes.Count > 0) caps.Add(Choice(SceneKey, "Scene", account.Scenes.Keys));
        if (account.Snapshots.Count > 0) caps.Add(Choice(SnapshotKey, "Snapshot", account.Snapshots.Keys));
        return caps;
    }

    /// <summary>The lamp's separately switchable lights, in the order the account declares them.</summary>
    public static IReadOnlyList<GoveeToggle> Toggles(GoveeCloudDevice declaration) =>
        declaration.Capabilities
            .Where(c => c.Type == GoveeCloudCommand.ToggleType && c.Instance != DreamViewInstance)
            .Select(c => new GoveeToggle(ToggleKey(c.Instance), ToggleLabel(c.Instance), c.Instance))
            .ToList();

    /// <summary>"rippleLightToggle" → "ripple_light".</summary>
    public static string ToggleKey(string instance) => string.Join('_', Words(instance));

    /// <summary>"rippleLightToggle" → "Ripple Light".</summary>
    public static string ToggleLabel(string instance) =>
        string.Join(' ', Words(instance).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));

    // The lower-case words of a camelCase instance name, without the "Toggle" suffix.
    private static List<string> Words(string instance)
    {
        var name = instance.EndsWith(ToggleSuffix, StringComparison.Ordinal) && instance.Length > ToggleSuffix.Length
            ? instance[..^ToggleSuffix.Length]
            : instance;
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var c in name)
        {
            if (char.IsUpper(c) && word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();
            }
            word.Append(char.ToLowerInvariant(c));
        }
        if (word.Length > 0) words.Add(word.ToString());
        return words;
    }

    public static string ToHex(int r, int g, int b) =>
        string.Create(CultureInfo.InvariantCulture, $"#{r & 0xFF:x2}{g & 0xFF:x2}{b & 0xFF:x2}");

    /// <summary>Reads "#rrggbb" (the # is optional).</summary>
    public static bool TryParseHex(string? text, out int r, out int g, out int b)
    {
        r = g = b = 0;
        var hex = (text ?? "").Trim().TrimStart('#');
        if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return false;
        (r, g, b) = ((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
        return true;
    }

    private static CapabilityDescriptor Light(bool brightness)
    {
        var fields = new List<CapabilityField>
        {
            new() { Key = "on", Label = "On", Kind = ValueKind.Boolean, Unit = UnitType.OnOff, Commandable = true },
        };
        if (brightness)
            fields.Add(new CapabilityField
            {
                Key = "brightness", Label = "Brightness", Kind = ValueKind.Numeric, Unit = UnitType.Percent,
                Commandable = true, Min = 1, Max = 100,
            });
        return new CapabilityDescriptor
        {
            Key = LightKey, Label = "Light", Unit = UnitType.OnOff, Commandable = true,
            Type = CapabilityTypes.Light, Kind = ValueKind.Composite, Fields = fields,
        };
    }

    private static CapabilityDescriptor Color() => new()
    {
        Key = ColorKey, Label = "Color", Unit = UnitType.Text, Commandable = true,
        Type = CapabilityTypes.LightColor, Kind = ValueKind.String,
    };

    private static CapabilityDescriptor ColorTemperature(int min, int max) => new()
    {
        Key = ColorTemperatureKey, Label = "Color Temperature", Unit = UnitType.Number, Commandable = true,
        Min = min, Max = max, Type = CapabilityTypes.LightColorTemperature, Kind = ValueKind.Numeric,
    };

    private static CapabilityDescriptor Choice(string key, string label, IEnumerable<string> names) => new()
    {
        Key = key, Label = label, Unit = UnitType.Text, Commandable = true,
        Type = CapabilityTypes.Scene, Kind = ValueKind.Enum, Values = new List<string>(names),
    };
}
