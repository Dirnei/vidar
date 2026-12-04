using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit.Xunit2;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Core.Plugins;
using Vidar.Host.Actors;
using Vidar.Host.Api;
using Vidar.Host.Api.Dto;
using Vidar.Host.Persistence;

namespace Vidar.Host.Tests.Api;

public sealed class ApplicationsControllerTests : TestKit
{
    // ApplicationStatusActor.PreStart subscribes via DistributedPubSub, which requires the
    // cluster actor provider to be loaded even though we never actually join a cluster here.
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

    private sealed class FakeRepo : IApplicationConfigRepository
    {
        public ApplicationConfig? Saved;
        public Task<ApplicationConfig?> GetByIdAsync(string id) => Task.FromResult(Saved);
        public Task<List<ApplicationConfig>> GetAllAsync() => Task.FromResult(Saved is null ? new List<ApplicationConfig>() : new List<ApplicationConfig> { Saved });
        public Task UpsertAsync(ApplicationConfig c) { Saved = c; return Task.CompletedTask; }
        public Task DeleteAsync(string id) => Task.CompletedTask;
    }

    private sealed class FakeManifestRepo : IPluginManifestRepository
    {
        public readonly Dictionary<string, PluginManifest> Stored = new();
        public Task<Dictionary<string, PluginManifest>> GetAllAsync() => Task.FromResult(new Dictionary<string, PluginManifest>(Stored));
        public Task<PluginManifest?> GetByIdAsync(string pluginId) => Task.FromResult(Stored.GetValueOrDefault(pluginId));
        public Task UpsertAsync(string pluginId, PluginManifest manifest) { Stored[pluginId] = manifest; return Task.CompletedTask; }
    }

    // Stands in for the plugin registry: records the routed action and answers like a plugin would
    // (or stays silent, to exercise the timeout).
    private sealed class FakeRegistry : ReceiveActor
    {
        public FakeRegistry(IActorRef recorder, PluginActionResult? reply)
        {
            Receive<RouteToPlugin>(msg =>
            {
                recorder.Tell(msg);
                if (reply is not null && msg.Message is InvokePluginAction)
                    Sender.Tell(reply);
            });
        }
    }

    private static readonly PluginManifest Z2mManifest = new(
        "Zigbee2MQTT", "Z", "Zigbee bridge",
        new List<PluginField>
        {
            new("mqttHost", "MQTT Host", DefaultValue: "localhost"),
            new("mqttPassword", "Password", PluginFieldType.Password),
            new("pairingPin", "Pairing PIN", Secret: true),
        },
        new List<PluginAction>
        {
            new("add-device", "Add device", PluginActionKind.AddDevice,
                new List<PluginField>
                {
                    new("host", "IP address", Required: true),
                    new("accessCode", "Access code", PluginFieldType.Password, Required: true),
                    new("note", "Note"),
                }),
        });

    private readonly FakeRepo _repo = new();
    private readonly FakeManifestRepo _manifests = new();
    private readonly IActorRef _statusActor;
    private readonly Microsoft.Extensions.Logging.ILogger<ApplicationsController> _logger =
        Substitute.For<Microsoft.Extensions.Logging.ILogger<ApplicationsController>>();
    private readonly ApplicationsController _sut;

    public ApplicationsControllerTests() : base(TestConfig, "ApplicationsControllerTests")
    {
        _statusActor = Sys.ActorOf(ApplicationStatusActor.Props());
        _sut = CreateSut(TestActor);
    }

    private ApplicationsController CreateSut(IActorRef registry)
    {
        var statusActorProvider = Substitute.For<IRequiredActor<ApplicationStatusActor>>();
        statusActorProvider.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(_statusActor));

        var pluginRegistryProvider = Substitute.For<IRequiredActor<PluginRegistry>>();
        pluginRegistryProvider.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(registry));

        return new ApplicationsController(_repo, _manifests, statusActorProvider, pluginRegistryProvider, _logger);
    }

    private ApplicationsController CreateSutWithPlugin(PluginActionResult? reply) =>
        CreateSut(Sys.ActorOf(Props.Create(() => new FakeRegistry(TestActor, reply))));

    private static InvokeActionRequest Values(params (string Key, string Value)[] values) =>
        new() { Values = values.ToDictionary(v => v.Key, v => v.Value) };

    private async Task<List<ApplicationResponse>> GetAllAsync()
    {
        var ok = Assert.IsType<OkObjectResult>(await _sut.GetAll());
        return Assert.IsType<List<ApplicationResponse>>(ok.Value);
    }

    [Fact]
    public async Task GetAll_RunningPlugin_IncludesItsManifest()
    {
        _manifests.Stored["zigbee2mqtt"] = Z2mManifest;
        _statusActor.Tell(new ApplicationStatusUpdate("zigbee2mqtt", "running", 3, null, ApplicationType.Provider));

        List<ApplicationResponse> apps = new();
        await AwaitAssertAsync(async () =>
        {
            apps = await GetAllAsync();
            Assert.Equal("running", Assert.Single(apps).Status);
        });

        var app = apps[0];
        Assert.Equal("Zigbee2MQTT", app.Manifest.DisplayName);
        Assert.Equal("Z", app.Manifest.Icon);
        Assert.Equal("Zigbee bridge", app.Manifest.Description);
        Assert.Equal(new[] { "mqttHost", "mqttPassword", "pairingPin" }, app.Manifest.Settings.Select(f => f.Key));
        Assert.Equal("localhost", app.Manifest.Settings[0].DefaultValue);
        Assert.Equal("password", app.Manifest.Settings[1].Type);
        Assert.True(app.Manifest.Settings[1].Secret);
        var action = Assert.Single(app.Manifest.Actions);
        Assert.Equal("add-device", action.Kind);
        Assert.True(action.Inputs[0].Required);
    }

    [Fact]
    public async Task GetAll_StoppedPluginWithStoredManifest_IsStillListed()
    {
        // No status announcement, no config: only the last-known manifest.
        _manifests.Stored["zigbee2mqtt"] = Z2mManifest;

        var app = Assert.Single(await GetAllAsync());

        Assert.Equal("zigbee2mqtt", app.Id);
        Assert.Equal("Zigbee2MQTT", app.Manifest.DisplayName);
        Assert.Equal(3, app.Manifest.Settings.Count);
        Assert.Equal("unconfigured", app.Status);
    }

    [Fact]
    public async Task GetAll_PluginWithoutManifest_FallsBackToDefault()
    {
        _repo.Saved = new ApplicationConfig { Id = "legacy", Name = "legacy", Enabled = true };

        var app = Assert.Single(await GetAllAsync());

        Assert.Equal("legacy", app.Manifest.DisplayName);
        Assert.Empty(app.Manifest.Settings);
        Assert.Empty(app.Manifest.Actions);
    }

    [Fact]
    public async Task GetById_IncludesManifest_AndKnowsManifestOnlyApplications()
    {
        _manifests.Stored["zigbee2mqtt"] = Z2mManifest;

        var ok = Assert.IsType<OkObjectResult>(await _sut.GetById("zigbee2mqtt"));
        var response = Assert.IsType<ApplicationResponse>(ok.Value);
        Assert.Equal("Zigbee2MQTT", response.Manifest.DisplayName);

        Assert.IsType<NotFoundResult>(await _sut.GetById("nope"));
    }

    [Fact]
    public async Task GetById_RedactsManifestDeclaredSecret_AndUndeclaredCredentialKey()
    {
        _manifests.Stored["zigbee2mqtt"] = Z2mManifest;
        _repo.Saved = new ApplicationConfig
        {
            Id = "zigbee2mqtt", Name = "zigbee2mqtt", Enabled = true,
            Settings = new Dictionary<string, string>
            {
                ["pairingPin"] = "1234",          // declared secret, name matches no marker
                ["account.token"] = "tok",        // undeclared, credential-looking
                ["mqttHost"] = "broker",
            },
        };

        var ok = Assert.IsType<OkObjectResult>(await _sut.GetById("zigbee2mqtt"));
        var response = Assert.IsType<ApplicationResponse>(ok.Value);

        Assert.Equal(SettingsSecrets.RedactedSentinel, response.Settings["pairingPin"]);
        Assert.Equal(SettingsSecrets.RedactedSentinel, response.Settings["account.token"]);
        Assert.Equal("broker", response.Settings["mqttHost"]);
    }

    [Fact]
    public async Task Update_WithSentinelForDeclaredSecret_PreservesStoredValue()
    {
        _manifests.Stored["zigbee2mqtt"] = Z2mManifest;
        _repo.Saved = new ApplicationConfig
        {
            Id = "zigbee2mqtt", Name = "zigbee2mqtt", Enabled = true,
            Settings = new Dictionary<string, string> { ["pairingPin"] = "1234", ["mqttHost"] = "old" },
        };

        var result = await _sut.Update("zigbee2mqtt", new UpdateApplicationRequest
        {
            Enabled = true,
            Settings = new Dictionary<string, string>
            {
                ["pairingPin"] = SettingsSecrets.RedactedSentinel,
                ["mqttHost"] = "new",
            },
        });

        Assert.IsType<NoContentResult>(result);
        Assert.Equal("1234", _repo.Saved!.Settings["pairingPin"]);
        Assert.Equal("new", _repo.Saved.Settings["mqttHost"]);
    }

    [Fact]
    public async Task InvokeAction_UnknownApplication_Returns404_WithoutContactingPlugin()
    {
        var sut = CreateSutWithPlugin(new PluginActionResult(PluginActionOutcome.Ok, "x"));

        var result = await sut.InvokeAction("nope", "add-device", Values(("host", "1.2.3.4")));

        Assert.IsType<NotFoundObjectResult>(result);
        ExpectNoMsg(TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public async Task InvokeAction_UnknownAction_Returns404_WithoutContactingPlugin()
    {
        _manifests.Stored["zigbee2mqtt"] = Z2mManifest;
        var sut = CreateSutWithPlugin(new PluginActionResult(PluginActionOutcome.Ok, "x"));

        var result = await sut.InvokeAction("zigbee2mqtt", "nope", Values(("host", "1.2.3.4")));

        Assert.IsType<NotFoundObjectResult>(result);
        ExpectNoMsg(TimeSpan.FromMilliseconds(200));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task InvokeAction_MissingRequiredInput_Returns400NamingIt(string? accessCode)
    {
        _manifests.Stored["zigbee2mqtt"] = Z2mManifest;
        var sut = CreateSutWithPlugin(new PluginActionResult(PluginActionOutcome.Ok, "x"));
        var request = accessCode is null
            ? Values(("host", "1.2.3.4"))
            : Values(("host", "1.2.3.4"), ("accessCode", accessCode));

        var result = await sut.InvokeAction("zigbee2mqtt", "add-device", request);

        var bad = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Contains("Access code", System.Text.Json.JsonSerializer.Serialize(bad.Value));
        ExpectNoMsg(TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public async Task InvokeAction_NullBody_Returns400ForFirstRequiredInput()
    {
        _manifests.Stored["zigbee2mqtt"] = Z2mManifest;
        var sut = CreateSutWithPlugin(new PluginActionResult(PluginActionOutcome.Ok, "x"));

        var result = await sut.InvokeAction("zigbee2mqtt", "add-device", null);

        var bad = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Contains("IP address", System.Text.Json.JsonSerializer.Serialize(bad.Value));
    }

    [Fact]
    public async Task InvokeAction_TrimsValues_DropsUnknownKeys_AndReturnsPluginResult()
    {
        _manifests.Stored["zigbee2mqtt"] = Z2mManifest;
        var sut = CreateSutWithPlugin(new PluginActionResult(PluginActionOutcome.Pending, "accept on device"));

        var result = await sut.InvokeAction("zigbee2mqtt", "add-device",
            Values(("host", "  1.2.3.4 "), ("accessCode", " abc "), ("rogue", "x")));

        var routed = ExpectMsg<RouteToPlugin>();
        Assert.Equal("zigbee2mqtt", routed.PluginId);
        var invoked = Assert.IsType<InvokePluginAction>(routed.Message);
        Assert.Equal("add-device", invoked.ActionId);
        Assert.Equal("1.2.3.4", invoked.Values["host"]);
        Assert.Equal("abc", invoked.Values["accessCode"]);
        Assert.False(invoked.Values.ContainsKey("rogue"));
        Assert.False(invoked.Values.ContainsKey("note"));   // optional, not submitted

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<ActionResultResponse>(ok.Value);
        Assert.Equal("pending", body.Outcome);
        Assert.Equal("accept on device", body.Message);
    }

    [Fact]
    public async Task InvokeAction_PluginReportsError_Returns200WithErrorOutcome()
    {
        _manifests.Stored["zigbee2mqtt"] = Z2mManifest;
        var sut = CreateSutWithPlugin(new PluginActionResult(PluginActionOutcome.Error, "cannot reach device"));

        var result = await sut.InvokeAction("zigbee2mqtt", "add-device", Values(("host", "1.2.3.4"), ("accessCode", "abc")));

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<ActionResultResponse>(ok.Value);
        Assert.Equal("error", body.Outcome);
        Assert.Equal("cannot reach device", body.Message);
    }

    [Fact]
    public async Task InvokeAction_PluginDoesNotAnswer_Returns200ErrorAfterTimeout()
    {
        _manifests.Stored["zigbee2mqtt"] = Z2mManifest;
        var sut = CreateSutWithPlugin(reply: null);
        sut.ActionTimeout = TimeSpan.FromMilliseconds(300);

        var result = await sut.InvokeAction("zigbee2mqtt", "add-device", Values(("host", "1.2.3.4"), ("accessCode", "abc")));

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<ActionResultResponse>(ok.Value);
        Assert.Equal("error", body.Outcome);
        Assert.Contains("integration did not answer", body.Message);
    }

    [Fact]
    public void ActionTimeout_DefaultsTo20Seconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(20), _sut.ActionTimeout);
    }

    // The action endpoint must never log input values: they can be access codes or passwords.
    [Fact]
    public async Task InvokeAction_DoesNotLogInputValues()
    {
        _manifests.Stored["zigbee2mqtt"] = Z2mManifest;
        var sut = CreateSutWithPlugin(new PluginActionResult(PluginActionOutcome.Ok, "done"));

        await sut.InvokeAction("zigbee2mqtt", "add-device", Values(("host", "9.9.9.9"), ("accessCode", "s3cr3t-code")));

        Assert.NotEmpty(_logger.ReceivedCalls());
        foreach (var call in _logger.ReceivedCalls())
        {
            var text = string.Join(" ", call.GetArguments().Select(a => a?.ToString()));
            Assert.DoesNotContain("s3cr3t-code", text);
            Assert.DoesNotContain("9.9.9.9", text);
        }
    }

    [Fact]
    public async Task GetById_RedactsSecretSetting()
    {
        _repo.Saved = new ApplicationConfig
        {
            Id = "zigbee2mqtt",
            Name = "Zigbee2MQTT",
            Enabled = true,
            Settings = new Dictionary<string, string>
            {
                ["mqttPassword"] = "supersecret",
                ["baseTopic"] = "zigbee2mqtt",
            },
        };

        var result = await _sut.GetById("zigbee2mqtt");

        var ok = Assert.IsType<OkObjectResult>(result);
        var response = Assert.IsType<ApplicationResponse>(ok.Value);
        Assert.Equal(SettingsSecrets.RedactedSentinel, response.Settings["mqttPassword"]);
        Assert.Equal("zigbee2mqtt", response.Settings["baseTopic"]);
    }

    [Fact]
    public async Task Update_WithSentinel_PreservesStoredSecret()
    {
        _repo.Saved = new ApplicationConfig
        {
            Id = "zigbee2mqtt",
            Name = "Zigbee2MQTT",
            Enabled = true,
            Settings = new Dictionary<string, string>
            {
                ["mqttPassword"] = "realsecret",
                ["baseTopic"] = "old-topic",
            },
        };

        var request = new UpdateApplicationRequest
        {
            Enabled = true,
            Settings = new Dictionary<string, string>
            {
                ["mqttPassword"] = SettingsSecrets.RedactedSentinel,
                ["baseTopic"] = "new-topic",
            },
        };

        var result = await _sut.Update("zigbee2mqtt", request);

        Assert.IsType<NoContentResult>(result);
        Assert.Equal("realsecret", _repo.Saved!.Settings["mqttPassword"]);
        Assert.Equal("new-topic", _repo.Saved.Settings["baseTopic"]);
    }
}
