using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Akka.Actor;
using Akka.TestKit.Xunit2;
using Vidar.Communication.Samsung;
using Vidar.Core.Messages;
using static Vidar.Communication.Samsung.Tests.SamsungInstalledAppsTests;

namespace Vidar.Communication.Samsung.Tests;

// The apps of a TV against a stand-in for its remote-control channel that records what is sent.
public sealed class SamsungAppLibraryActorTests : TestKit
{
    private sealed class FakeChannel : ISamsungArtChannel
    {
        public BlockingCollection<JsonElement> Sent { get; } = new();
        public bool IsOpen { get; set; } = true;

        public Task SendAsync(string json)
        {
            using var doc = JsonDocument.Parse(json);
            Sent.Add(doc.RootElement.GetProperty("params").Clone());
            return Task.CompletedTask;
        }

        /// <summary>The next request for that event the actor sent (others before it are skipped).</summary>
        public JsonElement Next(string ev)
        {
            while (Sent.TryTake(out var sent, TimeSpan.FromSeconds(3)))
                if (sent.GetProperty("event").GetString() == ev) return sent;
            throw new Xunit.Sdk.XunitException($"No '{ev}' request was sent");
        }

        public void ExpectNone(string ev)
        {
            while (Sent.TryTake(out var sent, TimeSpan.FromMilliseconds(300)))
                Assert.NotEqual(ev, sent.GetProperty("event").GetString());
        }
    }

    private const string Greeting = "{\"event\":\"ms.channel.connect\",\"data\":{\"id\":\"c1\"}}";
    private const string YouTube = "111299001912";

    private static readonly string TvList = ListAnswer(
        (YouTube, 2, "YouTube"), ("3202302030097", 2, "Crunchyroll"), ("org.tizen.browser", 4, "Internet"));

    private readonly FakeChannel _channel = new();

    private IActorRef Library(string? extraApps = null, TimeSpan? timeout = null) =>
        Sys.ActorOf(SamsungAppLibraryActor.Props("TV", extraApps, timeout));

    // A library whose TV has greeted and answered the list request.
    private IActorRef LibraryWithList()
    {
        var library = Library();
        library.Tell(new SamsungAppLibraryActor.ChannelOpened(_channel));
        library.Tell(new SamsungAppLibraryActor.Frame(Greeting));
        _channel.Next("ed.installedApp.get");
        library.Tell(new SamsungAppLibraryActor.Frame(TvList));
        return library;
    }

    private JsonElement Apps(IActorRef library)
    {
        library.Tell(new DeviceResourceRequest("dev1", "GET", "apps"), TestActor);
        var result = ExpectMsg<DeviceResourceResult>();
        Assert.Equal(200, result.Status);
        Assert.Equal("application/json", result.ContentType);
        Assert.Equal(0, result.MaxAgeSeconds);
        return JsonDocument.Parse(Encoding.UTF8.GetString(result.Body!)).RootElement;
    }

    private static List<string> Names(JsonElement apps) =>
        apps.GetProperty("apps").EnumerateArray().Select(a => a.GetProperty("name").GetString()!).ToList();

    private DeviceResourceResult Icon(IActorRef library, string path, byte[]? deliver = null)
    {
        library.Tell(new DeviceResourceRequest("dev1", "GET", path), TestActor);
        if (deliver is not null)
        {
            var asked = _channel.Next("ed.apps.icon").GetProperty("data").GetProperty("iconPath").GetString()!;
            library.Tell(new SamsungAppLibraryActor.Frame(IconAnswer(asked, deliver)));
        }
        return ExpectMsg<DeviceResourceResult>();
    }

    [Fact]
    public void The_list_is_asked_for_once_the_tv_has_greeted_whichever_comes_first()
    {
        var library = Library();
        library.Tell(new SamsungAppLibraryActor.ChannelOpened(_channel));
        _channel.ExpectNone("ed.installedApp.get"); // not before the greeting: the TV would drop it
        library.Tell(new SamsungAppLibraryActor.Frame(Greeting));
        _channel.Next("ed.installedApp.get");

        // The greeting can be handed over before the channel itself.
        var other = new FakeChannel();
        var second = Library();
        second.Tell(new SamsungAppLibraryActor.Frame(Greeting));
        second.Tell(new SamsungAppLibraryActor.ChannelOpened(other));
        other.Next("ed.installedApp.get");
    }

    [Fact]
    public void The_tv_list_is_served_in_display_order_with_the_non_store_entry_hidden()
    {
        var apps = Apps(LibraryWithList());

        Assert.Equal("tv", apps.GetProperty("source").GetString());
        Assert.False(apps.GetProperty("refreshing").GetBoolean());
        Assert.Equal(new[] { "YouTube", "Crunchyroll", "Internet" }, Names(apps));
        var entries = apps.GetProperty("apps").EnumerateArray().ToList();
        Assert.Equal(YouTube, entries[0].GetProperty("id").GetString());
        Assert.Equal(1, entries[0].GetProperty("option").GetInt32());
        Assert.Equal(JsonValueKind.Null, entries[1].GetProperty("option").ValueKind);
        Assert.Equal(new[] { false, false, true }, entries.Select(e => e.GetProperty("hidden").GetBoolean()));
        Assert.All(entries, e => Assert.Equal("", e.GetProperty("icon").GetString())); // there, not fetched yet
    }

    [Fact]
    public void A_tv_that_does_not_answer_keeps_the_probed_apps_and_the_extra_ones()
    {
        var library = Library("My App=999", TimeSpan.FromMilliseconds(150));
        library.Tell(new SamsungAppLibraryActor.Probed(new List<(int, string, string)> { (1, "YouTube", YouTube) }));
        library.Tell(new SamsungAppLibraryActor.ChannelOpened(_channel));
        library.Tell(new SamsungAppLibraryActor.Frame(Greeting));
        _channel.Next("ed.installedApp.get");

        var waiting = Apps(library);
        Assert.True(waiting.GetProperty("refreshing").GetBoolean());

        AwaitAssert(() =>
        {
            var apps = Apps(library);
            Assert.False(apps.GetProperty("refreshing").GetBoolean());
            Assert.Equal("probe", apps.GetProperty("source").GetString());
            Assert.Equal(new[] { "YouTube", "My App" }, Names(apps));
            Assert.All(apps.GetProperty("apps").EnumerateArray(),
                a => Assert.Equal(JsonValueKind.Null, a.GetProperty("icon").ValueKind));
        }, TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void A_late_list_is_still_taken()
    {
        var library = Library(timeout: TimeSpan.FromMilliseconds(100));
        library.Tell(new SamsungAppLibraryActor.ChannelOpened(_channel));
        library.Tell(new SamsungAppLibraryActor.Frame(Greeting));
        _channel.Next("ed.installedApp.get");
        AwaitAssert(() => Assert.False(Apps(library).GetProperty("refreshing").GetBoolean()), TimeSpan.FromSeconds(3));

        library.Tell(new SamsungAppLibraryActor.Frame(TvList));

        Assert.Equal("tv", Apps(library).GetProperty("source").GetString());
    }

    [Fact]
    public void Without_any_answer_the_built_in_first_offer_is_served_and_nothing_is_asked_while_disconnected()
    {
        var apps = Apps(Library());

        Assert.Equal("builtin", apps.GetProperty("source").GetString());
        Assert.Equal(SamsungAppCatalog.FirstOffer.Select(a => a.Name), Names(apps));
        Assert.False(apps.GetProperty("refreshing").GetBoolean());
    }

    [Fact]
    public void Reading_the_apps_asks_a_tv_again_that_gave_no_list_but_not_every_time()
    {
        var library = Library(timeout: TimeSpan.FromMilliseconds(100));
        library.Tell(new SamsungAppLibraryActor.ChannelOpened(_channel));
        // No greeting seen (so nothing was asked yet): the page reading the apps asks.
        Assert.True(Apps(library).GetProperty("refreshing").GetBoolean());
        _channel.Next("ed.installedApp.get");

        AwaitAssert(() => Assert.False(Apps(library).GetProperty("refreshing").GetBoolean()), TimeSpan.FromSeconds(3));
        _channel.ExpectNone("ed.installedApp.get"); // asked moments ago: not again yet
    }

    [Fact]
    public void An_icon_is_fetched_from_the_tv_by_the_path_the_tv_listed_and_served_as_an_image()
    {
        var library = LibraryWithList();

        library.Tell(new DeviceResourceRequest("dev1", "GET", $"apps/icons/{YouTube}"), TestActor);
        var asked = _channel.Next("ed.apps.icon");
        Assert.Equal(IconPath(YouTube), asked.GetProperty("data").GetProperty("iconPath").GetString());
        Assert.Equal("host", asked.GetProperty("to").GetString());
        library.Tell(new SamsungAppLibraryActor.Frame(IconAnswer(IconPath(YouTube), Png)));

        var result = ExpectMsg<DeviceResourceResult>();
        Assert.Equal(200, result.Status);
        Assert.Equal("image/png", result.ContentType);
        Assert.Equal(Png, result.Body);
        Assert.Equal(0, result.MaxAgeSeconds); // an address without the content version is not kept
    }

    [Fact]
    public void A_fetched_icon_is_listed_with_its_version_and_kept_by_the_browser_under_that_address_only()
    {
        var library = LibraryWithList();
        Icon(library, $"apps/icons/{YouTube}", deliver: Png);

        var version = Apps(library).GetProperty("apps").EnumerateArray()
            .Single(a => a.GetProperty("id").GetString() == YouTube).GetProperty("icon").GetString()!;
        Assert.Equal(SamsungInstalledApps.ContentVersion(Png), version);

        var versioned = Icon(library, $"apps/icons/{YouTube}/{version}");
        Assert.Equal(Png, versioned.Body);
        Assert.True(versioned.MaxAgeSeconds >= 24 * 60 * 60);

        Assert.Equal(0, Icon(library, $"apps/icons/{YouTube}/0123456789ab").MaxAgeSeconds); // another content's address
        _channel.ExpectNone("ed.apps.icon"); // all from memory
    }

    [Fact]
    public void Several_askers_of_one_icon_cause_one_request()
    {
        var library = LibraryWithList();
        library.Tell(new DeviceResourceRequest("dev1", "GET", $"apps/icons/{YouTube}"), TestActor);
        library.Tell(new DeviceResourceRequest("dev1", "GET", $"apps/icons/{YouTube}"), TestActor);
        _channel.Next("ed.apps.icon");
        _channel.ExpectNone("ed.apps.icon");

        library.Tell(new SamsungAppLibraryActor.Frame(IconAnswer(IconPath(YouTube), Png)));

        Assert.Equal(200, ExpectMsg<DeviceResourceResult>().Status);
        Assert.Equal(200, ExpectMsg<DeviceResourceResult>().Status);
    }

    [Fact]
    public void What_the_tv_delivers_that_is_no_image_is_not_served()
    {
        var library = LibraryWithList();

        Assert.Equal(502, Icon(library, $"apps/icons/{YouTube}", deliver: "<svg/>"u8.ToArray()).Status);

        // Remembered: the TV is not asked again, and the list says there is no icon.
        Assert.Equal(404, Icon(library, $"apps/icons/{YouTube}").Status);
        _channel.ExpectNone("ed.apps.icon");
        Assert.Equal(JsonValueKind.Null, Apps(library).GetProperty("apps").EnumerateArray()
            .Single(a => a.GetProperty("id").GetString() == YouTube).GetProperty("icon").ValueKind);
    }

    [Fact]
    public void An_icon_the_tv_does_not_deliver_in_time_fails()
    {
        var library = Library(timeout: TimeSpan.FromMilliseconds(150));
        library.Tell(new SamsungAppLibraryActor.ChannelOpened(_channel));
        library.Tell(new SamsungAppLibraryActor.Frame(TvList));

        Assert.Equal(504, Icon(library, $"apps/icons/{YouTube}").Status);
    }

    [Fact]
    public void An_icon_of_an_app_the_tv_did_not_list_does_not_exist()
    {
        var library = LibraryWithList();

        Assert.Equal(404, Icon(library, "apps/icons/999").Status);
        // A path is never taken from the asker.
        Assert.Equal(404, Icon(library, "apps/icons/..").Status);
        _channel.ExpectNone("ed.apps.icon");
    }

    [Fact]
    public void A_lost_connection_fails_waiting_icons_and_later_ones_until_it_is_back()
    {
        var library = LibraryWithList();
        library.Tell(new DeviceResourceRequest("dev1", "GET", $"apps/icons/{YouTube}"), TestActor);
        _channel.Next("ed.apps.icon");

        library.Tell(SamsungAppLibraryActor.ChannelClosed.Instance);

        Assert.Equal(503, ExpectMsg<DeviceResourceResult>().Status);
        Assert.Equal(503, Icon(library, $"apps/icons/{YouTube}").Status);
        Assert.Equal("tv", Apps(library).GetProperty("source").GetString()); // the list itself stays known
    }

    [Fact]
    public void An_unsolicited_icon_is_not_kept()
    {
        var library = LibraryWithList();

        library.Tell(new SamsungAppLibraryActor.Frame(IconAnswer(IconPath(YouTube), Png)));

        Assert.Equal("", Apps(library).GetProperty("apps").EnumerateArray()
            .Single(a => a.GetProperty("id").GetString() == YouTube).GetProperty("icon").GetString());
    }

    [Theory]
    [InlineData("POST", "apps", 405)]
    [InlineData("DELETE", "apps/icons/111299001912", 405)]
    [InlineData("GET", "apps/unknown", 404)]
    [InlineData("GET", "apps/icons", 404)]
    [InlineData("GET", "apps/icons/1/2/3", 404)]
    public void Anything_else_is_refused(string method, string path, int status)
    {
        Library().Tell(new DeviceResourceRequest("dev1", method, path), TestActor);

        Assert.Equal(status, ExpectMsg<DeviceResourceResult>().Status);
    }
}
