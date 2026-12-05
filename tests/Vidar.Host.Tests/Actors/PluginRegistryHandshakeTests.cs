using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using NSubstitute;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Core.Wire;
using Vidar.Host.Actors;
using Vidar.Host.Persistence;

namespace Vidar.Host.Tests.Actors;

// The plugin protocol handshake at registration.
public sealed class PluginRegistryHandshakeTests : TestKit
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

    private const int OtherVersion = WireProtocol.Version + 1;

    private readonly IDeviceRepository _deviceRepo = Substitute.For<IDeviceRepository>();
    private readonly IApplicationConfigRepository _appRepo = Substitute.For<IApplicationConfigRepository>();
    private readonly IPluginManifestRepository _manifestRepo = Substitute.For<IPluginManifestRepository>();
    private readonly TestProbe _statusActor;
    private readonly Guid _deviceId = Guid.NewGuid();

    public PluginRegistryHandshakeTests() : base(TestConfig, "PluginRegistryHandshakeTests")
    {
        _statusActor = CreateTestProbe();
        ActorRegistry.For(Sys).Register<ApplicationStatusActor>(_statusActor);

        _deviceRepo.GetAllAsync().Returns(new List<DeviceConfiguration>
        {
            new()
            {
                Id = _deviceId, Name = "Plug", CommunicationType = "shelly", NativeId = "plug-1",
                Capabilities = [new CapabilityDescriptor { Key = "switch", Label = "Switch", Unit = UnitType.OnOff, Commandable = true }],
            },
        });
        _appRepo.GetByIdAsync("shelly").Returns(new ApplicationConfig { Id = "shelly", Name = "Shelly", Enabled = true });
    }

    private IActorRef CreateRegistry() =>
        Sys.ActorOf(PluginRegistryActor.Props(_deviceRepo, _appRepo, _manifestRepo));

    private DeviceCommand Command() => new(_deviceId, "shelly", "plug-1", "switch", true);

    [Fact]
    public void MatchingVersion_IsRegisteredAndHandedItsDevices()
    {
        var registry = CreateRegistry();
        var plugin = CreateTestProbe();

        registry.Tell(new RegisterPlugin("shelly", plugin, ProtocolVersion: WireProtocol.Version));

        var registered = plugin.ExpectMsg<PluginRegistered>(TimeSpan.FromSeconds(5));
        Assert.Equal("plug-1", Assert.Single(registered.Registrations).NativeId);
        Assert.Equal("shelly", _statusActor.ExpectMsg<ApplicationStatusActor.PluginAccepted>().PluginId);

        registry.Tell(new RouteToPlugin("shelly", Command()));
        plugin.ExpectMsg<DeviceCommand>();
    }

    [Fact]
    public void DefaultRegistration_CarriesThePlatformVersion()
    {
        Assert.Equal(WireProtocol.Version, new RegisterPlugin("shelly", TestActor).ProtocolVersion);
    }

    [Fact]
    public async Task MismatchingVersion_IsRefused_WithBothVersionsInTheReason()
    {
        var registry = CreateRegistry();
        var plugin = CreateTestProbe();

        registry.Tell(new RegisterPlugin("shelly", plugin, ProtocolVersion: OtherVersion));

        var rejected = plugin.ExpectMsg<PluginRejected>(TimeSpan.FromSeconds(5));
        var expected = $"Built for plugin protocol {OtherVersion}; this platform uses {WireProtocol.Version}";
        Assert.Equal("shelly", rejected.PluginId);
        Assert.Equal(expected, rejected.Reason);

        // The application card learns why.
        var refused = _statusActor.ExpectMsg<ApplicationStatusActor.PluginRefused>();
        Assert.Equal("shelly", refused.PluginId);
        Assert.Equal(expected, refused.Reason);

        // No registration answer, no devices handed out, nothing stored.
        plugin.ExpectNoMsg(TimeSpan.FromMilliseconds(400));
        await _deviceRepo.DidNotReceive().GetAllAsync();
        await _manifestRepo.DidNotReceiveWithAnyArgs().UpsertAsync(default!, default!);
    }

    [Fact]
    public void CommandsAreNotRoutedToARefusedPlugin()
    {
        var registry = CreateRegistry();
        var plugin = CreateTestProbe();
        registry.Tell(new RegisterPlugin("shelly", plugin, ProtocolVersion: OtherVersion));
        plugin.ExpectMsg<PluginRejected>(TimeSpan.FromSeconds(5));

        registry.Tell(new RouteToPlugin("shelly", Command()));

        plugin.ExpectNoMsg(TimeSpan.FromMilliseconds(400));
    }

    [Fact]
    public void RefusedAction_IsAnsweredAtOnceAsUnavailable()
    {
        var registry = CreateRegistry();
        var plugin = CreateTestProbe();
        registry.Tell(new RegisterPlugin("shelly", plugin, ProtocolVersion: OtherVersion));
        plugin.ExpectMsg<PluginRejected>(TimeSpan.FromSeconds(5));

        registry.Tell(new RouteToPlugin("shelly", new InvokePluginAction("add", new Dictionary<string, string>())));

        Assert.Equal(PluginActionOutcome.Error, ExpectMsg<PluginActionResult>().Outcome);
        plugin.ExpectNoMsg(TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public void RegisteredPlugin_ReRegisteringWithAnotherVersion_LosesItsRegistration()
    {
        var registry = CreateRegistry();
        var plugin = CreateTestProbe();
        registry.Tell(new RegisterPlugin("shelly", plugin));
        plugin.ExpectMsg<PluginRegistered>(TimeSpan.FromSeconds(5));

        registry.Tell(new RegisterPlugin("shelly", plugin, ProtocolVersion: OtherVersion));
        plugin.ExpectMsg<PluginRejected>(TimeSpan.FromSeconds(5));

        registry.Tell(new RouteToPlugin("shelly", Command()));
        plugin.ExpectNoMsg(TimeSpan.FromMilliseconds(400));
    }

    [Fact]
    public void ManifestOnlyAnnouncement_WithAnotherVersion_IsRefusedToo()
    {
        var registry = CreateRegistry();
        var plugin = CreateTestProbe();

        registry.Tell(new RegisterPlugin("shelly", plugin, ManifestOnly: true, ProtocolVersion: OtherVersion));

        plugin.ExpectMsg<PluginRejected>(TimeSpan.FromSeconds(5));
    }
}
