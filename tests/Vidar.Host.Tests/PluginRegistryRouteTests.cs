using Akka.Actor;
using Akka.Actor.Dsl;
using Akka.TestKit.Xunit2;
using NSubstitute;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Host.Actors;
using Vidar.Host.Persistence;
using Xunit;

namespace Vidar.Host.Tests;

public class PluginRegistryRouteTests : TestKit
{
    [Fact]
    public async Task RouteToPlugin_ForwardsSender_SoAskGetsReply()
    {
        var deviceRepo = Substitute.For<IDeviceRepository>();
        var appRepo = Substitute.For<IApplicationConfigRepository>();
        deviceRepo.GetAllAsync().Returns(new List<DeviceConfiguration>());
        appRepo.GetByIdAsync("bambu").Returns((ApplicationConfig?)null);

        // A stub "plugin" that replies to Sender when it gets a CaptureSnapshot.
        var plugin = Sys.ActorOf(akka => akka.Receive<CaptureSnapshot>((m, ctx) =>
            ctx.Sender.Tell(new SnapshotResult(new byte[] { 1, 2, 3 }))));

        var registry = Sys.ActorOf(PluginRegistryActor.Props(deviceRepo, appRepo, Substitute.For<IPluginManifestRepository>()));
        registry.Tell(new RegisterPlugin("bambu", plugin));

        var reply = await registry.Ask<SnapshotResult>(
            new RouteToPlugin("bambu", new CaptureSnapshot("SER1")), TimeSpan.FromSeconds(3));
        Assert.Equal(3, reply.Jpeg!.Length);
    }

    // A UI asset asked of a plugin that is not registered is answered at once (not found), so
    // the asset endpoint does not have to wait for its timeout.
    [Fact]
    public async Task RouteToPlugin_GetUiAsset_ForUnregisteredPlugin_AnswersNotFound()
    {
        var registry = Sys.ActorOf(PluginRegistryActor.Props(
            Substitute.For<IDeviceRepository>(), Substitute.For<IApplicationConfigRepository>(),
            Substitute.For<IPluginManifestRepository>()));

        var reply = await registry.Ask<UiAssetChunk>(
            new RouteToPlugin("gone", new GetUiAsset("card.js", 0)), TimeSpan.FromSeconds(3));

        Assert.False(reply.Found);
        Assert.Equal("card.js", reply.Asset);
    }
}
