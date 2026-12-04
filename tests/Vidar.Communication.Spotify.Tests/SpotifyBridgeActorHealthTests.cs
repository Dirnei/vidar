using System.IO;
using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using Vidar.Communication.Spotify;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;
using Vidar.Core.Webhooks;
using Xunit;

namespace Vidar.Communication.Spotify.Tests;

// Health wiring for the on-demand/gated Spotify bridge: auth and API failures reported via
// ReportPluginUnhealthy/ReportPluginHealthy on the real (unstubbed) SpotifyOAuth/HttpClient paths.
// Two request paths are exercised without touching the network at all (the token-store-empty case
// short-circuits before any HTTP call is made); one exercises a real, fast, loopback connection
// failure (mirrors the existing EnabledConfig_WithUnreachableBroker_DoesNotCrash pattern used for
// Ecowitt/E3DC). Success/recovery through the live fetch path (GetAsync against the hardcoded
// https://api.spotify.com/v1) is NOT covered here — see the report for why.
public sealed class SpotifyBridgeActorHealthTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://SpotifyBridgeActorHealthTests@127.0.0.1:2561""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    public SpotifyBridgeActorHealthTests() : base(TestConfig, "SpotifyBridgeActorHealthTests")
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

    private static string TempPath() => Path.Combine(Path.GetTempPath(), $"spotify-health-{Guid.NewGuid():N}.json");

    private static Dictionary<string, string> ConfiguredSettings(string tokenEndpoint) => new()
    {
        ["clientId"] = "cid",
        ["clientSecret"] = "secret",
        ["oauthTokenEndpoint"] = tokenEndpoint,
    };

    [Fact]
    public void RescanWithoutStoredToken_ReportsPluginUnhealthy()
    {
        var pluginRegistry = CreateTestProbe();
        var shardProxy = CreateTestProbe();
        var webhookRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy, webhookRegistry);
        var statusProbe = SubscribeToApplicationStatus();

        var tokenPath = TempPath();
        var volumePath = TempPath();
        try
        {
            var bridge = Sys.ActorOf(SpotifyBridgeActor.Props(tokenPath, volumePath));
            Watch(bridge);

            // Enabled, credentials present, but no token has ever been stored — GetAccessTokenAsync
            // returns null without any HTTP call (no refresh token to use), so this is fully
            // deterministic and network-free.
            bridge.Tell(new PluginRegistered(
                "spotify", true, ConfiguredSettings("https://accounts.spotify.com/api/token"), []), TestActor);
            statusProbe.ExpectMsg<ApplicationStatusUpdate>(
                m => m.Status == "awaiting_auth", TimeSpan.FromSeconds(3));

            // "Rescan devices" drives a one-shot fetch even without a completed OAuth flow.
            bridge.Tell(new InvokePluginAction("rescan", new Dictionary<string, string>()), TestActor);
            Assert.Equal(PluginActionOutcome.Ok, ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(3)).Outcome);

            var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(
                m => m.Status == "error", TimeSpan.FromSeconds(3));
            Assert.Contains("token", update.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, update.DeviceCount);

            // The actor must survive the failure path — no crash.
            ExpectNoMsg(TimeSpan.FromMilliseconds(200));
        }
        finally
        {
            if (File.Exists(tokenPath)) File.Delete(tokenPath);
            if (File.Exists(volumePath)) File.Delete(volumePath);
        }
    }

    [Fact]
    public void CommandWithoutStoredToken_ReportsPluginUnhealthy()
    {
        var pluginRegistry = CreateTestProbe();
        var shardProxy = CreateTestProbe();
        var webhookRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy, webhookRegistry);
        var statusProbe = SubscribeToApplicationStatus();

        var tokenPath = TempPath();
        var volumePath = TempPath();
        try
        {
            var bridge = Sys.ActorOf(SpotifyBridgeActor.Props(tokenPath, volumePath));

            bridge.Tell(new PluginRegistered(
                "spotify", true, ConfiguredSettings("https://accounts.spotify.com/api/token"), []), TestActor);
            statusProbe.ExpectMsg<ApplicationStatusUpdate>(
                m => m.Status == "awaiting_auth", TimeSpan.FromSeconds(3));

            // A real command (not "refresh") against the central player, still without a stored token.
            bridge.Tell(new DeviceCommand(Guid.NewGuid(), "spotify", "player", "playback", true), TestActor);

            var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(
                m => m.Status == "error", TimeSpan.FromSeconds(3));
            Assert.Contains("token", update.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (File.Exists(tokenPath)) File.Delete(tokenPath);
            if (File.Exists(volumePath)) File.Delete(volumePath);
        }
    }

    [Fact]
    public void OAuthCallback_TokenEndpointUnreachable_ReportsPluginUnhealthy()
    {
        var pluginRegistry = CreateTestProbe();
        var shardProxy = CreateTestProbe();
        var webhookRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy, webhookRegistry);
        var statusProbe = SubscribeToApplicationStatus();

        var tokenPath = TempPath();
        var volumePath = TempPath();
        try
        {
            var bridge = Sys.ActorOf(SpotifyBridgeActor.Props(tokenPath, volumePath));
            Watch(bridge);

            // Port 1 on loopback refuses immediately (nothing listens there) — a real, fast
            // connection failure, same technique EcowittBridgeActorTests uses for its broker.
            bridge.Tell(new PluginRegistered(
                "spotify", true, ConfiguredSettings("http://127.0.0.1:1/token"), []), TestActor);
            statusProbe.ExpectMsg<ApplicationStatusUpdate>(
                m => m.Status == "awaiting_auth", TimeSpan.FromSeconds(3));

            bridge.Tell(new OAuthCallbackReceived(
                "spotify", "code1", "state1", DateTimeOffset.UtcNow, "http://localhost/api/oauth/spotify/callback"),
                TestActor);

            var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(
                m => m.Status == "error", TimeSpan.FromSeconds(10));
            Assert.False(string.IsNullOrEmpty(update.ErrorMessage));
            Assert.Equal(0, update.DeviceCount);

            // The actor must survive a real connection failure — no crash.
            ExpectNoMsg(TimeSpan.FromMilliseconds(200));
        }
        finally
        {
            if (File.Exists(tokenPath)) File.Delete(tokenPath);
            if (File.Exists(volumePath)) File.Delete(volumePath);
        }
    }

    [Fact]
    public void DisabledAfterFailure_ClearsErrorAndReportsStopped()
    {
        var pluginRegistry = CreateTestProbe();
        var shardProxy = CreateTestProbe();
        var webhookRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy, webhookRegistry);
        var statusProbe = SubscribeToApplicationStatus();

        var tokenPath = TempPath();
        var volumePath = TempPath();
        try
        {
            var bridge = Sys.ActorOf(SpotifyBridgeActor.Props(tokenPath, volumePath));
            Watch(bridge);

            bridge.Tell(new PluginRegistered(
                "spotify", true, ConfiguredSettings("https://accounts.spotify.com/api/token"), []), TestActor);
            statusProbe.ExpectMsg<ApplicationStatusUpdate>(
                m => m.Status == "awaiting_auth", TimeSpan.FromSeconds(3));

            bridge.Tell(new InvokePluginAction("rescan", new Dictionary<string, string>()), TestActor);
            Assert.Equal(PluginActionOutcome.Ok, ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(3)).Outcome);
            statusProbe.FishForMessage<ApplicationStatusUpdate>(
                m => m.Status == "error", TimeSpan.FromSeconds(3));

            bridge.Tell(new IntegrationConfigChanged("spotify", false, new Dictionary<string, string>()), TestActor);

            var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(
                m => m.Status == "stopped", TimeSpan.FromSeconds(3));
            Assert.Null(update.ErrorMessage);

            ExpectNoMsg(TimeSpan.FromMilliseconds(200));
        }
        finally
        {
            if (File.Exists(tokenPath)) File.Delete(tokenPath);
            if (File.Exists(volumePath)) File.Delete(volumePath);
        }
    }
}
