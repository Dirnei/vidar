using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using Vidar.Core.Messages;
using Vidar.Core.Sharding;

namespace Vidar.Communication.Bambu.Tests;

/// <summary>
/// Covers task 4.4 (device-health-visibility): each Bambu printer's own direct local MQTT
/// connection must report that printer's device unhealthy/healthy around connect failures,
/// mid-session drops, and reconnects - edge-triggered so retries don't spam the twin.
/// </summary>
public sealed class BambuDeviceActorHealthTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://BambuDeviceActorHealthTests@127.0.0.1:2564""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    public BambuDeviceActorHealthTests() : base(TestConfig, "BambuDeviceActorHealthTests") { }

    private TestProbe RegisterShardProxy()
    {
        var probe = CreateTestProbe();
        ActorRegistry.For(Sys).Register<DeviceTwinRegion>(probe);
        return probe;
    }

    [Fact]
    public void FailedConnect_ReportsDeviceUnhealthyWithConcreteReason()
    {
        var shardProxy = RegisterShardProxy();
        var deviceId = Guid.NewGuid();
        // 127.0.0.1:8883 is not listening in the test env: PreStart's initial Connect fails
        // fast with a real connection-refused exception, exercising ConnectAsync's catch path.
        var cfg = new BambuConfig("127.0.0.1", "SER-HEALTH-1", "code", "BL-P001", "Test");

        Sys.ActorOf(BambuDeviceActor.Props(cfg, deviceId));

        var msg = shardProxy.FishForMessage<DeviceUnhealthy>(
            m => m.DeviceId == deviceId, TimeSpan.FromSeconds(20));

        Assert.StartsWith("cannot connect:", msg.Reason);
        Assert.False(string.IsNullOrWhiteSpace(msg.Reason));
    }

    [Fact]
    public void RepeatedFailedConnects_DoNotSpamDeviceUnhealthy()
    {
        var shardProxy = RegisterShardProxy();
        var deviceId = Guid.NewGuid();
        var cfg = new BambuConfig("127.0.0.1", "SER-HEALTH-2", "code", "BL-P001", "Test");

        var actor = Sys.ActorOf(BambuDeviceActor.Props(cfg, deviceId));

        // First failure (from PreStart's own Connect) reports unhealthy once.
        shardProxy.FishForMessage<DeviceUnhealthy>(m => m.DeviceId == deviceId, TimeSpan.FromSeconds(20));

        // Force a second connect attempt immediately (bypassing the 15s ReconnectDelay timer)
        // to prove the same failure episode does not report a second DeviceUnhealthy.
        actor.Tell(BambuDeviceActor.Connect.Instance, TestActor);

        shardProxy.ExpectNoMsg(TimeSpan.FromSeconds(3));
    }
}
