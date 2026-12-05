namespace Vidar.Communication.Samsung;

/// <summary>An app the plugin can offer: a stable option value, a display name and the app ids to
/// try. Several ids exist for some apps because older TVs carry them under another id.</summary>
public sealed record SamsungApp(int Index, string Name, IReadOnlyList<string> Ids);

// The apps the plugin knows by itself. They are the options of the numeric app_launch capability
// (stable values automations hold), the fallback for a TV that does not answer the installed-app
// request (a Frame in art mode; see SamsungInstalledApps), and what puts well-known apps first on
// the device page. Every model answers GET /api/v2/applications/<id> for one id, so each TV is
// asked which of these it has (see SamsungRestClient.ProbeAppsAsync).
public static class SamsungAppCatalog
{
    // One id per app, the one current models use. Ids are taken from the community list at
    // github.com/xchwarze/samsung-tv-ws-api (APPLICATIONS.md). A TV that has not been reached yet
    // is offered FirstOffer, the head of this list.
    public static readonly IReadOnlyList<(string AppId, string Name)> Default = new (string, string)[]
    {
        ("3201907018807", "Netflix"),
        ("111299001912", "YouTube"),
        ("3201910019365", "Prime Video"),
        ("3201901017640", "Disney+"),
        ("3201606009684", "Spotify"),
        ("3201807016597", "Apple TV"),
        ("3201512006963", "Plex"),
        // Appended later; positions above are option values of stored devices and must not move.
        ("3201908019041", "Apple Music"),
        ("3201806016390", "DAZN"),
        ("3201710014981", "Paramount+"),
        ("3202203026841", "Twitch"),
        ("3201502001386", "Joyn"),
        ("3201412000679", "ARD Mediathek"),
        ("3201705012365", "ZDF"),
        ("3201908018988", "RTL+"),
        ("3201907018746", "MagentaTV"),
        ("3202011022316", "ARTE"),
        ("3201511006428", "Rakuten TV"),
        ("3201703012079", "Eurosport"),
        ("3201608010191", "Deezer"),
        ("3201602007756", "Red Bull TV"),
        ("3201808016802", "Pluto TV"),
        ("3202208028071", "SkyShowtime"),
        ("3201710014874", "Amazon Music"),
        ("3201805016367", "TIDAL"),
    };

    /// <summary>What a TV is offered before it could be asked what it has.</summary>
    public static IReadOnlyList<(string AppId, string Name)> FirstOffer => Default.Take(7).ToList();

    // Ids the same app has on older model years, tried after the one in Default.
    private static readonly IReadOnlyDictionary<string, string[]> OlderIds = new Dictionary<string, string[]>
    {
        ["Netflix"] = new[] { "11101200001" },
        ["Prime Video"] = new[] { "3201512006785" },
        ["Disney+"] = new[] { "3202009021709", "3202204027038" },
        ["Paramount+"] = new[] { "3202110025305" },
    };

    /// <summary>Option values of apps added per TV start here, so they never collide with the
    /// built-in ones when that list grows. Built-in values are positions in Default: append only.</summary>
    public const int ExtraBase = 1000;

    public static readonly IReadOnlyList<SamsungApp> Known = Default
        .Select((a, i) => new SamsungApp(i, a.Name,
            new[] { a.AppId }.Concat(OlderIds.GetValueOrDefault(a.Name, Array.Empty<string>())).ToList()))
        .ToList();

    /// <summary>Parses the per-TV "extra apps" setting: comma or line separated <c>Name=appId</c>
    /// pairs. Entries without both parts are skipped.</summary>
    public static IReadOnlyList<SamsungApp> ParseExtra(string? setting)
    {
        var apps = new List<SamsungApp>();
        if (string.IsNullOrWhiteSpace(setting)) return apps;
        foreach (var entry in setting.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var cut = entry.LastIndexOf('=');
            if (cut <= 0) continue;
            var name = entry[..cut].Trim();
            var id = entry[(cut + 1)..].Trim();
            if (name.Length == 0 || id.Length == 0) continue;
            apps.Add(new SamsungApp(ExtraBase + apps.Count, name, new[] { id }));
        }
        return apps;
    }

    public static IReadOnlyList<SamsungApp> For(string? extraSetting) =>
        Known.Concat(ParseExtra(extraSetting)).ToList();
}
