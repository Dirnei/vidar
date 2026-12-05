using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.TestKit.Xunit2;
using Vidar.Communication.Samsung;
using Vidar.Core.Messages;

namespace Vidar.Communication.Samsung.Tests;

// Launching apps through the device actor, against a stand-in for the TV's REST interface, and
// the device actor's part in the app resources (it hands them to its app library).
public sealed class SamsungTvDeviceActorAppTests : TestKit
{
    // Records the launches (POST on the applications endpoint); everything else the actor asks
    // over HTTP (power poll, UPnP) is answered "not found".
    private sealed class FakeTv : HttpMessageHandler
    {
        public BlockingCollection<string> Launches { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            if (request.Method == HttpMethod.Post && uri.Port == 8001
                && uri.AbsolutePath.StartsWith("/api/v2/applications/", StringComparison.Ordinal))
            {
                Launches.Add(uri.AbsolutePath["/api/v2/applications/".Length..]);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    // The actor needs the cluster provider to start (as in SamsungTvDeviceActorResourceTests).
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    public SamsungTvDeviceActorAppTests() : base(TestConfig, "SamsungTvDeviceActorAppTests") { }

    private readonly FakeTv _tv = new();

    // No address a socket can connect to: connecting fails at once instead of occupying the actor
    // for the connect timeout. HTTP goes to the stand-in.
    private IActorRef Tv(string extraApps = "") =>
        Sys.ActorOf(SamsungTvDeviceActor.Props(
            new SamsungConfig("0.0.0.0", "dev1", "AA:BB:CC:DD:EE:FF", "tok", "UE55", "Living Room TV", false, extraApps),
            Guid.NewGuid(), null, null, _tv));

    private static DeviceCommand Command(string key, Vidar.Core.Wire.CapabilityValue value) =>
        new(Guid.NewGuid(), "samsung", "dev1", key, value);

    private string NextLaunch() =>
        _tv.Launches.TryTake(out var id, TimeSpan.FromSeconds(3))
            ? id
            : throw new Xunit.Sdk.XunitException("No app was launched");

    [Fact]
    public void Launch_by_id_posts_that_id_to_the_tv()
    {
        Tv().Tell(Command("app_launch_id", "3202302030097"));

        Assert.Equal("3202302030097", NextLaunch());
    }

    [Fact]
    public void Stored_numeric_app_launch_values_still_launch_the_same_apps()
    {
        var tv = Tv("My App=999");

        // The option values automations hold: positions in the built-in list, extras from 1000.
        tv.Tell(Command("app_launch", 0));
        Assert.Equal("3201907018807", NextLaunch()); // Netflix
        tv.Tell(Command("app_launch", 1));
        Assert.Equal("111299001912", NextLaunch());  // YouTube
        tv.Tell(Command("app_launch", 6d));
        Assert.Equal("3201512006963", NextLaunch()); // Plex
    }

    [Theory]
    [InlineData("../../ms/1.0")]
    [InlineData("1?x")]
    [InlineData("")]
    [InlineData("   ")]
    public void Launch_by_something_that_is_no_app_id_sends_nothing(string value)
    {
        var tv = Tv();

        tv.Tell(Command("app_launch_id", value));
        tv.Tell(Command("app_launch_id", 5)); // not a text either

        Assert.False(_tv.Launches.TryTake(out _, TimeSpan.FromMilliseconds(400)));
    }

    [Fact]
    public void An_app_the_owner_hid_on_the_page_is_still_launched_by_a_command()
    {
        var tv = Tv();
        tv.Tell(new SamsungAppLibraryActor.LayoutChanged(
            new SamsungAppLayout(new[] { "3201512006963" }, new[] { "111299001912", "3202302030097" })));

        tv.Tell(Command("app_launch", 1));
        Assert.Equal("111299001912", NextLaunch());
        tv.Tell(Command("app_launch_id", "3202302030097"));
        Assert.Equal("3202302030097", NextLaunch());
    }

    [Fact]
    public void App_resources_are_served_by_a_tv_that_is_no_frame()
    {
        var tv = Tv("My App=999");

        tv.Tell(new DeviceResourceRequest("dev1", "GET", "apps"), TestActor);

        var result = ExpectMsg<DeviceResourceResult>();
        Assert.Equal(200, result.Status);
        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(result.Body!));
        Assert.Contains(doc.RootElement.GetProperty("apps").EnumerateArray(),
            a => a.GetProperty("id").GetString() == "999" && a.GetProperty("name").GetString() == "My App");

        tv.Tell(new DeviceResourceRequest("dev1", "GET", "apps/icons/999"), TestActor);
        Assert.Equal(404, ExpectMsg<DeviceResourceResult>().Status);

        // Pictures stay what only a Frame has.
        tv.Tell(new DeviceResourceRequest("dev1", "GET", "art/pictures"), TestActor);
        Assert.Equal(404, ExpectMsg<DeviceResourceResult>().Status);
    }
}
