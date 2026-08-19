using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;

namespace Vidar.Communication.Ecowitt.Tests;

/// <summary>
/// Covers task 4.2 (device-health-visibility): the Ecowitt bridge must report plugin
/// health honestly around its MQTT connect cycle and disarm the data-freshness watchdog
/// when the integration is disabled.
/// </summary>
public sealed class EcowittBridgeActorHealthTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://EcowittBridgeActorHealthTests@127.0.0.1:2560""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    public EcowittBridgeActorHealthTests() : base(TestConfig, "EcowittBridgeActorHealthTests")
    {
    }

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
        mediator.Tell(new Subscribe("application-status", probe.Ref), probe.Ref);
        probe.ExpectMsg<SubscribeAck>();
        return probe;
    }

    // localhost:1 is not listening in the test env — the initial connect attempt fails fast
    // with a real connection-refused exception, exercising the same path ConnectAsync's catch
    // block hits against a genuinely unreachable broker.
    private static Dictionary<string, string> UnreachableSettings(string staleAfterSeconds = "300") => new()
    {
        ["mqttHost"] = "127.0.0.1",
        ["mqttPort"] = "1",
        ["topic"] = "ecowitt",
        ["staleAfterSeconds"] = staleAfterSeconds,
    };

    [Fact]
    public void EnabledConfig_WithUnreachableBroker_ReportsUnhealthyWithConcreteMessage()
    {
        var pluginRegistry = CreateTestProbe();
        var shardProxy = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);
        var statusProbe = SubscribeToApplicationStatus();

        var bridge = Sys.ActorOf(EcowittBridgeActor.Props(), "ecowitt-health-1");
        Watch(bridge);

        bridge.Tell(new PluginRegistered("ecowitt", true, UnreachableSettings(), []), TestActor);

        var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(
            m => m.Status == "error", TimeSpan.FromSeconds(10));

        Assert.False(string.IsNullOrWhiteSpace(update.ErrorMessage));
        Assert.DoesNotContain("no data received", update.ErrorMessage);

        // Must survive the failed-connect path — no Terminated on the watcher.
        ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    [Fact]
    public void NoDataWithinWatchdogWindow_ReportsNoDataError()
    {
        var pluginRegistry = CreateTestProbe();
        var shardProxy = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);
        var statusProbe = SubscribeToApplicationStatus();

        var bridge = Sys.ActorOf(EcowittBridgeActor.Props(), "ecowitt-health-2");

        // staleAfterSeconds=1 arms ExpectDataEvery(1s); the watchdog trips at 3x = 3s since no
        // PayloadReceived (hence no ReportState/DataReceived) ever reaches this actor.
        bridge.Tell(new PluginRegistered("ecowitt", true, UnreachableSettings("1"), []), TestActor);

        // First: the failed-connect error (unreachable broker).
        statusProbe.FishForMessage<ApplicationStatusUpdate>(
            m => m.Status == "error", TimeSpan.FromSeconds(10));

        // Then: the data-freshness watchdog trips because the station never reported.
        var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(
            m => m.Status == "error" && m.ErrorMessage != null && m.ErrorMessage.Contains("no data received"),
            TimeSpan.FromSeconds(8));

        Assert.Contains("no data received", update.ErrorMessage);
    }

    [Fact]
    public void DisablingAfterFailure_StopsTheDataWatchdog_NoSpuriousNoDataError()
    {
        var pluginRegistry = CreateTestProbe();
        var shardProxy = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);
        var statusProbe = SubscribeToApplicationStatus();

        var bridge = Sys.ActorOf(EcowittBridgeActor.Props(), "ecowitt-health-3");

        // staleAfterSeconds=2 arms ExpectDataEvery(2s); the watchdog would trip at 3x = 6s
        // if left armed. Disabling well before that must cancel it (StopExpectingData).
        bridge.Tell(new PluginRegistered("ecowitt", true, UnreachableSettings("2"), []), TestActor);

        statusProbe.FishForMessage<ApplicationStatusUpdate>(
            m => m.Status == "error", TimeSpan.FromSeconds(10));

        bridge.Tell(new IntegrationConfigChanged("ecowitt", false, new Dictionary<string, string>()), TestActor);

        statusProbe.FishForMessage<ApplicationStatusUpdate>(
            m => m.Status == "stopped", TimeSpan.FromSeconds(5));

        // Past the 6s watchdog window: if StopExpectingData() hadn't disarmed the timer, a
        // "no data received" error would land here despite the plugin reporting "stopped".
        // The base status heartbeat legitimately re-announces "stopped" every ~15s, so drain
        // and assert on content rather than expecting total silence.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (statusProbe.ReceiveOne(TimeSpan.FromSeconds(1)) is not ApplicationStatusUpdate msg) continue;
            Assert.Equal("stopped", msg.Status);
        }
    }
}
