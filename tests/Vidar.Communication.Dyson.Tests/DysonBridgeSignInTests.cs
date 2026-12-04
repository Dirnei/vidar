using System.Net;
using System.Text;
using System.Text.Json;
using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;
using PluginRegistry = Vidar.Core.Plugins.PluginRegistry;

namespace Vidar.Communication.Dyson.Tests;

// The MyDyson sign-in used to live in the host (/api/dyson/auth/begin and /verify). It is now the
// plugin's "sign-in" action followed by its "verify" step; what a successful verify stores must
// be exactly what the host controller stored, so the bridge and the dyson2mqtt sidecar keep
// reading the same keys and no account has to sign in again.
public sealed class DysonBridgeSignInTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://DysonBridgeSignInTests@127.0.0.1:2573""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    public DysonBridgeSignInTests() : base(TestConfig, "DysonBridgeSignInTests") { }

    // Stands in for the MyDyson cloud: answers by request path.
    private sealed class StubCloud : HttpMessageHandler
    {
        public List<(string Path, string Query, string Body)> Requests { get; } = new();
        public Func<string, (HttpStatusCode, string)> Respond { get; set; } = _ => (HttpStatusCode.OK, "{}");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            lock (Requests) Requests.Add((request.RequestUri!.AbsolutePath, request.RequestUri.Query, body));
            var (code, response) = Respond(request.RequestUri.AbsolutePath);
            return new HttpResponseMessage(code) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }

    private const string AuthPath = "/v3/userregistration/email/auth";
    private const string VerifyPath = "/v3/userregistration/email/verify";
    private const string ManifestPath = "/v2/provisioningservice/manifest";

    private static string EncryptCreds()
    {
        var key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = key; aes.IV = new byte[16];
        aes.Mode = System.Security.Cryptography.CipherMode.CBC;
        aes.Padding = System.Security.Cryptography.PaddingMode.PKCS7;
        using var enc = aes.CreateEncryptor();
        var bytes = Encoding.UTF8.GetBytes("{\"apPasswordHash\":\"pw123\"}");
        return Convert.ToBase64String(enc.TransformFinalBlock(bytes, 0, bytes.Length));
    }

    private static string CloudManifest() =>
        $"[{{\"Serial\":\"X6P-EU-SKA0802A\",\"ProductType\":\"358K\",\"Name\":\"Bedroom\",\"LocalCredentials\":\"{EncryptCreds()}\",\"variant\":\"K\"}},"
        + $"{{\"Serial\":\"VS9-EU-NAB1234A\",\"ProductType\":\"438\",\"Name\":\"Office\",\"LocalCredentials\":\"{EncryptCreds()}\",\"variant\":null}}]";

    private readonly StubCloud _cloud = new();

    private (IActorRef Bridge, TestProbe Registry) CreateBridge()
    {
        var pluginRegistry = CreateTestProbe();
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(pluginRegistry);
        registry.Register<DeviceTwinRegion>(CreateTestProbe());
        var client = new DysonCloudClient(new HttpClient(_cloud) { BaseAddress = new Uri("https://appapi.cp.dyson.com") });
        var bridge = Sys.ActorOf(DysonBridgeActor.Props("127.0.0.1", 1, "dyson2mqtt", client));
        pluginRegistry.ExpectMsg<RegisterPlugin>();
        return (bridge, pluginRegistry);
    }

    private static InvokePluginAction Action(string id, params (string Key, string Value)[] values) =>
        new(id, values.ToDictionary(v => v.Key, v => v.Value));

    private static InvokePluginAction Verify(string otp = "123456") => Action("verify",
        ("password", "pw"), ("otp", otp),
        // carried from "sign-in", not inputs of this step:
        ("region", "DE"), ("email", "me@example.com"), ("challengeId", "chal-1"));

    // Verbatim what DysonController.Verify (removed from the host) put into
    // ApplicationConfig.Settings, with Enabled = true.
    private static Dictionary<string, string> WhatTheHostControllerWrote(
        string email, string token, IReadOnlyList<DysonDevice> devices) => new()
    {
        ["account.token"] = token,
        ["account.email"] = email,
        ["account.manifest"] = JsonSerializer.Serialize(devices.Select(d => new
        {
            serial = d.Serial, productType = d.ProductType, name = d.Name, variant = d.Variant,
        })),
    };

    // ── Step 1 ──────────────────────────────────────────────────────────────

    [Fact]
    public void SignIn_RequestsTheCode_AndNamesVerifyAsFollowUpCarryingRegionEmailAndChallenge()
    {
        _cloud.Respond = path => path == AuthPath
            ? (HttpStatusCode.OK, "{\"challengeId\":\"chal-1\"}")
            : (HttpStatusCode.OK, "{}");
        var (bridge, registry) = CreateBridge();

        bridge.Tell(Action("sign-in", ("region", "DE"), ("email", "me@example.com")), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.Contains("me@example.com", result.Message);
        Assert.NotNull(result.Next);
        Assert.Equal("verify", result.Next!.ActionId);
        Assert.Equal(new Dictionary<string, string>
        {
            ["region"] = "DE",
            ["email"] = "me@example.com",
            ["challengeId"] = "chal-1",
        }, result.Next.Values);

        lock (_cloud.Requests)
            Assert.Contains(_cloud.Requests, r => r.Path == AuthPath && r.Query.Contains("country=DE"));
        // Nothing is stored until the code has been verified.
        registry.ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "Dyson temporarily rate-limited the request. Wait a few minutes and try again.")]
    [InlineData(HttpStatusCode.Unauthorized, "Dyson rejected the sign-in request. Re-check the email/region, or wait a moment and retry.")]
    [InlineData(HttpStatusCode.Forbidden, "Dyson rejected the sign-in request. Re-check the email/region, or wait a moment and retry.")]
    public void SignIn_UpstreamFailure_KeepsTheHostControllersWording(HttpStatusCode status, string expected)
    {
        _cloud.Respond = path => path == AuthPath ? (status, "") : (HttpStatusCode.OK, "{}");
        var (bridge, _) = CreateBridge();

        bridge.Tell(Action("sign-in", ("region", "DE"), ("email", "me@example.com")), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Equal(expected, result.Message);
        Assert.Null(result.Next);
    }

    // ── Step 2 ──────────────────────────────────────────────────────────────

    [Fact]
    public void Verify_StoresExactlyTheKeysTheHostControllerWrote_AndEnables()
    {
        _cloud.Respond = path => path switch
        {
            VerifyPath => (HttpStatusCode.OK, "{\"token\":\"tok\",\"tokenType\":\"Bearer\"}"),
            ManifestPath => (HttpStatusCode.OK, CloudManifest()),
            _ => (HttpStatusCode.OK, "{}"),
        };
        var (bridge, registry) = CreateBridge();

        bridge.Tell(Verify(), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.Contains("Found 2 Dyson devices", result.Message);
        Assert.Equal(new[] { "Bedroom (358K)", "Office (438)" }, result.Details);
        Assert.Null(result.Next);

        var stored = registry.ExpectMsg<UpdatePluginSettings>(TimeSpan.FromSeconds(5));
        Assert.Equal("dyson", stored.PluginId);
        Assert.True(stored.Enabled);
        Assert.Null(stored.Remove);

        var devices = new[]
        {
            new DysonDevice("X6P-EU-SKA0802A", "358K", "Bedroom", "pw123", "K"),
            new DysonDevice("VS9-EU-NAB1234A", "438", "Office", "pw123", null),
        };
        Assert.Equal(WhatTheHostControllerWrote("me@example.com", "tok", devices), stored.Set);

        // And spelled out, so a change to either side of the comparison above is still caught.
        Assert.Equal(new[] { "account.token", "account.email", "account.manifest" }, stored.Set.Keys);
        Assert.Equal("tok", stored.Set["account.token"]);
        Assert.Equal("me@example.com", stored.Set["account.email"]);
        Assert.Equal(
            """[{"serial":"X6P-EU-SKA0802A","productType":"358K","name":"Bedroom","variant":"K"},{"serial":"VS9-EU-NAB1234A","productType":"438","name":"Office","variant":null}]""",
            stored.Set["account.manifest"]);
        // The device's local MQTT credential never goes into the stored manifest (it did not before).
        Assert.DoesNotContain("pw123", stored.Set["account.manifest"]);

        // The stored settings are what the bridge reads back.
        Assert.Equal("tok", DysonBridgeActor.AccountToken(stored.Set));
        Assert.Equal(new[] { "X6P-EU-SKA0802A", "VS9-EU-NAB1234A" },
            DysonBridgeActor.ParseManifest(stored.Set).Select(c => c.Serial));

        // The verify call carried what the first step handed over.
        lock (_cloud.Requests)
        {
            var verify = Assert.Single(_cloud.Requests, r => r.Path == VerifyPath);
            using var body = JsonDocument.Parse(verify.Body);
            Assert.Equal("me@example.com", body.RootElement.GetProperty("email").GetString());
            Assert.Equal("chal-1", body.RootElement.GetProperty("challengeId").GetString());
            Assert.Equal("123456", body.RootElement.GetProperty("otpCode").GetString());
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public void Verify_RejectedCode_SaysWrongPasswordOrCode_AndStoresNothing(HttpStatusCode status)
    {
        _cloud.Respond = path => path == VerifyPath ? (status, "") : (HttpStatusCode.OK, "{}");
        var (bridge, registry) = CreateBridge();

        bridge.Tell(Verify(otp: "000000"), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Equal("Wrong password or code. Check your credentials and the email code.", result.Message);
        Assert.Null(result.Next);
        registry.ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    [Fact]
    public void Verify_RateLimited_KeepsTheHostControllersWording()
    {
        _cloud.Respond = path => path == VerifyPath ? (HttpStatusCode.TooManyRequests, "") : (HttpStatusCode.OK, "{}");
        var (bridge, _) = CreateBridge();

        bridge.Tell(Verify(), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal("Dyson temporarily rate-limited the request. Wait a few minutes and try again.", result.Message);
    }

    [Fact]
    public void Verify_WithoutCarriedChallenge_RepliesErrorWithoutCallingTheCloud()
    {
        var (bridge, _) = CreateBridge();

        bridge.Tell(Action("verify", ("password", "pw"), ("otp", "123456"), ("region", "DE"), ("email", "me@example.com")), TestActor);

        Assert.Equal(PluginActionOutcome.Error, ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5)).Outcome);
        lock (_cloud.Requests) Assert.Empty(_cloud.Requests);
    }

    [Fact]
    public void UnknownAction_RepliesError()
    {
        var (bridge, _) = CreateBridge();

        bridge.Tell(Action("nope"), TestActor);

        Assert.Equal(PluginActionOutcome.Error, ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5)).Outcome);
    }

    // ── Status detail (replaces GET /api/dyson/account) ─────────────────────

    [Fact]
    public void DescribeAccount_FollowsTheStoredAccount()
    {
        var settings = new Dictionary<string, string>
        {
            ["account.email"] = "me@example.com",
            ["account.token"] = "tok",
            ["account.manifest"] = """[{"serial":"A","productType":"438"},{"serial":"B","productType":"358K"}]""",
        };

        Assert.Equal("Connected as me@example.com · 2 devices", DysonBridgeActor.DescribeAccount(true, settings));
        Assert.StartsWith("Account not connected", DysonBridgeActor.DescribeAccount(false, settings));
        Assert.StartsWith("Account not connected", DysonBridgeActor.DescribeAccount(true, new Dictionary<string, string>()));
    }

    [Fact]
    public void StatusCarriesTheAccountDetail()
    {
        var statusProbe = CreateTestProbe();
        DistributedPubSub.Get(Sys).Mediator.Tell(new Subscribe("application-status", statusProbe), statusProbe);
        statusProbe.ExpectMsg<SubscribeAck>();
        var (bridge, _) = CreateBridge();

        bridge.Tell(new PluginRegistered("dyson", true, new Dictionary<string, string>
        {
            ["account.email"] = "me@example.com",
            ["account.token"] = "tok",
            ["account.manifest"] = """[{"serial":"A","productType":"438","name":"Office"}]""",
        }, []));

        var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Status == "running");
        Assert.Equal("Connected as me@example.com · 1 device", update.Detail);
    }
}
