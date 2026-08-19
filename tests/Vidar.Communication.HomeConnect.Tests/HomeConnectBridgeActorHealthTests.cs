using System.IO;
using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using TurboHomeConnect.Commands;
using TurboHomeConnect.Model;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;
using Vidar.Core.Webhooks;

namespace Vidar.Communication.HomeConnect.Tests;

// Health wiring: token-refresh/exchange failures and SSE-subscription disconnects (the
// RestartSource.WithBackoff internal reconnect machinery, which retries forever and would
// otherwise mask a broken connection) report ReportPluginUnhealthy; recovery reports
// ReportPluginHealthy. Webhook-registration itself has no ack/nack channel from the host's
// WebhookRegistryActor — RegisterWebhookListener is a fire-and-forget Tell with no reply message
// — so there is no failure signal to wire without touching Vidar.Core/Vidar.Host; see the report.
public sealed class HomeConnectBridgeActorHealthTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://HomeConnectBridgeActorHealthTests@127.0.0.1:2562""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    public HomeConnectBridgeActorHealthTests() : base(TestConfig, "HomeConnectBridgeActorHealthTests")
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

    private static string TempPath() => Path.Combine(Path.GetTempPath(), $"homeconnect-health-{Guid.NewGuid():N}.json");

    [Fact]
    public void OAuthCallback_TokenEndpointUnreachable_ReportsPluginUnhealthy()
    {
        var pluginRegistry = CreateTestProbe();
        var shardProxy = CreateTestProbe();
        var webhookRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy, webhookRegistry);
        var statusProbe = SubscribeToApplicationStatus();

        var tokenPath = TempPath();
        try
        {
            var bridge = Sys.ActorOf(HomeConnectBridgeActor.Props());
            Watch(bridge);

            // Enabled, no token file yet — GetAccessTokenAsync throws "no refresh token", which is
            // the expected pre-authorization state, not a health problem.
            bridge.Tell(new PluginRegistered("homeconnect", true, new Dictionary<string, string>
            {
                ["clientId"] = "cid",
                ["clientSecret"] = "secret",
                ["tokenFilePath"] = tokenPath,
                // Port 1 on loopback refuses immediately (nothing listens there) — a real, fast
                // connection failure, same technique used by the Spotify/Ecowitt health tests.
                ["oauthTokenEndpoint"] = "http://127.0.0.1:1/token",
            }, []), TestActor);
            statusProbe.ExpectMsg<ApplicationStatusUpdate>(
                m => m.Status == "awaiting_auth", TimeSpan.FromSeconds(3));

            bridge.Tell(new OAuthCallbackReceived(
                "homeconnect", "code1", "state1", DateTimeOffset.UtcNow,
                "http://localhost/api/oauth/homeconnect/callback"), TestActor);

            var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(
                m => m.Status == "error", TimeSpan.FromSeconds(10));
            Assert.Contains("token", update.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, update.DeviceCount);

            // The actor must survive a real connection failure — no crash.
            ExpectNoMsg(TimeSpan.FromMilliseconds(200));
        }
        finally
        {
            if (File.Exists(tokenPath)) File.Delete(tokenPath);
        }
    }

    [Fact]
    public void ExistingTokenRefreshFails_ReportsTokenRefreshFailed()
    {
        var pluginRegistry = CreateTestProbe();
        var shardProxy = CreateTestProbe();
        var webhookRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy, webhookRegistry);
        var statusProbe = SubscribeToApplicationStatus();

        var tokenPath = TempPath();
        try
        {
            // A previously-persisted, already-expired token with a refresh token — GetAccessTokenAsync
            // will attempt an actual refresh (grant_type=refresh_token) against the token endpoint.
            File.WriteAllText(tokenPath,
                """{"AccessToken":"expired","RefreshToken":"refresh-1","ExpiresAtUtc":"2020-01-01T00:00:00+00:00"}""");

            var bridge = Sys.ActorOf(HomeConnectBridgeActor.Props());
            Watch(bridge);

            bridge.Tell(new PluginRegistered("homeconnect", true, new Dictionary<string, string>
            {
                ["clientId"] = "cid",
                ["clientSecret"] = "secret",
                ["tokenFilePath"] = tokenPath,
                ["oauthTokenEndpoint"] = "http://127.0.0.1:1/token",
            }, []), TestActor);

            var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(
                m => m.Status == "error", TimeSpan.FromSeconds(10));
            Assert.Contains("token refresh failed", update.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, update.DeviceCount);

            ExpectNoMsg(TimeSpan.FromMilliseconds(200));
        }
        finally
        {
            if (File.Exists(tokenPath)) File.Delete(tokenPath);
        }
    }

    [Fact]
    public void SubscriptionDisconnected_WithTokenFailure_ReportsUnhealthy_ThenRecoversOnNextEvent()
    {
        var pluginRegistry = CreateTestProbe();
        var shardProxy = CreateTestProbe();
        var webhookRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy, webhookRegistry);
        var statusProbe = SubscribeToApplicationStatus();

        var bridge = Sys.ActorOf(HomeConnectBridgeActor.Props());
        Watch(bridge);

        // Opening/reopening the SSE stream always fetches a token first, so an
        // InvalidOperationException (the type GetAccessTokenAsync throws on refresh failure) here
        // means the backoff-retrying reconnect loop is failing on the token, not the network.
        bridge.Tell(new SubscriptionDisconnectedMessage(
            null, new InvalidOperationException("Token endpoint returned Unauthorized: invalid_grant")), TestActor);

        var unhealthy = statusProbe.FishForMessage<ApplicationStatusUpdate>(
            m => m.Status == "error", TimeSpan.FromSeconds(3));
        Assert.Contains("token refresh failed", unhealthy.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // A second disconnect while already unhealthy must not spam another publish (edge-triggered).
        bridge.Tell(new SubscriptionDisconnectedMessage(
            null, new InvalidOperationException("Token endpoint returned Unauthorized: invalid_grant")), TestActor);
        statusProbe.ExpectNoMsg(TimeSpan.FromMilliseconds(300));

        // Any message flowing again — even a bare keep-alive — proves the stream recovered.
        bridge.Tell(new HomeConnectEventMessage(HomeConnectEventType.KeepAlive, null, Array.Empty<EventItem>()), TestActor);

        var recovered = statusProbe.FishForMessage<ApplicationStatusUpdate>(
            m => m.Status == "running", TimeSpan.FromSeconds(3));
        Assert.Null(recovered.ErrorMessage);
    }

    [Fact]
    public void SubscriptionDisconnected_NonTokenFailure_ReportsGenericDisconnectReason()
    {
        var pluginRegistry = CreateTestProbe();
        var shardProxy = CreateTestProbe();
        var webhookRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy, webhookRegistry);
        var statusProbe = SubscribeToApplicationStatus();

        var bridge = Sys.ActorOf(HomeConnectBridgeActor.Props());
        Watch(bridge);

        bridge.Tell(new SubscriptionDisconnectedMessage(
            null, new HttpRequestException("Home Connect SSE subscription failed with status 503 Service Unavailable.")), TestActor);

        var unhealthy = statusProbe.FishForMessage<ApplicationStatusUpdate>(
            m => m.Status == "error", TimeSpan.FromSeconds(3));
        Assert.Contains("event stream disconnected", unhealthy.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token refresh failed", unhealthy.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }
}
