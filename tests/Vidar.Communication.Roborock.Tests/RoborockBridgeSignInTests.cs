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

namespace Vidar.Communication.Roborock.Tests;

// The Roborock account sign-in used to live in the host (/api/roborock/login, request-code,
// code-login). It is now three plugin actions; what they store must be exactly what the host
// controller stored, so the bridge and the roborock2mqtt sidecar keep reading the same keys and
// no account has to sign in again.
public sealed class RoborockBridgeSignInTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://RoborockBridgeSignInTests@127.0.0.1:2572""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    public RoborockBridgeSignInTests() : base(TestConfig, "RoborockBridgeSignInTests") { }

    private readonly IRoborockAuth _auth = Substitute.For<IRoborockAuth>();

    private static readonly RoborockAuthResult AuthResult = new("the-user-data-json", new[]
    {
        new RoborockManifestEntry("duid-1", "Downstairs", "roborock.vacuum.a187", "LOCALKEY", "192.168.1.50"),
    });

    private (IActorRef Bridge, TestProbe Registry) CreateBridge()
    {
        var pluginRegistry = CreateTestProbe();
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(pluginRegistry);
        registry.Register<DeviceTwinRegion>(CreateTestProbe());
        var bridge = Sys.ActorOf(RoborockBridgeActor.Props("127.0.0.1", 1, "roborock2mqtt", _auth));
        pluginRegistry.ExpectMsg<RegisterPlugin>();
        return (bridge, pluginRegistry);
    }

    private static InvokePluginAction Action(string id, params (string Key, string Value)[] values) =>
        new(id, values.ToDictionary(v => v.Key, v => v.Value));

    // Verbatim what RoborockController.PersistAndNotify (removed from the host) put into
    // ApplicationConfig.Settings, with Enabled = true.
    private static Dictionary<string, string> WhatTheHostControllerWrote(string email, RoborockAuthResult result) => new()
    {
        ["account.email"] = email,
        ["account.userData"] = result.UserDataJson,
        ["account.manifest"] = JsonSerializer.Serialize(result.Devices.Select(d => new
        {
            duid = d.Duid, name = d.Name, model = d.Model, localKey = d.LocalKey, ip = d.Ip,
        })),
    };

    private static void AssertStoredLikeTheHostController(UpdatePluginSettings stored, string email, RoborockAuthResult result)
    {
        Assert.Equal("roborock", stored.PluginId);
        Assert.True(stored.Enabled);
        Assert.Null(stored.Remove);
        Assert.Equal(WhatTheHostControllerWrote(email, result), stored.Set);
        Assert.Equal(new[] { "account.email", "account.userData", "account.manifest" }, stored.Set.Keys);
    }

    // ── Flow 1: password ────────────────────────────────────────────────────

    [Fact]
    public void PasswordSignIn_StoresExactlyTheKeysTheHostControllerWrote_AndEnables()
    {
        _auth.PasswordLoginAsync("user@test.com", "pass123", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(AuthResult));
        var (bridge, registry) = CreateBridge();

        bridge.Tell(Action("sign-in", ("email", "user@test.com"), ("password", "pass123")), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.Equal(new[] { "Downstairs (roborock.vacuum.a187)" }, result.Details);
        Assert.Null(result.Next);

        var stored = registry.ExpectMsg<UpdatePluginSettings>(TimeSpan.FromSeconds(5));
        AssertStoredLikeTheHostController(stored, "user@test.com", AuthResult);
        Assert.Equal("the-user-data-json", stored.Set["account.userData"]);
        Assert.Equal(
            """[{"duid":"duid-1","name":"Downstairs","model":"roborock.vacuum.a187","localKey":"LOCALKEY","ip":"192.168.1.50"}]""",
            stored.Set["account.manifest"]);

        // The stored manifest is what the bridge parses back into its devices.
        var (cred, _) = Assert.Single(RoborockBridgeActor.ParseManifest(stored.Set));
        Assert.Equal("duid-1", cred.Duid);
        Assert.Equal("LOCALKEY", cred.LocalKey);
        Assert.Equal("192.168.1.50", cred.Ip);
        Assert.Equal("the-user-data-json", RoborockBridgeActor.AccountUserData(stored.Set));
    }

    // ── Flow 2: emailed code, step 1 ────────────────────────────────────────

    [Fact]
    public void SignInCode_AsksForTheCode_AndNamesEnterCodeAsFollowUpCarryingTheEmail()
    {
        _auth.RequestCodeAsync("user@test.com", Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        var (bridge, registry) = CreateBridge();

        bridge.Tell(Action("sign-in-code", ("email", "user@test.com")), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.Contains("user@test.com", result.Message);
        Assert.Equal("enter-code", result.Next!.ActionId);
        Assert.Equal(new Dictionary<string, string> { ["email"] = "user@test.com" }, result.Next.Values);

        _auth.Received(1).RequestCodeAsync("user@test.com", Arg.Any<CancellationToken>());
        // Nothing is stored until the code has been accepted.
        registry.ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    // ── Flow 2: emailed code, step 2 ────────────────────────────────────────

    [Fact]
    public void EnterCode_StoresExactlyTheKeysTheHostControllerWrote_AndEnables()
    {
        var codeResult = new RoborockAuthResult("code-user-data", new[]
        {
            new RoborockManifestEntry("duid-2", "Upstairs", "roborock.vacuum.a187", "KEY2", ""),
        });
        _auth.CodeLoginAsync("user@test.com", "123456", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(codeResult));
        var (bridge, registry) = CreateBridge();

        // "email" is not an input of this step: it arrives as a value carried from "sign-in-code".
        bridge.Tell(Action("enter-code", ("code", "123456"), ("email", "user@test.com")), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.Equal(new[] { "Upstairs (roborock.vacuum.a187)" }, result.Details);

        var stored = registry.ExpectMsg<UpdatePluginSettings>(TimeSpan.FromSeconds(5));
        AssertStoredLikeTheHostController(stored, "user@test.com", codeResult);
        Assert.Equal(
            """[{"duid":"duid-2","name":"Upstairs","model":"roborock.vacuum.a187","localKey":"KEY2","ip":""}]""",
            stored.Set["account.manifest"]);
    }

    // ── Error wording (RoborockController.AuthError) ────────────────────────

    public static TheoryData<string, HttpStatusCode, string> UpstreamFailures()
    {
        const string rejected = "Roborock rejected the sign-in. Re-check the email/password (or code) and try again.";
        const string rateLimited = "Roborock temporarily rate-limited the request. Wait a few minutes and try again.";
        var data = new TheoryData<string, HttpStatusCode, string>();
        foreach (var action in new[] { "sign-in", "sign-in-code", "enter-code" })
        {
            data.Add(action, HttpStatusCode.Unauthorized, rejected);
            data.Add(action, HttpStatusCode.Forbidden, rejected);
            data.Add(action, HttpStatusCode.TooManyRequests, rateLimited);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(UpstreamFailures))]
    public void UpstreamFailure_KeepsTheHostControllersWording_AndStoresNothing(
        string actionId, HttpStatusCode status, string expected)
    {
        var failure = new HttpRequestException("nope", null, status);
        _auth.PasswordLoginAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<RoborockAuthResult>(_ => throw failure);
        _auth.CodeLoginAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<RoborockAuthResult>(_ => throw failure);
        _auth.RequestCodeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException(failure));
        var (bridge, registry) = CreateBridge();

        bridge.Tell(Action(actionId, ("email", "user@test.com"), ("password", "x"), ("code", "000000")), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Equal(expected, result.Message);
        Assert.Null(result.Next);
        registry.ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    [Theory]
    [InlineData("sign-in")]         // no email
    [InlineData("sign-in-code")]    // no email
    [InlineData("enter-code")]      // no email carried
    public void MissingEmail_RepliesErrorWithoutCallingTheSidecar(string actionId)
    {
        var (bridge, _) = CreateBridge();

        bridge.Tell(Action(actionId, ("password", "x"), ("code", "000000")), TestActor);

        Assert.Equal(PluginActionOutcome.Error, ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5)).Outcome);
        Assert.Empty(_auth.ReceivedCalls());
    }

    [Fact]
    public void UnknownAction_RepliesError()
    {
        var (bridge, _) = CreateBridge();

        bridge.Tell(Action("nope"), TestActor);

        Assert.Equal(PluginActionOutcome.Error, ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5)).Outcome);
    }

    // ── Status detail (replaces GET /api/roborock/account) ──────────────────

    [Fact]
    public void DescribeAccount_FollowsTheStoredAccount()
    {
        var settings = WhatTheHostControllerWrote("me@example.com", AuthResult);

        Assert.Equal("Connected as me@example.com · 1 device", RoborockBridgeActor.DescribeAccount(true, settings));
        Assert.StartsWith("Account not connected", RoborockBridgeActor.DescribeAccount(false, settings));
        Assert.StartsWith("Account not connected", RoborockBridgeActor.DescribeAccount(true, new Dictionary<string, string>()));
    }

    [Fact]
    public void StatusCarriesTheAccountDetail()
    {
        var statusProbe = CreateTestProbe();
        DistributedPubSub.Get(Sys).Mediator.Tell(new Subscribe("application-status", statusProbe), statusProbe);
        statusProbe.ExpectMsg<SubscribeAck>();
        var (bridge, _) = CreateBridge();

        bridge.Tell(new PluginRegistered("roborock", true, WhatTheHostControllerWrote("me@example.com", AuthResult), []));

        var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Status == "running");
        Assert.Equal("Connected as me@example.com · 1 device", update.Detail);
    }
}
