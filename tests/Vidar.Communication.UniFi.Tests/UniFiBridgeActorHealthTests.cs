using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;
using Vidar.Core.Webhooks;

namespace Vidar.Communication.UniFi.Tests;

/// <summary>
/// Covers task 3.3 (device-health-visibility): the UniFi bridge must report plugin
/// health honestly around its HTTP poll cycle and disarm the data-freshness watchdog
/// when polling stops.
/// </summary>
public sealed class UniFiBridgeActorHealthTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://UniFiBridgeActorHealthTests@127.0.0.1:2554""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    public UniFiBridgeActorHealthTests() : base(TestConfig, "UniFiBridgeActorHealthTests")
    {
    }

    private void RegisterProbes(TestProbe pluginRegistry, TestProbe shardProxy, TestProbe webhookRegistry)
    {
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(pluginRegistry);
        registry.Register<DeviceTwinRegion>(shardProxy);
        registry.Register<WebhookRegistry>(webhookRegistry);
    }

    private TestProbe SubscribeToApplicationStatus()
    {
        var probe = CreateTestProbe();
        var mediator = DistributedPubSub.Get(Sys).Mediator;
        mediator.Tell(new Subscribe("application-status", probe.Ref), probe.Ref);
        probe.ExpectMsg<SubscribeAck>();
        return probe;
    }

    // localhost:1 is not listening in the test env — the initial site-list fetch fails fast
    // with a real connection-refused exception, exactly the "HTTP client reaching the actor"
    // failure the contract asks the bridge to surface (no client mocking needed).
    private static Dictionary<string, string> UnreachableSettings(string pollIntervalSeconds = "30") => new()
    {
        ["host"] = "127.0.0.1:1",
        ["apiKey"] = "test-key",
        ["pollIntervalSeconds"] = pollIntervalSeconds,
    };

    [Fact]
    public void EnabledConfig_WithUnreachableHost_ReportsUnhealthyWithConcreteMessage()
    {
        var pluginRegistry = CreateTestProbe();
        var shardProxy = CreateTestProbe();
        var webhookRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy, webhookRegistry);
        var statusProbe = SubscribeToApplicationStatus();

        var bridge = Sys.ActorOf(UniFiBridgeActor.Props("http://localhost:1"), "unifi-health-1");
        Watch(bridge);

        bridge.Tell(new PluginRegistered("unifi", true, UnreachableSettings(), []), TestActor);

        var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(
            m => m.Status == "error", TimeSpan.FromSeconds(10));

        Assert.False(string.IsNullOrWhiteSpace(update.ErrorMessage));
        Assert.DoesNotContain("no data received", update.ErrorMessage);

        // Must survive the failed-connect path — no Terminated on the watcher.
        ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    [Fact]
    public void DisablingAfterFailure_StopsTheDataWatchdog_NoSpuriousNoDataError()
    {
        var pluginRegistry = CreateTestProbe();
        var shardProxy = CreateTestProbe();
        var webhookRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy, webhookRegistry);
        var statusProbe = SubscribeToApplicationStatus();

        var bridge = Sys.ActorOf(UniFiBridgeActor.Props("http://localhost:1"), "unifi-health-2");

        // pollIntervalSeconds=2 arms ExpectDataEvery(2s); the watchdog would trip at 3x = 6s
        // if left armed. Disabling well before that must cancel it (StopExpectingData).
        bridge.Tell(new PluginRegistered("unifi", true, UnreachableSettings("2"), []), TestActor);

        statusProbe.FishForMessage<ApplicationStatusUpdate>(
            m => m.Status == "error", TimeSpan.FromSeconds(10));

        bridge.Tell(new IntegrationConfigChanged("unifi", false, new Dictionary<string, string>()), TestActor);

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
