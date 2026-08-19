using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;

namespace Vidar.Communication.E3dc.Tests;

/// <summary>
/// Covers task 3.1 (device-health-visibility): the E3DC bridge must arm the data-freshness
/// watchdog around its RSCP poll cycle. The RSCP client's internal RestartWithBackoffFlow
/// swallows connection/auth failures (verified by decompiling E3dc.Net 0.1.0: a failed
/// ConnectAsync/AuthenticateAsync faults the flow stage before ProcessCommand's try/catch is
/// ever reached, so no RscpDataResponse or RscpErrorResponse is ever dispatched to
/// Subscribe&lt;T&gt; handlers) — the watchdog is the only detection mechanism available here.
/// </summary>
public sealed class E3dcBridgeActorHealthTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://E3dcBridgeActorHealthTests@127.0.0.1:2555""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    public E3dcBridgeActorHealthTests() : base(TestConfig, "E3dcBridgeActorHealthTests")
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

    // 127.0.0.1:1 is not listening in the test env. Unlike a synchronous HTTP client, the RSCP
    // client connects on a background Akka.Streams flow: the refused TCP connect faults the
    // stream, which RestartWithBackoffFlow silently retries forever — nothing ever reaches the
    // actor to report as a concrete failure. Only the freshness watchdog can detect this.
    private static Dictionary<string, string> UnreachableSettings(string pollingInterval = "1") => new()
    {
        ["host"] = "127.0.0.1",
        ["port"] = "1",
        ["user"] = "test",
        ["password"] = "test",
        ["rscpKey"] = "test",
        ["pollingInterval"] = pollingInterval,
    };

    [Fact]
    public void EnabledConfig_WithUnreachableHost_EventuallyReportsNoDataError()
    {
        var pluginRegistry = CreateTestProbe();
        var shardProxy = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);
        var statusProbe = SubscribeToApplicationStatus();

        var bridge = Sys.ActorOf(E3dcBridgeActor.Props(), "e3dc-health-1");
        Watch(bridge);

        bridge.Tell(new PluginRegistered("e3dc", true, UnreachableSettings(), []), TestActor);

        // pollingInterval=1 arms ExpectDataEvery(1s); no snapshot ever arrives (connection
        // refused), so the watchdog trips at 3x = 3s.
        var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(
            m => m.Status == "error", TimeSpan.FromSeconds(10));

        Assert.Contains("no data received", update.ErrorMessage);

        // Must survive the failed-connect path — no Terminated on the watcher.
        ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    [Fact]
    public void DisablingAfterTrip_StopsTheDataWatchdog_NoSpuriousNoDataError()
    {
        var pluginRegistry = CreateTestProbe();
        var shardProxy = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);
        var statusProbe = SubscribeToApplicationStatus();

        var bridge = Sys.ActorOf(E3dcBridgeActor.Props(), "e3dc-health-2");

        bridge.Tell(new PluginRegistered("e3dc", true, UnreachableSettings(), []), TestActor);

        statusProbe.FishForMessage<ApplicationStatusUpdate>(
            m => m.Status == "error", TimeSpan.FromSeconds(10));

        bridge.Tell(new IntegrationConfigChanged("e3dc", false, new Dictionary<string, string>()), TestActor);

        statusProbe.FishForMessage<ApplicationStatusUpdate>(
            m => m.Status == "stopped", TimeSpan.FromSeconds(5));

        // Past the 3s watchdog window: if StopExpectingData() hadn't disarmed the timer, a
        // "no data received" error would land here despite the plugin reporting "stopped". The
        // base status heartbeat legitimately re-announces "stopped" every ~15s, so drain and
        // assert on content rather than expecting total silence.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (statusProbe.ReceiveOne(TimeSpan.FromSeconds(1)) is not ApplicationStatusUpdate msg) continue;
            Assert.Equal("stopped", msg.Status);
        }
    }
}
