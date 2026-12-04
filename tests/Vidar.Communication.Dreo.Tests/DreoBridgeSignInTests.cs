using System.Net;
using System.Text.Json;
using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using NSubstitute;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;
using PluginRegistry = Vidar.Core.Plugins.PluginRegistry;

namespace Vidar.Communication.Dreo.Tests;

// The Dreo account sign-in used to live in the host (POST /api/dreo/login). It is now the
// plugin's "sign-in" action; what it stores must be exactly what the host controller stored, so
// that the bridge and the dreo2mqtt sidecar keep reading the same keys and no account has to
// sign in again.
public sealed class DreoBridgeSignInTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://DreoBridgeSignInTests@127.0.0.1:2571""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    public DreoBridgeSignInTests() : base(TestConfig, "DreoBridgeSignInTests") { }

    private readonly IDreoAuth _auth = Substitute.For<IDreoAuth>();

    private (IActorRef Bridge, TestProbe Registry) CreateBridge()
    {
        var pluginRegistry = CreateTestProbe();
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(pluginRegistry);
        registry.Register<DeviceTwinRegion>(CreateTestProbe());
        var bridge = Sys.ActorOf(DreoBridgeActor.Props("127.0.0.1", 1, "dreo2mqtt", _auth));
        pluginRegistry.ExpectMsg<RegisterPlugin>();
        return (bridge, pluginRegistry);
    }

    private static InvokePluginAction SignIn(string email, string password) =>
        new("sign-in", new Dictionary<string, string> { ["email"] = email, ["password"] = password });

    // Verbatim what DreoController.PersistAndNotify (removed from the host) put into
    // ApplicationConfig.Settings, with Enabled = true.
    private static Dictionary<string, string> WhatTheHostControllerWrote(string email, DreoAuthResult result) => new()
    {
        ["account.email"] = email,
        ["account.token"] = result.TokenJson,
        ["account.region"] = result.Region,
        ["account.manifest"] = JsonSerializer.Serialize(result.Devices.Select(d => new
        {
            serial = d.Serial, model = d.Model, name = d.Name,
        })),
    };

    [Fact]
    public void SignIn_StoresExactlyTheKeysTheHostControllerWrote_AndEnables()
    {
        var authResult = new DreoAuthResult("the-token-json", "eu", new[]
        {
            new DreoManifestEntry("S1", "DR-HCF001S", "Living Room Fan"),
            new DreoManifestEntry("S2", "DR-HCF002S", "Büro"),
        });
        _auth.PasswordLoginAsync("user@test.com", "pass123", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(authResult));
        var (bridge, registry) = CreateBridge();

        bridge.Tell(SignIn("user@test.com", "pass123"), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);

        var stored = registry.ExpectMsg<UpdatePluginSettings>(TimeSpan.FromSeconds(5));
        Assert.Equal("dreo", stored.PluginId);
        Assert.True(stored.Enabled);
        Assert.Null(stored.Remove);
        Assert.Equal(WhatTheHostControllerWrote("user@test.com", authResult), stored.Set);

        // And spelled out, so a change to either side of the comparison above is still caught.
        Assert.Equal(new[] { "account.email", "account.token", "account.region", "account.manifest" }, stored.Set.Keys);
        Assert.Equal("user@test.com", stored.Set["account.email"]);
        Assert.Equal("the-token-json", stored.Set["account.token"]);
        Assert.Equal("eu", stored.Set["account.region"]);
        Assert.Equal(
            """[{"serial":"S1","model":"DR-HCF001S","name":"Living Room Fan"},{"serial":"S2","model":"DR-HCF002S","name":"B\u00FCro"}]""",
            stored.Set["account.manifest"]);

        // The stored manifest is what the bridge parses back into its devices.
        var parsed = DreoBridgeActor.ParseManifest(stored.Set);
        Assert.Equal(new[] { "S1", "S2" }, parsed.Select(p => p.Cred.Serial));
    }

    [Fact]
    public void SignIn_RepliesWithOneDetailLinePerDevice()
    {
        _auth.PasswordLoginAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new DreoAuthResult("tok", "eu", new[]
            {
                new DreoManifestEntry("S1", "DR-HCF001S", "Living Room Fan"),
                new DreoManifestEntry("S2", "", "Bedroom Fan"),
            })));
        var (bridge, _) = CreateBridge();

        bridge.Tell(SignIn("user@test.com", "pass123"), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.Contains("Found 2 devices", result.Message);
        Assert.Equal(new[] { "Living Room Fan (DR-HCF001S)", "Bedroom Fan" }, result.Details);
        Assert.Null(result.Next);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "Dreo rejected the sign-in. Re-check the email/password and try again.")]
    [InlineData(HttpStatusCode.Forbidden, "Dreo rejected the sign-in. Re-check the email/password and try again.")]
    [InlineData(HttpStatusCode.TooManyRequests, "Dreo temporarily rate-limited the request. Wait a few minutes and try again.")]
    public void SignIn_UpstreamFailure_KeepsTheHostControllersWording_AndStoresNothing(HttpStatusCode status, string expected)
    {
        _auth.PasswordLoginAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<DreoAuthResult>(_ => throw new HttpRequestException("nope", null, status));
        var (bridge, registry) = CreateBridge();

        bridge.Tell(SignIn("user@test.com", "wrong"), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Equal(expected, result.Message);
        registry.ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    [Fact]
    public void SignIn_SidecarUnreachable_RepliesWithTheUpstreamMessage()
    {
        _auth.PasswordLoginAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<DreoAuthResult>(_ => throw new HttpRequestException("Connection refused (dreo2mqtt:8896)"));
        var (bridge, _) = CreateBridge();

        bridge.Tell(SignIn("user@test.com", "pass123"), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Equal("Connection refused (dreo2mqtt:8896)", result.Message);
    }

    [Theory]
    [InlineData("", "pw")]
    [InlineData("user@test.com", "")]
    public void SignIn_MissingInput_RepliesErrorWithoutCallingTheSidecar(string email, string password)
    {
        var (bridge, _) = CreateBridge();

        bridge.Tell(SignIn(email, password), TestActor);

        Assert.Equal(PluginActionOutcome.Error, ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5)).Outcome);
        _auth.DidNotReceiveWithAnyArgs().PasswordLoginAsync(default!, default!, default);
    }

    [Fact]
    public void UnknownAction_RepliesError()
    {
        var (bridge, _) = CreateBridge();

        bridge.Tell(new InvokePluginAction("nope", new Dictionary<string, string>()), TestActor);

        Assert.Equal(PluginActionOutcome.Error, ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5)).Outcome);
    }

    // ── Status detail (replaces GET /api/dreo/account) ──────────────────────

    [Fact]
    public void DescribeAccount_ConnectedAccount_NamesEmailAndDeviceCount()
    {
        var settings = new Dictionary<string, string>
        {
            ["account.email"] = "me@example.com",
            ["account.manifest"] = """[{"serial":"S1"},{"serial":"S2"},{"serial":"S3"}]""",
        };

        Assert.Equal("Connected as me@example.com · 3 devices", DreoBridgeActor.DescribeAccount(true, settings));
        Assert.Equal("Connected as me@example.com · 1 device", DreoBridgeActor.DescribeAccount(true,
            new Dictionary<string, string> { ["account.email"] = "me@example.com", ["account.manifest"] = """[{"serial":"S1"}]""" }));
    }

    [Fact]
    public void DescribeAccount_NoAccountOrDisabled_SaysNotConnected()
    {
        var withAccount = new Dictionary<string, string> { ["account.email"] = "me@example.com" };

        Assert.StartsWith("Account not connected", DreoBridgeActor.DescribeAccount(true, new Dictionary<string, string>()));
        Assert.StartsWith("Account not connected", DreoBridgeActor.DescribeAccount(false, withAccount));
    }

    [Fact]
    public void StatusCarriesTheAccountDetail()
    {
        var statusProbe = CreateTestProbe();
        DistributedPubSub.Get(Sys).Mediator.Tell(new Subscribe("application-status", statusProbe), statusProbe);
        statusProbe.ExpectMsg<SubscribeAck>();
        var (bridge, _) = CreateBridge();

        bridge.Tell(new PluginRegistered("dreo", true, new Dictionary<string, string>
        {
            ["account.email"] = "me@example.com",
            ["account.manifest"] = """[{"serial":"ABC123","model":"DR-HCF001S","name":"Fan"}]""",
        }, []));

        var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Status == "running");
        Assert.Equal("Connected as me@example.com · 1 device", update.Detail);
    }
}
