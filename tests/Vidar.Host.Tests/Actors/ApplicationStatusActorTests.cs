using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.TestKit.Xunit2;
using Vidar.Core.Messages;
using Vidar.Host.Actors;

namespace Vidar.Host.Tests.Actors;

public sealed class ApplicationStatusActorTests : TestKit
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

    public ApplicationStatusActorTests() : base(TestConfig, "ApplicationStatusActorTests") { }

    private IActorRef CreateActor(TimeSpan? timeout = null, TimeSpan? sweep = null) =>
        Sys.ActorOf(ApplicationStatusActor.Props(timeout, sweep));

    [Fact]
    public async Task AnnouncedStatus_IsReturnedAsIs()
    {
        var actor = CreateActor();
        actor.Tell(new ApplicationStatusUpdate("e3dc", "running", 3));

        var status = await actor.Ask<ApplicationStatusUpdate?>(
            new ApplicationStatusActor.GetStatus("e3dc"), TimeSpan.FromSeconds(3));

        Assert.NotNull(status);
        Assert.Equal("running", status!.Status);
        Assert.Equal(3, status.DeviceCount);
    }

    [Fact]
    public async Task SilentPlugin_IsSynthesizedUnreachable()
    {
        var actor = CreateActor(timeout: TimeSpan.FromMilliseconds(200), sweep: TimeSpan.FromMilliseconds(50));
        actor.Tell(new ApplicationStatusUpdate("e3dc", "running", 3));

        await Task.Delay(500);

        var status = await actor.Ask<ApplicationStatusUpdate?>(
            new ApplicationStatusActor.GetStatus("e3dc"), TimeSpan.FromSeconds(3));

        Assert.NotNull(status);
        Assert.Equal("unreachable", status!.Status);
        Assert.Contains("not responding", status.ErrorMessage);
        Assert.Equal(3, status.DeviceCount);
    }

    [Fact]
    public async Task LateHeartbeat_RestoresAnnouncedStatus()
    {
        var actor = CreateActor(timeout: TimeSpan.FromMilliseconds(200), sweep: TimeSpan.FromMilliseconds(50));
        actor.Tell(new ApplicationStatusUpdate("e3dc", "degraded", 2, "partial"));

        await Task.Delay(500);
        var stale = await actor.Ask<ApplicationStatusUpdate?>(
            new ApplicationStatusActor.GetStatus("e3dc"), TimeSpan.FromSeconds(3));
        Assert.Equal("unreachable", stale!.Status);

        actor.Tell(new ApplicationStatusUpdate("e3dc", "degraded", 2, "partial"));

        var restored = await actor.Ask<ApplicationStatusUpdate?>(
            new ApplicationStatusActor.GetStatus("e3dc"), TimeSpan.FromSeconds(3));
        Assert.Equal("degraded", restored!.Status);
        Assert.Equal("partial", restored.ErrorMessage);
    }

    private Akka.TestKit.TestProbe SubscribeToPluginHealthChanges()
    {
        var probe = CreateTestProbe();
        var mediator = DistributedPubSub.Get(Sys).Mediator;
        mediator.Tell(new Subscribe("plugin-health-changes", probe), probe);
        probe.ExpectMsg<SubscribeAck>();
        return probe;
    }

    [Fact]
    public void StatusTransition_EmitsPluginHealthChanged()
    {
        var probe = SubscribeToPluginHealthChanges();
        var actor = CreateActor();

        actor.Tell(new ApplicationStatusUpdate("e3dc", "running", 3));
        var first = probe.ExpectMsg<PluginHealthChanged>();
        Assert.Equal("e3dc", first.PluginId);
        Assert.Equal("running", first.Status);

        actor.Tell(new ApplicationStatusUpdate("e3dc", "error", 3, "no data received for 2m"));
        var second = probe.ExpectMsg<PluginHealthChanged>();
        Assert.Equal("error", second.Status);
        Assert.Equal("no data received for 2m", second.Reason);
    }

    [Fact]
    public void RepeatedSameStatus_EmitsNoDuplicateEvents()
    {
        var probe = SubscribeToPluginHealthChanges();
        var actor = CreateActor();

        actor.Tell(new ApplicationStatusUpdate("e3dc", "running", 3));
        probe.ExpectMsg<PluginHealthChanged>();

        actor.Tell(new ApplicationStatusUpdate("e3dc", "running", 3));
        actor.Tell(new ApplicationStatusUpdate("e3dc", "running", 3));
        probe.ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    // The watchdog deliberately refreshes the elapsed time in its reason while the status stays
    // "error". Deduping on status alone left a page open on "no data received for 5m" while the
    // plugin was announcing "6d".
    [Fact]
    public void SameStatusWithChangedReason_EmitsPluginHealthChanged()
    {
        var probe = SubscribeToPluginHealthChanges();
        var actor = CreateActor();

        actor.Tell(new ApplicationStatusUpdate("e3dc", "error", 3, "no data received for 5m"));
        probe.ExpectMsg<PluginHealthChanged>(m => m.Reason == "no data received for 5m");

        actor.Tell(new ApplicationStatusUpdate("e3dc", "error", 3, "no data received for 6d"));
        var refreshed = probe.ExpectMsg<PluginHealthChanged>();
        Assert.Equal("error", refreshed.Status);
        Assert.Equal("no data received for 6d", refreshed.Reason);
    }

    [Fact]
    public void SynthesizedUnreachable_EmitsPluginHealthChanged()
    {
        var probe = SubscribeToPluginHealthChanges();
        var actor = CreateActor(timeout: TimeSpan.FromMilliseconds(200), sweep: TimeSpan.FromMilliseconds(50));

        actor.Tell(new ApplicationStatusUpdate("e3dc", "running", 3));
        probe.ExpectMsg<PluginHealthChanged>(m => m.Status == "running");

        var unreachable = probe.ExpectMsg<PluginHealthChanged>(TimeSpan.FromSeconds(3));
        Assert.Equal("unreachable", unreachable.Status);
        Assert.Contains("not responding", unreachable.Reason);
    }

    // Plugins re-announce on a 15 s heartbeat forever, so warning per received update turned one
    // out-of-set status into a permanent log flood.
    [Fact]
    public void UnknownStatus_WarnsOncePerApplicationAndStatus()
    {
        var actor = CreateActor();

        EventFilter.Warning(contains: "Unknown status").Expect(1, () =>
        {
            actor.Tell(new ApplicationStatusUpdate("homeconnect", "awaiting_auth", 0));
            actor.Tell(new ApplicationStatusUpdate("homeconnect", "awaiting_auth", 0));
            actor.Tell(new ApplicationStatusUpdate("homeconnect", "awaiting_auth", 0));
        });
    }

    [Fact]
    public async Task GetAllStatuses_ReflectsSynthesizedUnreachable()
    {
        var actor = CreateActor(timeout: TimeSpan.FromMilliseconds(200), sweep: TimeSpan.FromMilliseconds(50));
        actor.Tell(new ApplicationStatusUpdate("e3dc", "running", 3));

        await Task.Delay(500);

        var all = await actor.Ask<ApplicationStatusActor.AllStatusesResponse>(
            new ApplicationStatusActor.GetAllStatuses(), TimeSpan.FromSeconds(3));

        Assert.Equal("unreachable", all.Statuses["e3dc"].Status);
    }
}
