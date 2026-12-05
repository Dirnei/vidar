using System.Text.Json;
using Vidar.Communication.Samsung;

namespace Vidar.Communication.Samsung.Tests;

// The installed-app answers of the remote-control channel, as recorded from a 2017 Q7, and how
// the TV's list, the probe result and the extra apps become the list the page shows.
public class SamsungInstalledAppsTests
{
    public static string ListAnswer(params (string Id, int Type, string Name)[] apps) =>
        JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["event"] = "ed.installedApp.get",
            ["from"] = "host",
            ["data"] = new Dictionary<string, object>
            {
                ["data"] = apps.Select(a => new Dictionary<string, object>
                {
                    ["appId"] = a.Id,
                    ["app_type"] = a.Type,
                    ["icon"] = IconPath(a.Id),
                    ["is_lock"] = 0,
                    ["name"] = a.Name,
                }).ToList(),
            },
        });

    public static string IconPath(string appId) =>
        $"/opt/share/webappservice/apps_icon/FirstScreen/{appId}/250x250.png";

    public static string IconAnswer(string iconPath, byte[] image) =>
        JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["event"] = "ed.apps.icon",
            ["from"] = "host",
            ["data"] = new Dictionary<string, string>
            {
                ["iconPath"] = iconPath,
                ["imageBase64"] = Convert.ToBase64String(image),
            },
        });

    public static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    // The entries the Q7 gave that matter: a built-in id, an older built-in id, a known app under
    // an id the plugin does not know, a tagline name, an unknown app, and the one that is no store app.
    private static readonly string Q7 = ListAnswer(
        ("3202302030097", 2, "Crunchyroll"),
        ("111299001912", 2, "YouTube"),
        ("org.tizen.browser", 4, "Internet"),
        ("11101200001", 2, "Netflix"),
        ("3202106024097", 2, "Apple TV"),
        ("3201606009684", 2, "Spotify – Musik und Podcasts"),
        ("3201804016033", 2, "waipu.tv – Live TV-Streaming"));

    private static IReadOnlyList<SamsungInstalledApp> Q7Apps => ((SamsungAppList)SamsungInstalledApps.Parse(Q7)!).Apps;

    [Fact]
    public void Requests_are_channel_emits_to_the_host()
    {
        using var list = JsonDocument.Parse(SamsungInstalledApps.ListRequest());
        Assert.Equal("ms.channel.emit", list.RootElement.GetProperty("method").GetString());
        Assert.Equal("ed.installedApp.get", list.RootElement.GetProperty("params").GetProperty("event").GetString());
        Assert.Equal("host", list.RootElement.GetProperty("params").GetProperty("to").GetString());

        using var icon = JsonDocument.Parse(SamsungInstalledApps.IconRequest("/a \"b\"/250x250.png"));
        var p = icon.RootElement.GetProperty("params");
        Assert.Equal("ed.apps.icon", p.GetProperty("event").GetString());
        Assert.Equal("/a \"b\"/250x250.png", p.GetProperty("data").GetProperty("iconPath").GetString());
    }

    [Fact]
    public void List_answer_parses_to_apps_with_id_name_and_icon_path()
    {
        var apps = Q7Apps;

        Assert.Equal(7, apps.Count);
        Assert.Equal(new SamsungInstalledApp("111299001912", "YouTube", IconPath("111299001912")), apps[1]);
        Assert.Contains(apps, a => a.AppId == "org.tizen.browser");
    }

    [Fact]
    public void An_app_listed_twice_is_taken_once_and_one_without_id_not_at_all()
    {
        var json = ListAnswer(("1", 2, "A"), ("1", 2, "A again"), ("", 2, "No id"));

        Assert.Equal(new[] { "A" }, ((SamsungAppList)SamsungInstalledApps.Parse(json)!).Apps.Select(a => a.Name));
    }

    [Fact]
    public void Icon_answer_parses_to_path_and_bytes()
    {
        var icon = Assert.IsType<SamsungAppIcon>(SamsungInstalledApps.Parse(IconAnswer("/p/250x250.png", Png)));

        Assert.Equal("/p/250x250.png", icon.IconPath);
        Assert.Equal(Png, icon.Image);
    }

    [Fact]
    public void Icon_answer_with_broken_data_is_an_icon_without_image()
    {
        var json = "{\"event\":\"ed.apps.icon\",\"data\":{\"iconPath\":\"/p\",\"imageBase64\":\"***\"}}";

        Assert.Empty(Assert.IsType<SamsungAppIcon>(SamsungInstalledApps.Parse(json)).Image);
    }

    [Theory]
    [InlineData("{\"event\":\"ms.channel.connect\",\"data\":{\"id\":\"x\"}}", true)]
    [InlineData("{\"event\":\"ms.channel.clientConnect\"}", false)]
    [InlineData("{\"event\":\"ed.installedApp.get\",\"data\":\"nothing\"}", false)]
    [InlineData("not json", false)]
    [InlineData("[]", false)]
    public void Other_frames_are_ignored_and_the_greeting_is_recognised(string json, bool ready)
    {
        var parsed = SamsungInstalledApps.Parse(json);

        if (ready) Assert.IsType<SamsungChannelReady>(parsed);
        else Assert.Null(parsed);
    }

    [Fact]
    public void Image_type_is_told_by_the_first_bytes()
    {
        Assert.Equal("image/png", SamsungInstalledApps.ImageType(Png));
        Assert.Equal("image/jpeg", SamsungInstalledApps.ImageType([0xFF, 0xD8, 0xFF, 0xE0, 0]));
        Assert.Null(SamsungInstalledApps.ImageType("<svg onload=alert(1)>"u8.ToArray()));
        Assert.Null(SamsungInstalledApps.ImageType([]));
    }

    [Fact]
    public void Content_version_changes_with_the_content()
    {
        Assert.Equal(SamsungInstalledApps.ContentVersion(Png), SamsungInstalledApps.ContentVersion(Png.ToArray()));
        Assert.NotEqual(SamsungInstalledApps.ContentVersion(Png), SamsungInstalledApps.ContentVersion([.. Png, 5]));
        Assert.Matches("^[0-9a-f]{12}$", SamsungInstalledApps.ContentVersion(Png));
    }

    [Theory]
    [InlineData("111299001912", true)]
    [InlineData("org.tizen.browser", true)]
    [InlineData("Ab_c-1.2", true)]
    [InlineData("", false)]
    [InlineData("..", false)]
    [InlineData("1/../../ms/1.0", false)]
    [InlineData("1?x=1", false)]
    [InlineData("1 2", false)]
    [InlineData("1%2F2", false)]
    [InlineData("ünïcode", false)]
    public void Only_a_plain_id_can_be_launched(string value, bool ok) =>
        Assert.Equal(ok, SamsungInstalledApps.IsAppId(value));

    [Fact]
    public void An_overlong_id_is_refused() =>
        Assert.False(SamsungInstalledApps.IsAppId(new string('1', 101)));

    [Fact]
    public void The_tv_list_is_the_truth_well_known_apps_first_then_by_name()
    {
        var entries = SamsungInstalledApps.Merge(Q7Apps, probed: null, extras: []);

        Assert.Equal(
            new[] { "Netflix", "YouTube", "Spotify – Musik und Podcasts", "Apple TV", "Crunchyroll", "Internet", "waipu.tv – Live TV-Streaming" },
            entries.Select(e => e.Name));
        Assert.All(entries, e => Assert.NotNull(e.IconPath));
    }

    [Fact]
    public void Entries_carry_the_numeric_option_of_built_in_ids_only()
    {
        var entries = SamsungInstalledApps.Merge(Q7Apps, null, []).ToDictionary(e => e.Id);

        Assert.Equal(1, entries["111299001912"].Option);  // YouTube
        Assert.Equal(0, entries["11101200001"].Option);   // Netflix under its older id
        Assert.Null(entries["3202106024097"].Option);     // Apple TV under an id the plugin does not know
        Assert.Null(entries["3202302030097"].Option);     // Crunchyroll
    }

    [Fact]
    public void Only_the_entry_that_is_no_store_app_is_hidden()
    {
        var entries = SamsungInstalledApps.Merge(Q7Apps, null, []);

        Assert.Equal(new[] { "org.tizen.browser" }, entries.Where(e => e.Hidden).Select(e => e.Id));
    }

    [Fact]
    public void Without_a_tv_list_the_probed_apps_are_offered_without_icons()
    {
        var probed = new List<(int, string, string)> { (1, "YouTube", "111299001912"), (0, "Netflix", "11101200001") };

        var entries = SamsungInstalledApps.Merge(null, probed, []);

        Assert.Equal(new[] { "Netflix", "YouTube" }, entries.Select(e => e.Name));
        Assert.Equal(new int?[] { 0, 1 }, entries.Select(e => e.Option));
        Assert.All(entries, e => Assert.Null(e.IconPath));
    }

    [Fact]
    public void An_empty_tv_list_does_not_replace_the_probe_result()
    {
        var probed = new List<(int, string, string)> { (1, "YouTube", "111299001912") };

        Assert.Single(SamsungInstalledApps.Merge([], probed, []));
    }

    [Fact]
    public void Before_any_answer_the_first_offer_is_shown()
    {
        var entries = SamsungInstalledApps.Merge(null, null, []);

        Assert.Equal(SamsungAppCatalog.FirstOffer.Select(a => a.AppId), entries.Select(e => e.Id));
    }

    [Fact]
    public void A_well_known_app_added_as_an_extra_keeps_its_well_known_place_and_its_extra_option()
    {
        // What the Q7's owner did before the TV's list was read: Apple TV under this model's id.
        var extras = SamsungAppCatalog.ParseExtra("waipu.tv=3201804016033, Apple TV=3202106024097");

        var entries = SamsungInstalledApps.Merge(Q7Apps, null, extras);

        Assert.Equal(
            new[] { "Netflix", "YouTube", "Spotify – Musik und Podcasts", "Apple TV", "waipu.tv – Live TV-Streaming", "Crunchyroll", "Internet" },
            entries.Select(e => e.Name));
        Assert.Equal(SamsungAppCatalog.ExtraBase + 1, entries.Single(e => e.Name == "Apple TV").Option);
    }

    [Fact]
    public void Extra_apps_are_merged_in_either_case_after_the_well_known_ones()
    {
        var extras = SamsungAppCatalog.ParseExtra("My App=999, YouTube again=111299001912");

        var fromTv = SamsungInstalledApps.Merge(Q7Apps, null, extras);
        var mine = fromTv.Single(e => e.Id == "999");
        Assert.Equal(("My App", SamsungAppCatalog.ExtraBase, (string?)null), (mine.Name, mine.Option!.Value, mine.IconPath));
        Assert.Equal(4, fromTv.ToList().IndexOf(mine));          // after Apple TV, before Crunchyroll
        Assert.Single(fromTv, e => e.Id == "111299001912");      // the TV's entry, not a second one
        Assert.Equal("YouTube", fromTv.Single(e => e.Id == "111299001912").Name);

        var probed = new List<(int, string, string)> { (1, "YouTube", "111299001912") };
        Assert.Equal(new[] { "YouTube", "My App" }, SamsungInstalledApps.Merge(null, probed, extras).Select(e => e.Name));
    }
}
