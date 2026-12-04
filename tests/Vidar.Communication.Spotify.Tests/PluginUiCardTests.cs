using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;
using Vidar.Core.Webhooks;

namespace Vidar.Communication.Spotify.Tests;

// The device card this plugin delivers (ui/card.tsx). The worker embeds the built module only when
// it exists (ui/dist/card.js, produced by `npm run build` in ui/ and by the Dockerfile's Node
// stage), so these tests hold for a build with the module and for one without it.
public sealed class PluginUiCardTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://PluginUiCardTests@127.0.0.1:2571""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    public PluginUiCardTests() : base(TestConfig, "PluginUiCardTests") { }

    private static readonly bool CardIsEmbedded =
        typeof(SpotifyBridgeActor).Assembly.GetManifestResourceNames().Contains("ui.card.js");

    private (IActorRef Bridge, TestProbe PluginRegistry) CreateBridge()
    {
        var pluginRegistry = CreateTestProbe();
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(pluginRegistry);
        registry.Register<DeviceTwinRegion>(CreateTestProbe());
        registry.Register<WebhookRegistry>(CreateTestProbe());
        var dir = Path.Combine(Path.GetTempPath(), $"spotify-ui-{Guid.NewGuid():N}");
        return (Sys.ActorOf(SpotifyBridgeActor.Props(dir + "-token.json", dir + "-volume.json")), pluginRegistry);
    }

    [Fact]
    public void Card_IsDeclaredForAllDevicesOfTheIntegration_CoveringEveryCapability()
    {
        var card = SpotifyBridgeActor.UiCard;

        Assert.Equal("card.js", card.Asset);
        Assert.Null(card.DeviceClass);
        Assert.Null(card.CapabilityTypes);
        Assert.True(card.CoversAll);
        // The static definition carries no UI: the card is added per build, see below.
        Assert.Null(SpotifyBridgeActor.ManifestDefinition.Ui);
    }

    [Fact]
    public void Manifest_DeclaresTheCard_OnlyWhenItsModuleIsEmbedded()
    {
        var (_, pluginRegistry) = CreateBridge();

        var manifest = pluginRegistry.ExpectMsg<RegisterPlugin>().Manifest!;

        Assert.Equal(SpotifyBridgeActor.ManifestDefinition.DisplayName, manifest.DisplayName);
        if (!CardIsEmbedded)
        {
            Assert.Null(manifest.Ui);
            return;
        }
        var card = Assert.Single(manifest.Ui!.Cards);
        Assert.Equal(SpotifyBridgeActor.UiCard with { Version = card.Version }, card);
        Assert.Matches("^[0-9a-f]{16}$", card.Version);
    }

    [Fact]
    public async Task CardModule_IsServedWhenEmbedded_AndNotFoundOtherwise()
    {
        var (bridge, _) = CreateBridge();

        var first = await bridge.Ask<UiAssetChunk>(new GetUiAsset("card.js", 0), TimeSpan.FromSeconds(5));

        Assert.Equal(CardIsEmbedded, first.Found);
        if (!CardIsEmbedded) return;

        var content = new MemoryStream();
        content.Write(first.Data);
        while (content.Length < first.TotalLength)
        {
            var next = await bridge.Ask<UiAssetChunk>(new GetUiAsset("card.js", (int)content.Length), TimeSpan.FromSeconds(5));
            Assert.NotEmpty(next.Data);
            content.Write(next.Data);
        }

        // An ES module with the one export the host calls, small enough to need no React of its own.
        var source = System.Text.Encoding.UTF8.GetString(content.ToArray());
        Assert.Matches(@"export\s*\{[^}]*\bmount\b[^}]*\}", source);
        Assert.True(first.TotalLength < 150 * 1024, $"card.js is {first.TotalLength} bytes");
    }
}
