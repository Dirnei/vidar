using System.Text;
using System.Text.Json;
using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;

namespace Vidar.Communication.Samsung.Tests;

// How the owner arranged a TV's apps: what may be stored, and how it orders what the page gets.
public class SamsungAppLayoutParsingTests
{
    private static SamsungAppEntry App(string id, bool hidden = false) => new(id, "App " + id, null, hidden, null);

    [Fact]
    public void A_layout_is_ordered_ids_and_hidden_ids()
    {
        var layout = SamsungAppLayout.Parse("{\"order\":[\"2\",\"org.tizen.browser\",\"1\"],\"hidden\":[\"1\"]}")!;

        Assert.Equal(new[] { "2", "org.tizen.browser", "1" }, layout.Order);
        Assert.Equal(new[] { "1" }, layout.Hidden);
        Assert.False(layout.IsEmpty);
    }

    [Fact]
    public void Either_part_may_be_missing_and_an_id_named_twice_counts_once()
    {
        Assert.True(SamsungAppLayout.Parse("{}")!.IsEmpty);
        Assert.Equal(new[] { "1", "2" }, SamsungAppLayout.Parse("{\"order\":[\"1\",\"2\",\"1\"]}")!.Order);
        Assert.Equal(new[] { "3" }, SamsungAppLayout.Parse("{\"hidden\":[\"3\"],\"order\":null}")!.Hidden);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[\"1\"]")]
    [InlineData("{\"order\":\"1\"}")]
    [InlineData("{\"order\":[1]}")]
    [InlineData("{\"order\":[\"../../x\"]}")]
    [InlineData("{\"hidden\":[\"a b\"]}")]
    [InlineData("{\"hidden\":[\"<script>\"]}")]
    [InlineData("{\"order\":[\"\"]}")]
    public void Anything_else_is_no_layout(string json) => Assert.Null(SamsungAppLayout.Parse(json));

    [Fact]
    public void More_ids_or_bytes_than_allowed_are_refused()
    {
        string Ids(int count) => string.Join(",", Enumerable.Range(0, count).Select(i => $"\"{i}\""));

        Assert.NotNull(SamsungAppLayout.Parse($"{{\"order\":[{Ids(SamsungAppLayout.MaxIds)}]}}"));
        Assert.Null(SamsungAppLayout.Parse($"{{\"order\":[{Ids(SamsungAppLayout.MaxIds + 1)}]}}"));
        Assert.Null(SamsungAppLayout.Parse($"{{\"hidden\":[{Ids(SamsungAppLayout.MaxIds + 1)}]}}"));
        Assert.Null(SamsungAppLayout.Parse("{\"order\":[]}" + new string(' ', SamsungAppLayout.MaxBytes)));
    }

    [Fact]
    public void What_is_stored_reads_back_the_same()
    {
        var layout = new SamsungAppLayout(new[] { "2", "1" }, new[] { "1" });

        var back = SamsungAppLayout.Parse(layout.ToJson())!;

        Assert.Equal(layout.Order, back.Order);
        Assert.Equal(layout.Hidden, back.Hidden);
    }

    [Fact]
    public void The_settings_key_is_per_tv_and_safe_as_a_field_name()
    {
        Assert.Equal("appLayout_uuid_tv-1_a_b", SamsungAppLayout.SettingsKey("uuid:tv-1.a$b"));
        Assert.NotEqual(SamsungAppLayout.SettingsKey("tv-1"), SamsungAppLayout.SettingsKey("tv-2"));
    }

    [Fact]
    public void Placed_apps_come_first_in_the_owners_order_and_later_ones_after_as_they_came()
    {
        var layout = new SamsungAppLayout(new[] { "3", "gone", "1" }, new[] { "1", "also gone" });

        var arranged = layout.Arrange(new[] { App("1"), App("2"), App("3"), App("4") });

        Assert.Equal(new[] { "3", "1", "2", "4" }, arranged.Select(a => a.Entry.Id));
        Assert.Equal(new[] { false, true, false, false }, arranged.Select(a => a.UserHidden));
    }

    [Fact]
    public void Without_a_layout_nothing_moves_and_nothing_is_hidden()
    {
        var arranged = SamsungAppLayout.Empty.Arrange(new[] { App("1"), App("2", hidden: true) });

        Assert.Equal(new[] { "1", "2" }, arranged.Select(a => a.Entry.Id));
        Assert.All(arranged, a => Assert.False(a.UserHidden));
        Assert.True(arranged[1].Entry.Hidden); // what the TV cannot launch is another matter
    }
}

// Storing the arrangement: the bridge keeps it as one of the plugin's own settings per TV and
// tells the TV's actor, which serves the apps in that order.
public sealed class SamsungAppLayoutStoreTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    private const string Netflix = "3201907018807";
    private const string YouTube = "111299001912";
    private const string Tv = "uuid:tv-1";

    private readonly TestProbe _registry;
    private readonly IActorRef _bridge;

    public SamsungAppLayoutStoreTests() : base(TestConfig, "SamsungAppLayoutStoreTests")
    {
        _registry = CreateTestProbe();
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(_registry);
        registry.Register<DeviceTwinRegion>(CreateTestProbe());
        _bridge = Sys.ActorOf(SamsungBridgeActor.Props(
            _ => Task.FromResult(new SamsungBridgeActor.ProbeResult("h", null, null, "unused"))), "bridge");
        // "no host" is no address at all: the TV's actor fails to connect at once and stays responsive.
        _bridge.Tell(new RegisterDeviceForPolling(Guid.NewGuid(), "samsung", Tv, new(),
            new Dictionary<string, string> { ["host"] = "no host", ["frameTv"] = "false" }));
    }

    private DeviceResourceResult Post(string json, string nativeId = Tv)
    {
        _bridge.Tell(new DeviceResourceRequest(nativeId, "POST", "apps/layout", Encoding.UTF8.GetBytes(json), "application/json"), TestActor);
        return ExpectMsg<DeviceResourceResult>();
    }

    private List<(string Id, bool UserHidden)> Apps()
    {
        _bridge.Tell(new DeviceResourceRequest(Tv, "GET", "apps"), TestActor);
        var result = ExpectMsg<DeviceResourceResult>();
        Assert.Equal(200, result.Status);
        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(result.Body!));
        return doc.RootElement.GetProperty("apps").EnumerateArray()
            .Select(a => (a.GetProperty("id").GetString()!, a.GetProperty("userHidden").GetBoolean())).ToList();
    }

    // Everything the bridge sent the registry that is a settings patch (it also registers itself).
    private UpdatePluginSettings NextPatch() =>
        (UpdatePluginSettings)_registry.FishForMessage(m => m is UpdatePluginSettings, TimeSpan.FromSeconds(3));

    [Fact]
    public void A_layout_is_stored_as_a_setting_of_the_plugin_under_the_tvs_key_and_applied_at_once()
    {
        Assert.Equal((Netflix, false), Apps()[0]);

        var result = Post($"{{\"order\":[\"{YouTube}\",\"{Netflix}\"],\"hidden\":[\"{Netflix}\"]}}");

        Assert.Equal(204, result.Status);
        var patch = NextPatch();
        Assert.Equal("samsung", patch.PluginId);
        Assert.Null(patch.Enabled);  // storing a layout never switches the integration
        var (key, value) = Assert.Single(patch.Set);
        Assert.Equal(SamsungAppLayout.SettingsKey(Tv), key);
        Assert.Equal(new[] { YouTube, Netflix }, SamsungAppLayout.Parse(value)!.Order);

        var apps = Apps();
        Assert.Equal((YouTube, false), apps[0]);
        Assert.Equal((Netflix, true), apps[1]);
        Assert.Equal(SamsungAppCatalog.FirstOffer.Count, apps.Count); // hidden ones are still listed, marked
    }

    [Fact]
    public async Task Storing_a_layout_does_not_restart_the_tvs_actor()
    {
        Apps(); // answered by the TV's actor: it is running
        var child = await Sys.ActorSelection(_bridge.Path / "samsung-device-uuid_tv-1").ResolveOne(TimeSpan.FromSeconds(3));
        Watch(child);

        Assert.Equal(204, Post($"{{\"order\":[\"{YouTube}\"]}}").Status);
        // The host's answer to the patch, as it comes back to the plugin.
        _bridge.Tell(new IntegrationConfigChanged("samsung", true, new Dictionary<string, string>
        {
            [SamsungAppLayout.SettingsKey(Tv)] = $"{{\"order\":[\"{YouTube}\"],\"hidden\":[]}}",
        }));

        ExpectNoMsg(TimeSpan.FromMilliseconds(500)); // no Terminated
        Assert.Equal(YouTube, Apps()[0].Id);
    }

    [Fact]
    public void The_stored_layout_is_applied_when_the_settings_arrive()
    {
        // After a restart the layout comes with the plugin's settings, not from a browser.
        _bridge.Tell(new IntegrationConfigChanged("samsung", true, new Dictionary<string, string>
        {
            [SamsungAppLayout.SettingsKey(Tv)] = $"{{\"order\":[\"{YouTube}\"],\"hidden\":[\"{YouTube}\"]}}",
            [SamsungAppLayout.SettingsKey("another-tv")] = $"{{\"hidden\":[\"{Netflix}\"]}}",
        }));

        var apps = Apps();
        Assert.Equal((YouTube, true), apps[0]);
        Assert.Equal((Netflix, false), apps[1]); // another TV's layout is not this one's
    }

    [Fact]
    public void A_stored_value_that_is_no_layout_counts_as_none()
    {
        _bridge.Tell(new IntegrationConfigChanged("samsung", true, new Dictionary<string, string>
        {
            [SamsungAppLayout.SettingsKey(Tv)] = "{\"order\":[\"../x\"]}",
        }));

        Assert.Equal((Netflix, false), Apps()[0]);
    }

    [Fact]
    public void An_emptied_layout_removes_the_setting()
    {
        Assert.Equal(204, Post("{\"order\":[],\"hidden\":[]}").Status);

        var patch = NextPatch();
        Assert.Empty(patch.Set);
        Assert.Equal(new[] { SamsungAppLayout.SettingsKey(Tv) }, patch.Remove);
    }

    [Theory]
    [InlineData("{\"order\":[\"../../ms\"]}")]
    [InlineData("{\"hidden\":[5]}")]
    [InlineData("nonsense")]
    [InlineData("")]
    public void What_is_no_layout_is_refused_and_not_stored(string body)
    {
        Assert.Equal(400, Post(body).Status);

        Assert.DoesNotContain(_registry.ReceiveWhile(TimeSpan.FromMilliseconds(300), m => m),
            m => m is UpdatePluginSettings);
        Assert.Equal((Netflix, false), Apps()[0]);
    }

    [Fact]
    public void A_body_over_the_limit_is_refused()
    {
        Assert.Equal(400, Post("{\"order\":[]}" + new string(' ', SamsungAppLayout.MaxBytes)).Status);
    }

    [Fact]
    public void Only_post_stores_and_only_for_a_tv_that_is_set_up()
    {
        _bridge.Tell(new DeviceResourceRequest(Tv, "GET", "apps/layout"), TestActor);
        Assert.Equal(405, ExpectMsg<DeviceResourceResult>().Status);
        _bridge.Tell(new DeviceResourceRequest(Tv, "DELETE", "apps/layout"), TestActor);
        Assert.Equal(405, ExpectMsg<DeviceResourceResult>().Status);

        Assert.Equal(404, Post("{\"order\":[\"1\"]}", nativeId: "unknown-tv").Status);
    }
}
