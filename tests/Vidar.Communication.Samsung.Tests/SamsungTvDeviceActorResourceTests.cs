using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.TestKit.Xunit2;
using Vidar.Communication.Samsung;
using Vidar.Core.Messages;

namespace Vidar.Communication.Samsung.Tests;

// The device actor's part in pictures: it only decides whether the TV has any (a Frame) and hands
// the request to its picture library. Runs with the cluster provider the actor needs to start.
public sealed class SamsungTvDeviceActorResourceTests : TestKit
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

    public SamsungTvDeviceActorResourceTests() : base(TestConfig, "SamsungTvDeviceActorResourceTests") { }

    // Not an address at all: connecting fails at once instead of occupying the actor for the
    // connect timeout, so a request sent right after start is answered right away.
    private static SamsungConfig Cfg(bool frameTv) =>
        new("no host", "dev1", "AA:BB:CC:DD:EE:FF", "tok", "QE32LS03", "The Frame", frameTv);

    [Fact]
    public void A_tv_that_is_no_frame_has_no_resources()
    {
        var actor = Sys.ActorOf(SamsungTvDeviceActor.Props(Cfg(frameTv: false), Guid.NewGuid()));

        actor.Tell(new DeviceResourceRequest("dev1", "GET", "art/pictures"), TestActor);

        var result = ExpectMsg<DeviceResourceResult>();
        Assert.Equal(404, result.Status);
        Assert.Contains("art mode", result.Message);
    }

    [Fact]
    public void A_frame_hands_resource_requests_to_its_picture_library()
    {
        // No TV, so the art channel never opens: the library itself answers that it cannot reach
        // the TV, or refuses what it never allows - both show the request arrived there.
        var actor = Sys.ActorOf(SamsungTvDeviceActor.Props(Cfg(frameTv: true), Guid.NewGuid()));

        actor.Tell(new DeviceResourceRequest("dev1", "GET", "art/pictures"), TestActor);
        Assert.Equal(503, ExpectMsg<DeviceResourceResult>().Status);

        actor.Tell(new DeviceResourceRequest("dev1", "DELETE", "art/pictures/SAM-F0222"), TestActor);
        Assert.Equal(403, ExpectMsg<DeviceResourceResult>().Status);
    }

    [Fact]
    public void Picture_command_is_taken_without_a_connection()
    {
        var actor = Sys.ActorOf(SamsungTvDeviceActor.Props(Cfg(frameTv: true), Guid.NewGuid()));
        Watch(actor);

        actor.Tell(new DeviceCommand(Guid.NewGuid(), "samsung", "dev1", "art_picture", "MY_F0010"));

        ExpectNoMsg(TimeSpan.FromMilliseconds(300)); // neither a reply nor a stopped actor

        // Still alive and answering.
        actor.Tell(new DeviceResourceRequest("dev1", "GET", "art/unknown"), TestActor);
        Assert.Equal(404, ExpectMsg<DeviceResourceResult>().Status);
    }
}
