using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.TestKit.Xunit2;
using NSubstitute;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Core.Plugins;
using Vidar.Host.Actors;
using Vidar.Host.Persistence;

namespace Vidar.Host.Tests.Actors;

public sealed class PluginRegistryActorTests : TestKit
{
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

    private readonly IDeviceRepository _deviceRepo = Substitute.For<IDeviceRepository>();
    private readonly IApplicationConfigRepository _appRepo = Substitute.For<IApplicationConfigRepository>();
    private readonly IPluginManifestRepository _manifestRepo = Substitute.For<IPluginManifestRepository>();

    public PluginRegistryActorTests() : base(TestConfig, "PluginRegistryActorTests") { }

    private IActorRef CreateActor() =>
        Sys.ActorOf(PluginRegistryActor.Props(_deviceRepo, _appRepo, _manifestRepo));

    [Fact]
    public async Task RegisterPlugin_RespondsWithConfigAndRegistrations()
    {
        var devices = new List<DeviceConfiguration>
        {
            new()
            {
                Id = Guid.NewGuid(), Name = "Switch1", CommunicationType = "shelly",
                NativeId = "shelly1", Capabilities = [new CapabilityDescriptor { Key = "switch", Label = "Switch", Unit = UnitType.OnOff, Commandable = true }],
                Settings = new Dictionary<string, string> { ["host"] = "192.168.1.10", ["generation"] = "2" }
            },
            new()
            {
                Id = Guid.NewGuid(), Name = "Z2M Sensor", CommunicationType = "zigbee2mqtt",
                NativeId = "sensor1", Capabilities = [new CapabilityDescriptor { Key = "temperature", Label = "Temperature", Unit = UnitType.Celsius }]
            }
        };
        _deviceRepo.GetAllAsync().Returns(devices);
        _appRepo.GetByIdAsync("shelly").Returns(new ApplicationConfig
        {
            Id = "shelly", Name = "Shelly", Enabled = true,
            Settings = new Dictionary<string, string> { ["pollInterval"] = "10" }
        });

        var registry = CreateActor();
        registry.Tell(new RegisterPlugin("shelly", TestActor));

        var response = ExpectMsg<PluginRegistered>(TimeSpan.FromSeconds(5));
        Assert.Equal("shelly", response.PluginId);
        Assert.True(response.Enabled);
        Assert.Equal("10", response.Settings["pollInterval"]);
        Assert.Single(response.Registrations);
        Assert.Equal("shelly1", response.Registrations[0].NativeId);
    }

    [Fact]
    public async Task RegisterPlugin_NoConfig_RespondsWithDisabledAndEmptySettings()
    {
        _deviceRepo.GetAllAsync().Returns(new List<DeviceConfiguration>());
        _appRepo.GetByIdAsync("newplugin").Returns((ApplicationConfig?)null);

        var registry = CreateActor();
        registry.Tell(new RegisterPlugin("newplugin", TestActor));

        var response = ExpectMsg<PluginRegistered>(TimeSpan.FromSeconds(5));
        Assert.Equal("newplugin", response.PluginId);
        Assert.False(response.Enabled);
        Assert.Empty(response.Settings);
        Assert.Empty(response.Registrations);
    }

    [Fact]
    public void RouteToPlugin_ForwardsToRegisteredPlugin()
    {
        _deviceRepo.GetAllAsync().Returns(new List<DeviceConfiguration>());
        _appRepo.GetByIdAsync("shelly").Returns((ApplicationConfig?)null);

        var registry = CreateActor();
        var pluginProbe = CreateTestProbe();
        registry.Tell(new RegisterPlugin("shelly", pluginProbe));
        pluginProbe.ExpectMsg<PluginRegistered>();

        var command = new DeviceCommand(Guid.NewGuid(), "shelly", "device1", "switch", true);
        registry.Tell(new RouteToPlugin("shelly", command));

        pluginProbe.ExpectMsg<DeviceCommand>(msg => msg.NativeId == "device1");
    }

    [Fact]
    public void RouteToPlugin_UnknownPlugin_DoesNotCrash()
    {
        _deviceRepo.GetAllAsync().Returns(new List<DeviceConfiguration>());

        var registry = CreateActor();
        registry.Tell(new RouteToPlugin("nonexistent", new DeviceHealthy(Guid.NewGuid())));

        ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    [Fact]
    public void TerminatedPlugin_IsRemovedFromRegistry()
    {
        _deviceRepo.GetAllAsync().Returns(new List<DeviceConfiguration>());
        _appRepo.GetByIdAsync("shelly").Returns((ApplicationConfig?)null);

        var registry = CreateActor();
        var pluginProbe = CreateTestProbe();
        registry.Tell(new RegisterPlugin("shelly", pluginProbe));
        pluginProbe.ExpectMsg<PluginRegistered>();

        Sys.Stop(pluginProbe);
        Thread.Sleep(500);

        // After termination, routing should silently drop
        registry.Tell(new RouteToPlugin("shelly", new DeviceHealthy(Guid.NewGuid())));
        ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    [Fact]
    public void IntegrationConfigChanged_ForwardedToRegisteredPlugin()
    {
        _deviceRepo.GetAllAsync().Returns(new List<DeviceConfiguration>());
        _appRepo.GetByIdAsync("shelly").Returns((ApplicationConfig?)null);

        var registry = CreateActor();
        var pluginProbe = CreateTestProbe();
        registry.Tell(new RegisterPlugin("shelly", pluginProbe));
        pluginProbe.ExpectMsg<PluginRegistered>();

        var configChanged = new IntegrationConfigChanged("shelly", true, new Dictionary<string, string> { ["key"] = "val" });
        registry.Tell(new RouteToPlugin("shelly", configChanged));

        pluginProbe.ExpectMsg<IntegrationConfigChanged>(msg => msg.IntegrationId == "shelly");
    }

    [Fact]
    public void RegisterDeviceForPolling_ForwardedToRegisteredPlugin()
    {
        _deviceRepo.GetAllAsync().Returns(new List<DeviceConfiguration>());
        _appRepo.GetByIdAsync("shelly").Returns((ApplicationConfig?)null);

        var registry = CreateActor();
        var pluginProbe = CreateTestProbe();
        registry.Tell(new RegisterPlugin("shelly", pluginProbe));
        pluginProbe.ExpectMsg<PluginRegistered>();

        var reg = new RegisterDeviceForPolling(Guid.NewGuid(), "shelly", "dev1", [new CapabilityDescriptor { Key = "switch", Label = "Switch", Unit = UnitType.OnOff, Commandable = true }], new Dictionary<string, string> { ["host"] = "192.168.1.5", ["generation"] = "2" });
        registry.Tell(new RouteToPlugin("shelly", reg));

        pluginProbe.ExpectMsg<RegisterDeviceForPolling>(msg => msg.NativeId == "dev1");
    }

    [Fact]
    public async Task RegisterPlugin_OverwritesPreviousRegistration()
    {
        _deviceRepo.GetAllAsync().Returns(new List<DeviceConfiguration>());
        _appRepo.GetByIdAsync("shelly").Returns((ApplicationConfig?)null);

        var registry = CreateActor();
        var probe1 = CreateTestProbe();
        var probe2 = CreateTestProbe();

        registry.Tell(new RegisterPlugin("shelly", probe1));
        probe1.ExpectMsg<PluginRegistered>();

        registry.Tell(new RegisterPlugin("shelly", probe2));
        probe2.ExpectMsg<PluginRegistered>();

        // Route should go to probe2 now
        registry.Tell(new RouteToPlugin("shelly", new DeviceUnhealthy(Guid.Empty, "test")));
        probe2.ExpectMsg<DeviceUnhealthy>(m => m.Reason == "test");
        probe1.ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    [Fact]
    public async Task RegisterPlugin_WithManifest_UpsertsIt()
    {
        _deviceRepo.GetAllAsync().Returns(new List<DeviceConfiguration>());
        _appRepo.GetByIdAsync("shelly").Returns((ApplicationConfig?)null);
        var manifest = new PluginManifest("Shelly", "S", "desc", new List<PluginField>(), new List<PluginAction>());

        var registry = CreateActor();
        registry.Tell(new RegisterPlugin("shelly", TestActor, manifest));
        ExpectMsg<PluginRegistered>(TimeSpan.FromSeconds(5));

        await _manifestRepo.Received(1).UpsertAsync("shelly", manifest);
    }

    [Fact]
    public async Task RegisterPlugin_WithoutManifest_LeavesStoredManifestUntouched()
    {
        _deviceRepo.GetAllAsync().Returns(new List<DeviceConfiguration>());
        _appRepo.GetByIdAsync("shelly").Returns((ApplicationConfig?)null);

        var registry = CreateActor();
        registry.Tell(new RegisterPlugin("shelly", TestActor));
        ExpectMsg<PluginRegistered>(TimeSpan.FromSeconds(5));

        await _manifestRepo.DidNotReceiveWithAnyArgs().UpsertAsync(default!, default!);
    }

    [Fact]
    public void RouteToPlugin_ActionForUnregisteredPlugin_RepliesNotAvailable()
    {
        var registry = CreateActor();
        registry.Tell(new RouteToPlugin("nonexistent",
            new InvokePluginAction("add-device", new Dictionary<string, string>())));

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(3));
        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Contains("not available", result.Message);
    }

    [Fact]
    public async Task RouteToPlugin_ActionForRegisteredPlugin_ForwardsAndAskGetsReply()
    {
        _deviceRepo.GetAllAsync().Returns(new List<DeviceConfiguration>());
        _appRepo.GetByIdAsync("shelly").Returns((ApplicationConfig?)null);

        var registry = CreateActor();
        var pluginProbe = CreateTestProbe();
        registry.Tell(new RegisterPlugin("shelly", pluginProbe));
        pluginProbe.ExpectMsg<PluginRegistered>();

        var ask = registry.Ask<PluginActionResult>(new RouteToPlugin("shelly",
            new InvokePluginAction("add-device", new Dictionary<string, string> { ["host"] = "10.0.0.1" })),
            TimeSpan.FromSeconds(3));
        pluginProbe.ExpectMsg<InvokePluginAction>(m => m.Values["host"] == "10.0.0.1");
        pluginProbe.Reply(new PluginActionResult(PluginActionOutcome.Ok, "done"));

        Assert.Equal("done", (await ask).Message);
    }

    // ── Plugin-owned settings (UpdatePluginSettings) ────────────────────────

    [Fact]
    public async Task UpdatePluginSettings_RemovesSetsEnables_Upserts_AndNotifiesPlugin()
    {
        _deviceRepo.GetAllAsync().Returns(new List<DeviceConfiguration>());
        var stored = new ApplicationConfig
        {
            Id = "dreo", Name = "Dreo", Enabled = false,
            Settings = new Dictionary<string, string>
            {
                ["keep"] = "kept",
                ["account.token"] = "old",
                ["stale"] = "gone",
            },
        };
        _appRepo.GetByIdAsync("dreo").Returns(stored);
        ApplicationConfig? saved = null;
        await _appRepo.UpsertAsync(Arg.Do<ApplicationConfig>(c => saved = c));

        var registry = CreateActor();
        var pluginProbe = CreateTestProbe();
        registry.Tell(new RegisterPlugin("dreo", pluginProbe));
        pluginProbe.ExpectMsg<PluginRegistered>();

        registry.Tell(new UpdatePluginSettings("dreo",
            new Dictionary<string, string> { ["account.token"] = "new", ["account.email"] = "a@b.c" },
            new List<string> { "stale" },
            Enabled: true), pluginProbe);

        var changed = pluginProbe.ExpectMsg<IntegrationConfigChanged>(TimeSpan.FromSeconds(5));
        Assert.Equal("dreo", changed.IntegrationId);
        Assert.True(changed.Enabled);
        Assert.Equal(new Dictionary<string, string>
        {
            ["keep"] = "kept",
            ["account.token"] = "new",
            ["account.email"] = "a@b.c",
        }, changed.Settings);

        Assert.NotNull(saved);
        Assert.True(saved!.Enabled);
        Assert.Equal(changed.Settings, saved.Settings);
        Assert.Equal("Dreo", saved.Name);
    }

    [Fact]
    public async Task UpdatePluginSettings_WithoutEnabled_LeavesEnabledFlagAlone()
    {
        _deviceRepo.GetAllAsync().Returns(new List<DeviceConfiguration>());
        _appRepo.GetByIdAsync("dreo").Returns(new ApplicationConfig { Id = "dreo", Name = "Dreo", Enabled = false });

        var registry = CreateActor();
        var pluginProbe = CreateTestProbe();
        registry.Tell(new RegisterPlugin("dreo", pluginProbe));
        pluginProbe.ExpectMsg<PluginRegistered>();

        registry.Tell(new UpdatePluginSettings("dreo", new Dictionary<string, string> { ["k"] = "v" }), pluginProbe);

        var changed = pluginProbe.ExpectMsg<IntegrationConfigChanged>(TimeSpan.FromSeconds(5));
        Assert.False(changed.Enabled);
        Assert.Equal("v", changed.Settings["k"]);
    }

    [Fact]
    public async Task UpdatePluginSettings_NoStoredConfig_CreatesIt()
    {
        _deviceRepo.GetAllAsync().Returns(new List<DeviceConfiguration>());
        _appRepo.GetByIdAsync("dreo").Returns((ApplicationConfig?)null);
        ApplicationConfig? saved = null;
        await _appRepo.UpsertAsync(Arg.Do<ApplicationConfig>(c => saved = c));

        var registry = CreateActor();
        var pluginProbe = CreateTestProbe();
        registry.Tell(new RegisterPlugin("dreo", pluginProbe));
        pluginProbe.ExpectMsg<PluginRegistered>();

        registry.Tell(new UpdatePluginSettings("dreo",
            new Dictionary<string, string> { ["account.token"] = "tok" }, Enabled: true), pluginProbe);

        var changed = pluginProbe.ExpectMsg<IntegrationConfigChanged>(TimeSpan.FromSeconds(5));
        Assert.True(changed.Enabled);
        Assert.Equal("tok", changed.Settings["account.token"]);
        Assert.NotNull(saved);
        Assert.Equal("dreo", saved!.Id);
        Assert.Equal(ApplicationType.Provider, saved.ApplicationType);
    }

    // ── Runtime manifest refresh ────────────────────────────────────────────

    [Fact]
    public async Task RegisterPlugin_ManifestOnly_UpsertsManifest_WithoutRegistrations()
    {
        _deviceRepo.GetAllAsync().Returns(new List<DeviceConfiguration>());
        _appRepo.GetByIdAsync("loxone").Returns((ApplicationConfig?)null);
        var first = new PluginManifest("Loxone", "L", "", new List<PluginField>(), new List<PluginAction>());
        var second = new PluginManifest("Loxone", "L", "", new List<PluginField>(), new List<PluginAction>
        {
            new("remove-miniserver", "Remove", PluginActionKind.General, new List<PluginField>()),
        });

        var registry = CreateActor();
        var pluginProbe = CreateTestProbe();
        registry.Tell(new RegisterPlugin("loxone", pluginProbe, first));
        pluginProbe.ExpectMsg<PluginRegistered>(TimeSpan.FromSeconds(5));

        registry.Tell(new RegisterPlugin("loxone", pluginProbe, second, ManifestOnly: true));

        pluginProbe.ExpectNoMsg(TimeSpan.FromMilliseconds(500));
        await _manifestRepo.Received(1).UpsertAsync("loxone", second);

        // The plugin is still routable afterwards.
        registry.Tell(new RouteToPlugin("loxone", new DeviceUnhealthy(Guid.Empty, "ping")));
        pluginProbe.ExpectMsg<DeviceUnhealthy>(m => m.Reason == "ping");
    }

    // ── Registration shape ──────────────────────────────────────────────────

    // The host hands every plugin the device's own settings and interprets none of them: no
    // plugin gets a "host" or "generation" argument picked out for it.
    [Theory]
    [InlineData("shelly")]
    [InlineData("anything-else")]
    public void RegisterPlugin_RegistrationsCarryTheDevicesSettings_ForAnyPlugin(string pluginId)
    {
        var settings = new Dictionary<string, string>
        {
            ["host"] = "192.168.1.10", ["generation"] = "1", ["friendly_name"] = "Lamp",
        };
        _deviceRepo.GetAllAsync().Returns(new List<DeviceConfiguration>
        {
            new() { Id = Guid.NewGuid(), Name = "D", CommunicationType = pluginId, NativeId = "n1", Capabilities = [], Settings = settings },
        });
        _appRepo.GetByIdAsync(pluginId).Returns((ApplicationConfig?)null);

        var registry = CreateActor();
        registry.Tell(new RegisterPlugin(pluginId, TestActor));

        var reg = Assert.Single(ExpectMsg<PluginRegistered>(TimeSpan.FromSeconds(5)).Registrations);
        Assert.Equal("n1", reg.NativeId);
        Assert.Equal(settings, reg.Settings);
    }

    // ── Snapshots ───────────────────────────────────────────────────────────

    [Fact]
    public void RouteToPlugin_SnapshotForUnregisteredPlugin_RepliesEmptyResult()
    {
        var registry = CreateActor();
        registry.Tell(new RouteToPlugin("nonexistent", new CaptureSnapshot("cam-1")));

        var result = ExpectMsg<SnapshotResult>(TimeSpan.FromSeconds(3));
        Assert.Null(result.Jpeg);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
    }
}
