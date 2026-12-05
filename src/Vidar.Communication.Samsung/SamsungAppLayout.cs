using System.Text.Json;

namespace Vidar.Communication.Samsung;

/// <summary>
/// How the owner of one TV arranged its apps on the device page: the ids in their order and the
/// ids they do not want to see. Purely presentation - it changes nothing about what can be
/// launched. Stored by the bridge as one of the plugin's own settings per TV (see
/// <see cref="SettingsKey"/>), so it is the same in every browser and survives restarts without
/// being device state or a per-device setting (changing one of those restarts the TV's actor).
/// </summary>
public sealed record SamsungAppLayout(IReadOnlyList<string> Order, IReadOnlyList<string> Hidden)
{
    public static readonly SamsungAppLayout Empty = new(Array.Empty<string>(), Array.Empty<string>());

    /// <summary>More ids than any TV has apps; what is sent beyond is refused, not cut.</summary>
    public const int MaxIds = 500;
    public const int MaxBytes = 32 * 1024;

    public bool IsEmpty => Order.Count == 0 && Hidden.Count == 0;

    /// <summary>The settings key a TV's layout is stored under. A settings key ends up as a
    /// field name in the database, so everything but letters, digits, '-' and '_' is replaced.</summary>
    public static string SettingsKey(string nativeId) =>
        "appLayout_" + new string(nativeId.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());

    /// <summary><c>{"order":[ids],"hidden":[ids]}</c>, either part optional. Null for anything
    /// else: other shapes, something that is no app id (the rule of launch-by-id), too many ids.
    /// An id named twice counts once.</summary>
    public static SamsungAppLayout? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxBytes) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var order = Ids(doc.RootElement, "order");
            var hidden = Ids(doc.RootElement, "hidden");
            return order is null || hidden is null ? null : new SamsungAppLayout(order, hidden);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<string>? Ids(JsonElement root, string field)
    {
        var ids = new List<string>();
        if (!root.TryGetProperty(field, out var array) || array.ValueKind == JsonValueKind.Null) return ids;
        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > MaxIds) return null;
        var seen = new HashSet<string>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) return null;
            var id = item.GetString();
            if (!SamsungInstalledApps.IsAppId(id)) return null;
            if (seen.Add(id!)) ids.Add(id!);
        }
        return ids;
    }

    public string ToJson() =>
        JsonSerializer.Serialize(new Dictionary<string, IReadOnlyList<string>> { ["order"] = Order, ["hidden"] = Hidden });

    /// <summary>The apps in the owner's order: those they placed first, in that order, then the
    /// others (apps the TV reported later) as they came. Each with whether the owner hid it.</summary>
    public IReadOnlyList<(SamsungAppEntry Entry, bool UserHidden)> Arrange(IReadOnlyList<SamsungAppEntry> entries)
    {
        var place = new Dictionary<string, int>();
        for (var i = 0; i < Order.Count; i++) place.TryAdd(Order[i], i);
        var hidden = Hidden.ToHashSet();
        return entries
            .OrderBy(e => place.TryGetValue(e.Id, out var at) ? at : int.MaxValue) // stable: the rest keep their order
            .Select(e => (e, hidden.Contains(e.Id)))
            .ToList();
    }
}
