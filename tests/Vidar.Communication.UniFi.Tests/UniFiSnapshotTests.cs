using System.Net;
using System.Text;
using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit.Xunit2;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;
using Vidar.Core.Webhooks;

namespace Vidar.Communication.UniFi.Tests;

// Camera snapshots used to be fetched by the host, which read this plugin's settings and called
// the Protect console itself. The plugin now answers CaptureSnapshot with its own client; the
// console is replaced by a stubbed HTTP handler here.
public sealed class UniFiSnapshotTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://UniFiSnapshotTests@127.0.0.1:2575""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    public UniFiSnapshotTests() : base(TestConfig, "UniFiSnapshotTests") { }

    private static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 0xFF, 0xD9 };

    private const string Cameras =
        "[{\"id\":\"cam-id-1\",\"name\":\"Front Door\",\"mac\":\"AABBCCDDEEFF\"},"
        + "{\"id\":\"cam-id-2\",\"name\":\"Garden\",\"mac\":\"112233445566\"}]";

    // Stands in for the Protect console.
    private sealed class StubConsole : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public List<(string Url, string? ApiKey)> Requests { get; } = new();
        public StubConsole(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (Requests)
                Requests.Add((request.RequestUri!.ToString(),
                    request.Headers.TryGetValues("X-API-Key", out var v) ? v.FirstOrDefault() : null));
            return Task.FromResult(_respond(request));
        }
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static StubConsole WorkingConsole() => new(request =>
        request.RequestUri!.AbsolutePath.EndsWith("/snapshot")
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Jpeg) }
            : Json(Cameras));

    private static StubConsole UnreachableConsole() =>
        new(_ => throw new HttpRequestException("Connection refused"));

    // ── The client: the request the host used to build ──────────────────────

    [Fact]
    public async Task Client_LooksTheCameraUpByMac_AndReturnsItsSnapshot()
    {
        var console = WorkingConsole();
        using var client = new UniFiProtectApiClient("10.0.0.1", console);
        client.SetApiKey("key-1");

        // The MAC in a native id may differ in case from what the console reports.
        var result = await client.GetSnapshotByMacAsync("aabbccddeeff");

        Assert.Equal(Jpeg, result.Jpeg);
        Assert.Null(result.Reason);
        Assert.Equal(new[]
        {
            "https://10.0.0.1/proxy/protect/integration/v1/cameras",
            "https://10.0.0.1/proxy/protect/integration/v1/cameras/cam-id-1/snapshot",
        }, console.Requests.Select(r => r.Url));
        Assert.All(console.Requests, r => Assert.Equal("key-1", r.ApiKey));
    }

    [Fact]
    public async Task Client_ConsoleUnreachable_ReturnsNoImageWithReason()
    {
        using var client = new UniFiProtectApiClient("10.0.0.1", UnreachableConsole());

        var result = await client.GetSnapshotByMacAsync("AABBCCDDEEFF");

        Assert.Null(result.Jpeg);
        Assert.Equal("Failed to reach Protect API", result.Reason);
    }

    [Fact]
    public async Task Client_ConsoleRefusesTheCameraList_ReturnsNoImageWithReason()
    {
        using var client = new UniFiProtectApiClient("10.0.0.1",
            new StubConsole(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)));

        var result = await client.GetSnapshotByMacAsync("AABBCCDDEEFF");

        Assert.Null(result.Jpeg);
        Assert.Equal("Failed to reach Protect API", result.Reason);
    }

    [Fact]
    public async Task Client_UnknownCamera_ReturnsNoImageWithReason()
    {
        using var client = new UniFiProtectApiClient("10.0.0.1", WorkingConsole());

        var result = await client.GetSnapshotByMacAsync("000000000000");

        Assert.Null(result.Jpeg);
        Assert.Equal("Camera not found on Protect controller", result.Reason);
    }

    [Fact]
    public async Task Client_SnapshotRequestFails_ReturnsNoImageWithReason()
    {
        using var client = new UniFiProtectApiClient("10.0.0.1", new StubConsole(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/snapshot")
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : Json(Cameras)));

        var result = await client.GetSnapshotByMacAsync("AABBCCDDEEFF");

        Assert.Null(result.Jpeg);
        Assert.Equal("Failed to fetch snapshot", result.Reason);
    }

    // ── The bridge: answers CaptureSnapshot for its cameras ─────────────────

    private IActorRef CreateConfiguredBridge(StubConsole console, bool enabled = true)
    {
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(CreateTestProbe());
        registry.Register<DeviceTwinRegion>(CreateTestProbe());
        registry.Register<WebhookRegistry>(CreateTestProbe());

        var bridge = Sys.ActorOf(UniFiBridgeActor.Props("http://localhost:1",
            host => new UniFiProtectApiClient(host, console)));

        // 127.0.0.1:1 is not listening: the bridge's own Network polling fails fast, which does
        // not matter here - the Protect client is the stubbed one.
        bridge.Tell(new PluginRegistered("unifi", enabled, new Dictionary<string, string>
        {
            ["host"] = "127.0.0.1:1",
            ["apiKey"] = "key-1",
            ["pollIntervalSeconds"] = "300",
        }, []), TestActor);
        return bridge;
    }

    [Fact]
    public async Task Bridge_ProtectCamera_ReturnsTheImage_UsingItsOwnSettings()
    {
        var console = WorkingConsole();
        var bridge = CreateConfiguredBridge(console);

        var result = await bridge.Ask<SnapshotResult>(new CaptureSnapshot("protect-AABBCCDDEEFF"), TimeSpan.FromSeconds(5));

        Assert.Equal(Jpeg, result.Jpeg);
        Assert.Null(result.Reason);
        lock (console.Requests)
        {
            Assert.Contains(console.Requests, r => r.Url == "https://127.0.0.1:1/proxy/protect/integration/v1/cameras/cam-id-1/snapshot");
            Assert.All(console.Requests, r => Assert.Equal("key-1", r.ApiKey));
        }
    }

    [Fact]
    public async Task Bridge_ConsoleUnreachable_ReturnsEmptyResultWithReason()
    {
        var bridge = CreateConfiguredBridge(UnreachableConsole());

        var result = await bridge.Ask<SnapshotResult>(new CaptureSnapshot("protect-AABBCCDDEEFF"), TimeSpan.FromSeconds(5));

        Assert.Null(result.Jpeg);
        Assert.Equal("Failed to reach Protect API", result.Reason);
    }

    [Fact]
    public async Task Bridge_DeviceThatIsNotACamera_ReturnsEmptyResultWithReason()
    {
        var console = WorkingConsole();
        var bridge = CreateConfiguredBridge(console);

        var result = await bridge.Ask<SnapshotResult>(new CaptureSnapshot("AABBCCDDEEFF"), TimeSpan.FromSeconds(5));

        Assert.Null(result.Jpeg);
        Assert.Equal("Device does not support snapshots", result.Reason);
        lock (console.Requests) Assert.DoesNotContain(console.Requests, r => r.Url.Contains("/snapshot"));
    }

    [Fact]
    public async Task Bridge_NotConfigured_ReturnsEmptyResultWithReason()
    {
        var bridge = CreateConfiguredBridge(WorkingConsole(), enabled: false);

        var result = await bridge.Ask<SnapshotResult>(new CaptureSnapshot("protect-AABBCCDDEEFF"), TimeSpan.FromSeconds(5));

        Assert.Null(result.Jpeg);
        Assert.Equal("UniFi application is not configured", result.Reason);
    }
}
