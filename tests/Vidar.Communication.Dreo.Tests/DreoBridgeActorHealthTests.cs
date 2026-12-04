using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using Vidar.Core.Messages;
using Vidar.Core.Sharding;
using Xunit;
using PluginRegistry = Vidar.Core.Plugins.PluginRegistry;

namespace Vidar.Communication.Dreo.Tests;

// dreo2mqtt pushes device state on change only (no periodic republish cadence to watchdog with
// ExpectDataEvery — see design.md's non-goal on event-driven staleness heuristics), so the
// health signal DreoBridgeActor owns is: can each spawned DreoDeviceActor reach the local MQTT
// broker at all. These tests exercise that aggregation.
public sealed class DreoBridgeActorHealthTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://DreoBridgeActorTests@127.0.0.1:2558""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    public DreoBridgeActorHealthTests() : base(TestConfig, "DreoBridgeActorTests") { }

    private void RegisterProbes(TestProbe pluginRegistry, TestProbe shardProxy)
    {
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(pluginRegistry);
        registry.Register<DeviceTwinRegion>(shardProxy);
    }

    private TestProbe SubscribeToApplicationStatus()
    {
        var probe = CreateTestProbe();
        var mediator = DistributedPubSub.Get(Sys).Mediator;
        mediator.Tell(new Subscribe("application-status", probe), probe);
        probe.ExpectMsg<SubscribeAck>();
        return probe;
    }

    private const string Manifest = """
        [{"serial":"ABC123","model":"DR-HCF001S","name":"Fan"}]
        """;

    [Fact]
    public void SoleChildUnreachable_ReportsPluginUnhealthyWithConcreteReason()
    {
        var pluginRegistry = CreateTestProbe();
        var shardProxy = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);
        var statusProbe = SubscribeToApplicationStatus();

        // Port 1 on loopback: nothing listens there, so the real DreoDeviceActor child's MQTT
        // connect fails fast (connection refused) and it tells the bridge for real — this
        // exercises the actual wiring, not a simulated message.
        var bridge = Sys.ActorOf(DreoBridgeActor.Props("127.0.0.1", 1, "dreo2mqtt"));

        var deviceId = Guid.NewGuid();
        bridge.Tell(new PluginRegistered(
            "dreo",
            true,
            new Dictionary<string, string> { ["account.manifest"] = Manifest },
            [new RegisterDeviceForPolling(deviceId, "dreo", "ABC123", [], new Dictionary<string, string>())]));

        var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(
            m => m.Status == "error", TimeSpan.FromSeconds(10));
        Assert.Contains("MQTT broker", update.ErrorMessage);
    }

    [Fact]
    public void DisabledPlugin_TransportEvent_DoesNotOverrideStoppedStatus()
    {
        var pluginRegistry = CreateTestProbe();
        var shardProxy = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);
        var statusProbe = SubscribeToApplicationStatus();

        var bridge = Sys.ActorOf(DreoBridgeActor.Props("127.0.0.1", 1, "dreo2mqtt"));

        bridge.Tell(new PluginRegistered(
            "dreo", true, new Dictionary<string, string> { ["account.manifest"] = Manifest }, []));
        statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Status == "running");

        bridge.Tell(new IntegrationConfigChanged(
            "dreo", false, new Dictionary<string, string> { ["account.manifest"] = Manifest }));
        statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Status == "stopped");

        // No child exists (zero registrations), so this simulates a stray/late transport event
        // arriving after the plugin was disabled — it must not resurrect "error" or "running".
        bridge.Tell(new DreoDeviceTransportChanged("ABC123", DreoTransport.Offline, "unreachable"));

        statusProbe.ExpectNoMsg(TimeSpan.FromMilliseconds(500));
    }
}
