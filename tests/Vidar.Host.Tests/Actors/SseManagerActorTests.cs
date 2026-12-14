using System.Threading.Channels;
using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.TestKit.Xunit2;
using Vidar.Host.Actors;

namespace Vidar.Host.Tests.Actors;

public sealed class SseManagerActorTests : TestKit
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

    public SseManagerActorTests() : base(TestConfig, "SseManagerTests") { }

    [Fact]
    public async Task EnergySummaryChanged_ToldDirectly_ReachesRegisteredClients()
    {
        var actor = Sys.ActorOf(SseManagerActor.Props());
        var channel = Channel.CreateBounded<object>(10);
        actor.Tell(new RegisterSseClient(channel), TestActor);

        var change = new EnergySummaryChanged(DateTime.UtcNow);
        actor.Tell(change, TestActor);

        Assert.Equal(change, await channel.Reader.ReadAsync());
    }

    [Fact]
    public async Task EnergySummaryChanged_PublishedOnItsTopic_ReachesRegisteredClients()
    {
        var actor = Sys.ActorOf(SseManagerActor.Props());
        var channel = Channel.CreateBounded<object>(10);
        actor.Tell(new RegisterSseClient(channel), TestActor);
        // The subscription is made when the actor starts; give the mediator time to take it.
        await Task.Delay(1000);

        var change = new EnergySummaryChanged(DateTime.UtcNow);
        DistributedPubSub.Get(Sys).Mediator.Tell(new Publish(EnergyAdvisorActor.ChangesTopic, change));

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.Equal(change, await channel.Reader.ReadAsync(timeout.Token));
    }
}
