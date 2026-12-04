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

    // ── UI cards ─────────────────────────────────────────────────────────

    [Fact]
    public async Task GetAll_PluginWithCards_ReturnsThemWithAReadyToImportUrl()
    {
        _manifests.Stored["tv-plugin"] = new PluginManifest(
            "TV", "T", "", new List<PluginField>(), new List<PluginAction>(),
            Ui: new PluginUi(new List<PluginUiCard>
            {
                new("card.js", DeviceClass: "tv", Version: "0123456789abcdef"),
                new("remote.js", CapabilityTypes: new List<string> { "media.volume" },
                    CoversAll: false, Covers: new List<string> { "media.volume", "media.mute" },
                    Version: "fedcba9876543210"),
                // Never stamped with a version: cannot be addressed, so it is not offered.
                new("unbuilt.js"),
            }));

        var app = Assert.Single(await GetAllAsync());

        Assert.Equal(2, app.Manifest.Ui.Cards.Count);
        var card = app.Manifest.Ui.Cards[0];
        Assert.Equal("card.js", card.Asset);
        Assert.Equal("/api/applications/tv-plugin/ui/0123456789abcdef/card.js", card.Url);
        Assert.Equal("tv", card.DeviceClass);
        Assert.Null(card.CapabilityTypes);
        Assert.True(card.CoversAll);
        Assert.Null(card.Covers);

        var remote = app.Manifest.Ui.Cards[1];
        Assert.Equal("/api/applications/tv-plugin/ui/fedcba9876543210/remote.js", remote.Url);
        Assert.Null(remote.DeviceClass);
        Assert.Equal(new[] { "media.volume" }, remote.CapabilityTypes);
        Assert.False(remote.CoversAll);
        Assert.Equal(new[] { "media.volume", "media.mute" }, remote.Covers);
    }

    [Fact]
    public async Task GetAll_PluginWithoutCards_ReturnsAnEmptyCardList()
    {
        _manifests.Stored["zigbee2mqtt"] = Z2mManifest;

        var app = Assert.Single(await GetAllAsync());

        Assert.Empty(app.Manifest.Ui.Cards);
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
    public async Task InvokeAction_TrimsValues_ForwardsCarriedKeys_AndReturnsPluginResult()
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
        // Undeclared keys are forwarded: a follow-up step receives the values carried from the
        // previous step this way.
        Assert.Equal("x", invoked.Values["rogue"]);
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
        _manifests.Stored["zigbee2mqtt"] = new PluginManifest("Zigbee2MQTT", "Z", "",
            new List<PluginField> { new("mqttPassword", "Password", PluginFieldType.Password), new("baseTopic", "Base topic") },
            new List<PluginAction>());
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

    // ── Merge on save ───────────────────────────────────────────────────────

    private static readonly PluginManifest AccountManifest = new(
        "Account Plugin", "A", "Signs in to an account",
        new List<PluginField>(),
        new List<PluginAction>
        {
            new("sign-in", "Sign in", PluginActionKind.General,
                new List<PluginField> { new("email", "Email", Required: true) }),
            new("verify", "Verify", PluginActionKind.Step,
                new List<PluginField> { new("code", "Code", Required: true) }),
        });

    // The bug this fixes: toggling an account-based integration sent `{}` and wiped its token.
    [Fact]
    public async Task Update_ToggleWithEmptyBody_KeepsUndeclaredToken()
    {
        _manifests.Stored["acct"] = AccountManifest;
        _repo.Saved = new ApplicationConfig
        {
            Id = "acct", Name = "acct", Enabled = true,
            Settings = new Dictionary<string, string>
            {
                ["account.email"] = "a@b.c",
                ["account.token"] = "tok",
                ["account.manifest"] = "[]",
            },
        };

        var result = await _sut.Update("acct", new UpdateApplicationRequest
        {
            Enabled = false,
            Settings = new Dictionary<string, string>(),
        });

        Assert.IsType<NoContentResult>(result);
        Assert.False(_repo.Saved!.Enabled);
        Assert.Equal("tok", _repo.Saved.Settings["account.token"]);
        Assert.Equal("a@b.c", _repo.Saved.Settings["account.email"]);
        Assert.Equal("[]", _repo.Saved.Settings["account.manifest"]);

        // The plugin is told the merged settings, not the request body.
        var routed = ExpectMsg<RouteToPlugin>();
        var changed = Assert.IsType<IntegrationConfigChanged>(routed.Message);
        Assert.False(changed.Enabled);
        Assert.Equal("tok", changed.Settings["account.token"]);
    }

    [Fact]
    public async Task Update_NullSettings_KeepsEverything()
    {
        _manifests.Stored["zigbee2mqtt"] = Z2mManifest;
        _repo.Saved = new ApplicationConfig
        {
            Id = "zigbee2mqtt", Name = "zigbee2mqtt", Enabled = false,
            Settings = new Dictionary<string, string> { ["mqttHost"] = "broker", ["devices"] = "[1,2]" },
        };

        await _sut.Update("zigbee2mqtt", new UpdateApplicationRequest { Enabled = true, Settings = null });

        Assert.True(_repo.Saved!.Enabled);
        Assert.Equal("broker", _repo.Saved.Settings["mqttHost"]);
        Assert.Equal("[1,2]", _repo.Saved.Settings["devices"]);
    }

    [Fact]
    public async Task Update_DeclaredKeyUpdated_UndeclaredStoredKeyKept_UndeclaredRequestKeyIgnored()
    {
        _manifests.Stored["zigbee2mqtt"] = Z2mManifest;
        _repo.Saved = new ApplicationConfig
        {
            Id = "zigbee2mqtt", Name = "zigbee2mqtt", Enabled = true,
            Settings = new Dictionary<string, string>
            {
                ["mqttHost"] = "old",
                ["devices"] = "[1,2]",            // stored by the plugin, no manifest field
            },
        };

        await _sut.Update("zigbee2mqtt", new UpdateApplicationRequest
        {
            Enabled = true,
            Settings = new Dictionary<string, string>
            {
                ["mqttHost"] = "new",
                ["devices"] = "overwritten",      // not a declared field: ignored
                ["rogue"] = "x",                  // not a declared field: ignored
            },
        });

        Assert.Equal("new", _repo.Saved!.Settings["mqttHost"]);
        Assert.Equal("[1,2]", _repo.Saved.Settings["devices"]);
        Assert.False(_repo.Saved.Settings.ContainsKey("rogue"));
    }

    // ── Status detail ───────────────────────────────────────────────────────

    [Fact]
    public async Task GetAll_ReturnsStatusDetail()
    {
        _manifests.Stored["acct"] = AccountManifest;
        _statusActor.Tell(new ApplicationStatusUpdate("acct", "running", 3, null, ApplicationType.Provider,
            "Connected as a@b.c \u00B7 3 devices"));

        await AwaitAssertAsync(async () =>
        {
            var app = Assert.Single(await GetAllAsync());
            Assert.Equal("Connected as a@b.c \u00B7 3 devices", app.Detail);
        });
    }

    [Fact]
    public async Task GetAll_PluginNotRunning_ReturnsNoDetail()
    {
        _manifests.Stored["acct"] = AccountManifest;

        var app = Assert.Single(await GetAllAsync());

        Assert.Null(app.Detail);
    }

    // ── Manifest extensions on the wire ─────────────────────────────────────

    [Fact]
    public async Task GetAll_MapsSelectOptions_StepKind_DeviceSettings_AndOAuth()
    {
        _manifests.Stored["rich"] = new PluginManifest(
            "Rich", "R", "",
            new List<PluginField>(),
            new List<PluginAction>
            {
                new("sign-in", "Sign in", PluginActionKind.General,
                    new List<PluginField>
                    {
                        new("region", "Region", PluginFieldType.Select, Options: new List<PluginFieldOption>
                        {
                            new("EU", "Europe"), new("US", "United States"),
                        }),
                    }),
                new("verify", "Verify", PluginActionKind.Step, new List<PluginField>()),
            },
            DeviceSettings: new List<PluginField> { new("host", "Host / IP") },
            OAuth: new PluginOAuth("https://example.test/authorize", "a b"));

        var app = Assert.Single(await GetAllAsync());

        var region = app.Manifest.Actions[0].Inputs[0];
        Assert.Equal("select", region.Type);
        Assert.Equal(new[] { "EU", "US" }, region.Options!.Select(o => o.Value));
        Assert.Equal(new[] { "Europe", "United States" }, region.Options!.Select(o => o.Label));
        Assert.Equal("step", app.Manifest.Actions[1].Kind);
        Assert.Equal("host", Assert.Single(app.Manifest.DeviceSettings).Key);
        Assert.Equal("https://example.test/authorize", app.Manifest.OAuth!.AuthorizeEndpoint);
        Assert.Equal("a b", app.Manifest.OAuth.Scopes);
    }

    [Fact]
    public async Task GetAll_ManifestWithoutExtensions_HasEmptyDeviceSettingsAndNoOAuth()
    {
        _manifests.Stored["zigbee2mqtt"] = Z2mManifest;

        var app = Assert.Single(await GetAllAsync());

        Assert.Empty(app.Manifest.DeviceSettings);
        Assert.Null(app.Manifest.OAuth);
        Assert.Null(app.Manifest.Settings[0].Options);
    }

    // ── Follow-up steps ─────────────────────────────────────────────────────

    [Fact]
    public async Task InvokeAction_MapsDetailsAndNextIntoResponse()
    {
        _manifests.Stored["acct"] = AccountManifest;
        var sut = CreateSutWithPlugin(new PluginActionResult(PluginActionOutcome.Ok, "Code sent",
            new List<string> { "one", "two" },
            new PluginActionNext("verify", new Dictionary<string, string> { ["email"] = "a@b.c", ["challengeId"] = "c1" })));

        var result = await sut.InvokeAction("acct", "sign-in", Values(("email", "a@b.c")));

        var body = Assert.IsType<ActionResultResponse>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Equal("ok", body.Outcome);
        Assert.Equal(new[] { "one", "two" }, body.Details);
        Assert.Equal("verify", body.Next!.ActionId);
        Assert.Equal("c1", body.Next.Values["challengeId"]);
        Assert.Equal("a@b.c", body.Next.Values["email"]);
    }

    [Fact]
    public async Task InvokeAction_StepReceivesDeclaredInputAndCarriedValues()
    {
        _manifests.Stored["acct"] = AccountManifest;
        var sut = CreateSutWithPlugin(new PluginActionResult(PluginActionOutcome.Ok, "done"));

        await sut.InvokeAction("acct", "verify", Values(("code", " 123456 "), ("challengeId", "c1"), ("email", "a@b.c")));

        var invoked = Assert.IsType<InvokePluginAction>(ExpectMsg<RouteToPlugin>().Message);
        Assert.Equal("verify", invoked.ActionId);
        Assert.Equal("123456", invoked.Values["code"]);
        Assert.Equal("c1", invoked.Values["challengeId"]);
        Assert.Equal("a@b.c", invoked.Values["email"]);
    }

    [Fact]
    public async Task InvokeAction_StepWithOnlyCarriedValues_StillRequiresItsDeclaredInput()
    {
        _manifests.Stored["acct"] = AccountManifest;
        var sut = CreateSutWithPlugin(new PluginActionResult(PluginActionOutcome.Ok, "done"));

        var result = await sut.InvokeAction("acct", "verify", Values(("challengeId", "c1")));

        var bad = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Contains("Code", System.Text.Json.JsonSerializer.Serialize(bad.Value));
        ExpectNoMsg(TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public async Task InvokeAction_NextNamingUnknownAction_BecomesError()
    {
        _manifests.Stored["acct"] = AccountManifest;
        var sut = CreateSutWithPlugin(new PluginActionResult(PluginActionOutcome.Ok, "Code sent",
            Next: new PluginActionNext("does-not-exist", new Dictionary<string, string>())));

        var result = await sut.InvokeAction("acct", "sign-in", Values(("email", "a@b.c")));

        var body = Assert.IsType<ActionResultResponse>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Equal("error", body.Outcome);
        Assert.Null(body.Next);
    }

    [Fact]
    public async Task InvokeAction_ResultWithoutExtras_HasNoDetailsAndNoNext()
    {
        _manifests.Stored["acct"] = AccountManifest;
        var sut = CreateSutWithPlugin(new PluginActionResult(PluginActionOutcome.Ok, "done"));

        var result = await sut.InvokeAction("acct", "sign-in", Values(("email", "a@b.c")));

        var body = Assert.IsType<ActionResultResponse>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Null(body.Details);
        Assert.Null(body.Next);
    }
}
