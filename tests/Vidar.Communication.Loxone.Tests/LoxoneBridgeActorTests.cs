using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using Vidar.Communication.Loxone;
using Vidar.Core.Messages;
using Vidar.Core.Sharding;
using PluginRegistry = Vidar.Core.Plugins.PluginRegistry;

namespace Vidar.Communication.Loxone.Tests;

// The bridge's ControlIds reply is the deviceId-routing seam the child actor depends on: once the
// bridge computes each control's stable deviceId via Discover(), it must hand that map back to
// whichever child sent ControlsDiscovered so the child can tag DeviceStateUpdates. This is
// verified here directly (no MQTT involved — LoxoneBridgeActor itself never touches the broker).
public sealed class LoxoneBridgeActorTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://test@127.0.0.1:2552""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    public LoxoneBridgeActorTests() : base(TestConfig, "LoxoneBridgeActorTests") { }

    [Fact]
    public void ControlsDiscovered_RepliesWithControlIds_ForEachSupportedControl()
    {
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(CreateTestProbe());
        registry.Register<DeviceTwinRegion>(CreateTestProbe());

        var bridge = Sys.ActorOf(LoxoneBridgeActor.Props("localhost", 1883, "loxone2mqtt"));

        var structure = new LoxoneStructure(
            "AAA",
            [
                new LoxoneControl("uuid-1", "Kitchen Switch", "Switch", "room-1", []),
                new LoxoneControl("uuid-2", "Unsupported", "UnknownType", "room-1", []),
            ],
            [new LoxoneRoom("room-1", "Kitchen")]);

        bridge.Tell(new ControlsDiscovered("AAA", structure));

        var reply = ExpectMsg<ControlIds>();
        Assert.Equal("AAA", reply.Serial);
        Assert.Single(reply.ByUuid);
        Assert.True(reply.ByUuid.ContainsKey("uuid-1"));
        Assert.NotEqual(Guid.Empty, reply.ByUuid["uuid-1"]);
        Assert.False(reply.ByUuid.ContainsKey("uuid-2")); // unsupported type: no capabilities, skipped
    }

    private TestProbe SubscribeToApplicationStatus()
    {
        var probe = CreateTestProbe();
        var mediator = DistributedPubSub.Get(Sys).Mediator;
        mediator.Tell(new Subscribe("application-status", probe), probe);
        probe.ExpectMsg<SubscribeAck>();
        return probe;
    }

    // A dead Loxone integration used to read healthy end-to-end: device-level health is delegated
    // to _controls, which is only populated from the structure topic — i.e. after a successful
    // connect. With the broker down at startup nothing was ever reported and the bridge kept
    // announcing "running". The child's transport report is what closes that.
    [Fact]
    public void AllMiniserversUnreachable_ReportsPluginUnhealthy()
    {
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(CreateTestProbe());
        registry.Register<DeviceTwinRegion>(CreateTestProbe());
        var statusProbe = SubscribeToApplicationStatus();

        // Port 1 on loopback: nothing listens there, so the real child's MQTT connect fails fast
        // and it tells the bridge for real — this exercises the wiring, not a simulated message.
        var bridge = Sys.ActorOf(LoxoneBridgeActor.Props("127.0.0.1", 1, "loxone2mqtt"));

        bridge.Tell(new PluginRegistered("loxone", true, new Dictionary<string, string>
        {
            ["miniservers"] = """[{"serial":"AAA","host":"192.0.2.10","user":"u","password":"p"}]""",
        }, []));

        var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(
            m => m.ApplicationId == "loxone" && m.Status == "error", TimeSpan.FromSeconds(10));
        Assert.Contains("MQTT broker", update.ErrorMessage);
    }

    [Fact]
    public void DisabledPlugin_TransportEvent_DoesNotOverrideStoppedStatus()
    {
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(CreateTestProbe());
        registry.Register<DeviceTwinRegion>(CreateTestProbe());
        var statusProbe = SubscribeToApplicationStatus();

        var bridge = Sys.ActorOf(LoxoneBridgeActor.Props("127.0.0.1", 1, "loxone2mqtt"));

        bridge.Tell(new PluginRegistered("loxone", false, new Dictionary<string, string>(), []));
        statusProbe.FishForMessage<ApplicationStatusUpdate>(
            m => m.ApplicationId == "loxone" && m.Status == "stopped");

        bridge.Tell(new LoxoneTransportChanged("AAA", false, "MQTT broker disconnected"));

        statusProbe.ExpectNoMsg(TimeSpan.FromMilliseconds(500));
    }

    // LoxoneTransportChanged is edge-triggered: a Miniserver child that's already offline will
    // never re-send it. Without a re-announce on config change, a config save while every
    // Miniserver is still offline wedges the plugin at "running" until a child actually
    // reconnects (mirrors DreoBridgeActor's ReannounceIfAllChildrenOffline).
    [Fact]
    public void AllMiniserversOffline_ConfigChange_RepublishesError()
    {
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(CreateTestProbe());
        registry.Register<DeviceTwinRegion>(CreateTestProbe());
        var statusProbe = SubscribeToApplicationStatus();

        // Port 1 on loopback: nothing listens there, so both children's real MQTT connects fail
        // fast and tell the bridge for real.
        var bridge = Sys.ActorOf(LoxoneBridgeActor.Props("127.0.0.1", 1, "loxone2mqtt"));

        var settings = new Dictionary<string, string>
        {
            ["miniservers"] = """
                [{"serial":"AAA","host":"192.0.2.10","user":"u","password":"p"},
                 {"serial":"BBB","host":"192.0.2.11","user":"u","password":"p"}]
                """,
        };

        bridge.Tell(new PluginRegistered("loxone", true, settings, []));

        statusProbe.FishForMessage<ApplicationStatusUpdate>(
            m => m.ApplicationId == "loxone" && m.Status == "error", TimeSpan.FromSeconds(10));

        // Unrelated config save while both Miniservers are still offline.
        bridge.Tell(new IntegrationConfigChanged("loxone", true, settings));

        var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(
            m => m.ApplicationId == "loxone" && m.Status == "error", TimeSpan.FromSeconds(10));
        Assert.Contains("MQTT broker", update.ErrorMessage);
    }
}
