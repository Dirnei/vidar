using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.TestKit.Xunit2;
using Vidar.Core.Messages;
using Vidar.Host.Actors;

namespace Vidar.Host.Tests.Actors;

// How a plugin the registry refused (plugin protocol mismatch) shows on its application card.
public sealed class ApplicationStatusRefusalTests : TestKit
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

    private const string Mismatch = "Built for plugin protocol 2; this platform uses 1";

    public ApplicationStatusRefusalTests() : base(TestConfig, "ApplicationStatusRefusalTests") { }

    private static Task<ApplicationStatusUpdate?> StatusOf(IActorRef actor, string id) =>
        actor.Ask<ApplicationStatusUpdate?>(new ApplicationStatusActor.GetStatus(id), TimeSpan.FromSeconds(3));

    [Fact]
    public async Task RefusedPlugin_ShowsAsErrorWithBothVersions_EvenWithoutAnAnnouncement()
    {
        var actor = Sys.ActorOf(ApplicationStatusActor.Props());
        actor.Tell(new ApplicationStatusActor.PluginRefused("shelly", Mismatch));

        var status = await StatusOf(actor, "shelly");
        Assert.Equal("error", status!.Status);
        Assert.Equal(Mismatch, status.ErrorMessage);

        var all = await actor.Ask<ApplicationStatusActor.AllStatusesResponse>(
            new ApplicationStatusActor.GetAllStatuses(), TimeSpan.FromSeconds(3));
        Assert.Equal("error", all.Statuses["shelly"].Status);
        Assert.Equal(Mismatch, all.Statuses["shelly"].ErrorMessage);
    }

    [Fact]
    public async Task RefusedPlugin_StaysAnError_WhateverItAnnouncesAboutItself()
    {
        var actor = Sys.ActorOf(ApplicationStatusActor.Props());
        actor.Tell(new ApplicationStatusUpdate("shelly", "running", 4, Detail: "4 devices"));
        actor.Tell(new ApplicationStatusActor.PluginRefused("shelly", Mismatch));
        actor.Tell(new ApplicationStatusUpdate("shelly", "running", 4, Detail: "4 devices"));

        var status = await StatusOf(actor, "shelly");
        Assert.Equal("error", status!.Status);
        Assert.Equal(Mismatch, status.ErrorMessage);
        Assert.Null(status.Detail);
        Assert.Equal(4, status.DeviceCount);
    }

    [Fact]
    public async Task RefusedPlugin_OnceAccepted_ShowsItsAnnouncedStatusAgain()
    {
        var actor = Sys.ActorOf(ApplicationStatusActor.Props());
        actor.Tell(new ApplicationStatusUpdate("shelly", "running", 4));
        actor.Tell(new ApplicationStatusActor.PluginRefused("shelly", Mismatch));
        actor.Tell(new ApplicationStatusActor.PluginAccepted("shelly"));

        var status = await StatusOf(actor, "shelly");
        Assert.Equal("running", status!.Status);
        Assert.Null(status.ErrorMessage);
    }

    [Fact]
    public async Task Refusal_ThatIsNotRenewed_Expires()
    {
        var actor = Sys.ActorOf(ApplicationStatusActor.Props(
            sweepInterval: TimeSpan.FromMilliseconds(50), refusalLifetime: TimeSpan.FromMilliseconds(200)));
        actor.Tell(new ApplicationStatusActor.PluginRefused("shelly", Mismatch));
        Assert.Equal("error", (await StatusOf(actor, "shelly"))!.Status);

        await Task.Delay(600);

        Assert.Null(await StatusOf(actor, "shelly"));
    }

    [Fact]
    public void Refusal_IsPublishedAsAHealthTransition()
    {
        var probe = CreateTestProbe();
        DistributedPubSub.Get(Sys).Mediator.Tell(new Subscribe("plugin-health-changes", probe), probe);
        probe.ExpectMsg<SubscribeAck>();
        var actor = Sys.ActorOf(ApplicationStatusActor.Props());

        actor.Tell(new ApplicationStatusActor.PluginRefused("shelly", Mismatch));

        var changed = probe.ExpectMsg<PluginHealthChanged>(TimeSpan.FromSeconds(3));
        Assert.Equal("shelly", changed.PluginId);
        Assert.Equal("error", changed.Status);
        Assert.Equal(Mismatch, changed.Reason);
    }
}
