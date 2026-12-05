using System.Security.Cryptography;
using System.Text.Json;

namespace Vidar.Communication.Samsung;

/// <summary>An app as the TV lists it. <paramref name="IconPath"/> is a path on the TV, only ever
/// handed back to that TV to fetch the icon.</summary>
public sealed record SamsungInstalledApp(string AppId, string Name, string? IconPath);

/// <summary>An app as the device page gets it. <paramref name="Option"/> is the app_launch option
/// value when the id is one of the built-in or extra ids; <paramref name="Hidden"/> marks an
/// entry the TV cannot launch through REST.</summary>
public sealed record SamsungAppEntry(string Id, string Name, int? Option, bool Hidden, string? IconPath);

public abstract record SamsungAppEvent;
/// <summary>The TV accepted the channel; requests sent before this are dropped by it.</summary>
public sealed record SamsungChannelReady : SamsungAppEvent;
public sealed record SamsungAppList(IReadOnlyList<SamsungInstalledApp> Apps) : SamsungAppEvent;
/// <summary><paramref name="Image"/> is empty when the TV delivered nothing usable.</summary>
public sealed record SamsungAppIcon(string IconPath, byte[] Image) : SamsungAppEvent;

// The installed-app part of the remote-control channel: the TV lists what is installed
// (ed.installedApp.get) and hands out an app's icon (ed.apps.icon). Verified on a 2017 Q7; a 2023
// Frame in art mode does not answer the list request at all, so the caller must not rely on it.
// Launching is not here: that is a REST POST (SamsungRestClient.LaunchAppAsync).
public static class SamsungInstalledApps
{
    public const string ListEvent = "ed.installedApp.get";
    public const string IconEvent = "ed.apps.icon";

    public static string ListRequest() =>
        "{\"method\":\"ms.channel.emit\",\"params\":{\"event\":\"" + ListEvent + "\",\"to\":\"host\"}}";

    public static string IconRequest(string iconPath) =>
        JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["method"] = "ms.channel.emit",
            ["params"] = new Dictionary<string, object>
            {
                ["event"] = IconEvent,
                ["to"] = "host",
                ["data"] = new Dictionary<string, string> { ["iconPath"] = iconPath },
            },
        });

    /// <summary>What a frame of the remote-control channel says about apps; null for any other.</summary>
    public static SamsungAppEvent? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            switch (Text(root, "event"))
            {
                case "ms.channel.connect":
                    return new SamsungChannelReady();

                case ListEvent:
                    if (!root.TryGetProperty("data", out var outer) || outer.ValueKind != JsonValueKind.Object
                        || !outer.TryGetProperty("data", out var list) || list.ValueKind != JsonValueKind.Array)
                        return null;
                    var apps = new List<SamsungInstalledApp>();
                    var seen = new HashSet<string>();
                    foreach (var item in list.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        var id = Text(item, "appId");
                        var name = Text(item, "name");
                        if (string.IsNullOrWhiteSpace(id) || !seen.Add(id)) continue;
                        var icon = Text(item, "icon");
                        apps.Add(new SamsungInstalledApp(id, string.IsNullOrWhiteSpace(name) ? id : name.Trim(),
                            string.IsNullOrWhiteSpace(icon) ? null : icon));
                    }
                    return new SamsungAppList(apps);

                case IconEvent:
                    if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                        return null;
                    var path = Text(data, "iconPath");
                    if (string.IsNullOrEmpty(path)) return null;
                    byte[] image;
                    try { image = Convert.FromBase64String(Text(data, "imageBase64") ?? ""); }
                    catch (FormatException) { image = Array.Empty<byte>(); }
                    return new SamsungAppIcon(path, image);

                default:
                    return null;
            }
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement e, string field) =>
        e.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>The content type of a PNG or JPEG, told by its first bytes; null for anything else.</summary>
    public static string? ImageType(byte[] data)
    {
        if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47
            && data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A)
            return "image/png";
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            return "image/jpeg";
        return null;
    }

    /// <summary>A short name for an image's content: it changes when the image does.</summary>
    public static string ContentVersion(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data), 0, 6).ToLowerInvariant();

    /// <summary>Whether a text can be an app id. The id becomes part of the address the launch is
    /// posted to, so nothing that could change that address is let through.</summary>
    public static bool IsAppId(string? value) =>
        value is { Length: > 0 and <= 100 }
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')
        && value.Any(char.IsAsciiLetterOrDigit);

    // Store apps have a numeric id and answer on the REST applications endpoint. An entry with
    // another kind of id (org.tizen.browser) answers 404 there: listed, but not launchable.
    private static bool Launchable(string appId) => appId.All(char.IsAsciiDigit);

    /// <summary>
    /// The apps to offer. The TV's own list is the truth when there is one; without it what the
    /// probe found, and before any probe the first-offer list. Extra apps not already present are
    /// added in every case. Well-known apps come first in the built-in order, then the extra
    /// ones, then the rest by name.
    /// </summary>
    public static IReadOnlyList<SamsungAppEntry> Merge(
        IReadOnlyList<SamsungInstalledApp>? tvList,
        IReadOnlyList<(int Index, string Name, string AppId)>? probed,
        IReadOnlyList<SamsungApp> extras)
    {
        var optionById = new Dictionary<string, int>();
        foreach (var app in SamsungAppCatalog.Known.Concat(extras))
            foreach (var id in app.Ids)
                optionById.TryAdd(id, app.Index);

        var entries = new List<(int Rank, SamsungAppEntry Entry)>();
        var present = new HashSet<string>();

        if (tvList is { Count: > 0 })
        {
            foreach (var app in tvList)
            {
                if (!present.Add(app.AppId)) continue;
                int? option = optionById.TryGetValue(app.AppId, out var o) ? o : null;
                // A well-known app added as an extra under this model's id keeps its well-known place.
                entries.Add((Math.Min(option ?? int.MaxValue, WellKnownRank(app.Name)),
                    new SamsungAppEntry(app.AppId, app.Name, option, !Launchable(app.AppId), app.IconPath)));
            }
        }
        else
        {
            var found = probed ?? SamsungAppCatalog.Known
                .Take(SamsungAppCatalog.FirstOffer.Count).Select(a => (a.Index, a.Name, AppId: a.Ids[0])).ToList();
            foreach (var (index, name, appId) in found)
                if (present.Add(appId))
                    entries.Add((index, new SamsungAppEntry(appId, name, index, false, null)));
        }

        foreach (var extra in extras)
            if (present.Add(extra.Ids[0]))
                entries.Add((extra.Index, new SamsungAppEntry(extra.Ids[0], extra.Name, extra.Index, false, null)));

        return entries
            .OrderBy(e => e.Rank)
            .ThenBy(e => e.Entry.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Entry.Id, StringComparer.Ordinal)
            .Select(e => e.Entry)
            .ToList();
    }

    // Model years carry the same app under different ids (Apple TV), and the TV's name may add a
    // tagline ("Spotify – Musik und Podcasts"), so an unknown id is placed by the name it begins with.
    private static int WellKnownRank(string name)
    {
        foreach (var known in SamsungAppCatalog.Known)
        {
            if (name.StartsWith(known.Name, StringComparison.OrdinalIgnoreCase)
                && (name.Length == known.Name.Length || !char.IsLetterOrDigit(name[known.Name.Length])))
                return known.Index;
        }
        return int.MaxValue;
    }
}
