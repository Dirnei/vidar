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

namespace Vidar.Communication.Loxone.Tests;

// Adding and removing Miniservers used to live in the host (/api/loxone/miniservers). They are
// now the plugin's "add-miniserver" and "remove-miniserver" actions; the `miniservers` JSON they
// store must have exactly the shape the host controller wrote, because this bridge and the
// loxone2mqtt sidecar both read it.
public sealed class LoxoneBridgeMiniserverTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://LoxoneBridgeMiniserverTests@127.0.0.1:2574""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    public LoxoneBridgeMiniserverTests() : base(TestConfig, "LoxoneBridgeMiniserverTests") { }

    private readonly ILoxoneSidecar _sidecar = Substitute.For<ILoxoneSidecar>();

    private (IActorRef Bridge, TestProbe Registry) CreateBridge(string? storedMiniservers = null, bool enabled = false)
    {
        var pluginRegistry = CreateTestProbe();
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(pluginRegistry);
        registry.Register<DeviceTwinRegion>(CreateTestProbe());
        // Port 1 on loopback: a spawned Miniserver child's MQTT connect fails fast; irrelevant here.
        var bridge = Sys.ActorOf(LoxoneBridgeActor.Props("127.0.0.1", 1, "loxone2mqtt", _sidecar));
        pluginRegistry.ExpectMsg<RegisterPlugin>(m => !m.ManifestOnly);

        var settings = new Dictionary<string, string>();
        if (storedMiniservers is not null) settings["miniservers"] = storedMiniservers;
        bridge.Tell(new PluginRegistered("loxone", enabled, settings, []));
        if (storedMiniservers is not null)
            pluginRegistry.ExpectMsg<RegisterPlugin>(m => m.ManifestOnly);   // choices of "remove" follow the settings
        return (bridge, pluginRegistry);
    }

    private static InvokePluginAction Add(string host, string user, string password) =>
        new("add-miniserver", new Dictionary<string, string> { ["host"] = host, ["user"] = user, ["password"] = password });

    private static InvokePluginAction Remove(string serial) =>
        new("remove-miniserver", new Dictionary<string, string> { ["serial"] = serial });

    private sealed record Entry(string Serial, string Host, string User, string Password);

    // Verbatim what LoxoneController.SaveAndNotify (removed from the host) wrote under `miniservers`.
    private static string WhatTheHostControllerWrote(params Entry[] miniservers) =>
        JsonSerializer.Serialize(miniservers.Select(m => new
        {
            serial = m.Serial, host = m.Host, user = m.User, password = m.Password,
        }));

    private void ProbeReturns(string serial, int controls = 12, int rooms = 3) =>
        _sidecar.ProbeAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new LoxoneProbeResult(serial, controls, rooms)));

    // ── add-miniserver ──────────────────────────────────────────────────────

    [Fact]
    public void Add_StoresTheMiniserversJsonInTheHostControllersShape_AndEnables()
    {
        ProbeReturns("504F94A0");
        var (bridge, registry) = CreateBridge();

        bridge.Tell(Add("10.0.0.5", "admin", "secret"), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.Contains("504F94A0", result.Message);
        Assert.Equal(new[] { "10.0.0.5 (504F94A0): 12 controls, 3 rooms" }, result.Details);

        var stored = registry.ExpectMsg<UpdatePluginSettings>(TimeSpan.FromSeconds(5));
        Assert.Equal("loxone", stored.PluginId);
        Assert.True(stored.Enabled);
        Assert.Null(stored.Remove);
        Assert.Equal(new[] { "miniservers" }, stored.Set.Keys);
        Assert.Equal(WhatTheHostControllerWrote(new Entry("504F94A0", "10.0.0.5", "admin", "secret")), stored.Set["miniservers"]);
        Assert.Equal(
            """[{"serial":"504F94A0","host":"10.0.0.5","user":"admin","password":"secret"}]""",
            stored.Set["miniservers"]);

        // What was stored is what this bridge parses back.
        Assert.Equal(new LoxoneMiniserver("504F94A0", "10.0.0.5", "admin", "secret"),
            Assert.Single(LoxoneBridgeActor.ParseManifest(stored.Set)));

        _sidecar.Received(1).ProbeAsync("10.0.0.5", "admin", "secret", Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Add_SecondDifferentSerial_Appends()
    {
        ProbeReturns("SERIAL-2");
        var (bridge, registry) = CreateBridge(WhatTheHostControllerWrote(new Entry("SERIAL-1", "10.0.0.5", "admin", "p1")));

        bridge.Tell(Add("10.0.0.6", "admin", "p2"), TestActor);

        ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        var stored = registry.ExpectMsg<UpdatePluginSettings>(TimeSpan.FromSeconds(5));
        Assert.Equal(
            WhatTheHostControllerWrote(
                new Entry("SERIAL-1", "10.0.0.5", "admin", "p1"),
                new Entry("SERIAL-2", "10.0.0.6", "admin", "p2")),
            stored.Set["miniservers"]);
    }

    [Fact]
    public void Add_SameSerial_ReplacesTheEntryInsteadOfDuplicating()
    {
        ProbeReturns("SERIAL-1");
        var (bridge, registry) = CreateBridge(WhatTheHostControllerWrote(
            new Entry("SERIAL-1", "10.0.0.5", "admin", "old-pass"),
            new Entry("SERIAL-2", "10.0.0.6", "admin", "p2")));

        bridge.Tell(Add("10.0.0.99", "admin", "new-pass"), TestActor);

        ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        var stored = registry.ExpectMsg<UpdatePluginSettings>(TimeSpan.FromSeconds(5));
        var entries = LoxoneBridgeActor.ParseManifest(stored.Set);
        Assert.Equal(2, entries.Count);
        var replaced = Assert.Single(entries, e => e.Serial == "SERIAL-1");
        Assert.Equal("10.0.0.99", replaced.Host);
        Assert.Equal("new-pass", replaced.Password);
        Assert.Contains(entries, e => e.Serial == "SERIAL-2" && e.Password == "p2");
        Assert.True(stored.Enabled);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public void Add_MiniserverRejectsSignIn_KeepsTheHostControllersWording_AndStoresNothing(HttpStatusCode status)
    {
        _sidecar.ProbeAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<LoxoneProbeResult>(_ => throw new HttpRequestException("nope", null, status));
        var (bridge, registry) = CreateBridge();

        bridge.Tell(Add("10.0.0.5", "admin", "wrong"), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Equal("The Miniserver rejected the sign-in. Re-check the host/username/password and try again.", result.Message);
        registry.ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    [Fact]
    public void Add_SidecarUnreachable_RepliesWithTheUpstreamMessage()
    {
        _sidecar.ProbeAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<LoxoneProbeResult>(_ => throw new HttpRequestException("Connection refused (loxone2mqtt:8897)"));
        var (bridge, _) = CreateBridge();

        bridge.Tell(Add("10.0.0.5", "admin", "secret"), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Equal("Connection refused (loxone2mqtt:8897)", result.Message);
    }

    // ── remove-miniserver ───────────────────────────────────────────────────

    [Fact]
    public void Remove_DropsTheEntry_AndKeepsTheShape()
    {
        var (bridge, registry) = CreateBridge(WhatTheHostControllerWrote(
            new Entry("SERIAL-1", "10.0.0.5", "admin", "p1"),
            new Entry("SERIAL-2", "10.0.0.6", "admin", "p2")), enabled: true);

        bridge.Tell(Remove("SERIAL-1"), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        var stored = registry.ExpectMsg<UpdatePluginSettings>(TimeSpan.FromSeconds(5));
        Assert.Equal(WhatTheHostControllerWrote(new Entry("SERIAL-2", "10.0.0.6", "admin", "p2")), stored.Set["miniservers"]);
        Assert.True(stored.Enabled);     // one Miniserver is left
    }

    // As the host controller did: without any Miniserver the integration is switched off.
    [Fact]
    public void Remove_LastMiniserver_DisablesTheIntegration()
    {
        var (bridge, registry) = CreateBridge(
            WhatTheHostControllerWrote(new Entry("SERIAL-1", "10.0.0.5", "admin", "p1")), enabled: true);

        bridge.Tell(Remove("SERIAL-1"), TestActor);

        ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        var stored = registry.ExpectMsg<UpdatePluginSettings>(TimeSpan.FromSeconds(5));
        Assert.Equal("[]", stored.Set["miniservers"]);
        Assert.False(stored.Enabled);
    }

    [Fact]
    public void Remove_UnknownSerial_RepliesError_AndStoresNothing()
    {
        var (bridge, registry) = CreateBridge(
            WhatTheHostControllerWrote(new Entry("SERIAL-1", "10.0.0.5", "admin", "p1")), enabled: true);

        bridge.Tell(Remove("NOPE"), TestActor);

        Assert.Equal(PluginActionOutcome.Error, ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5)).Outcome);
        registry.ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    // ── Manifest follows the settings ───────────────────────────────────────

    [Fact]
    public void WhenTheMiniserverListChanges_TheManifestIsReAnnouncedWithTheNewChoices()
    {
        var one = WhatTheHostControllerWrote(new Entry("SERIAL-1", "10.0.0.5", "admin", "p1"));
        var two = WhatTheHostControllerWrote(
            new Entry("SERIAL-1", "10.0.0.5", "admin", "p1"),
            new Entry("SERIAL-2", "10.0.0.6", "admin", "p2"));
        var (bridge, registry) = CreateBridge(one, enabled: true);

        // What the host sends back after a stored change.
        bridge.Tell(new IntegrationConfigChanged("loxone", true, new Dictionary<string, string> { ["miniservers"] = two }));

        var refresh = registry.ExpectMsg<RegisterPlugin>(TimeSpan.FromSeconds(5));
        Assert.True(refresh.ManifestOnly);
        var remove = refresh.Manifest!.Actions.Single(a => a.Id == "remove-miniserver");
        Assert.Equal(new[] { "SERIAL-1", "SERIAL-2" }, remove.Inputs[0].Options!.Select(o => o.Value));

        // An unrelated config change with the same list does not re-announce.
        bridge.Tell(new IntegrationConfigChanged("loxone", true, new Dictionary<string, string> { ["miniservers"] = two }));
        registry.ExpectNoMsg(TimeSpan.FromMilliseconds(400));

        // Removing all of them takes the "remove" action away again.
        bridge.Tell(new IntegrationConfigChanged("loxone", false, new Dictionary<string, string> { ["miniservers"] = "[]" }));
        var emptied = registry.ExpectMsg<RegisterPlugin>(TimeSpan.FromSeconds(5));
        Assert.True(emptied.ManifestOnly);
        Assert.Equal(new[] { "add-miniserver" }, emptied.Manifest!.Actions.Select(a => a.Id));
    }

    // ── Status detail (replaces GET /api/loxone/account) ────────────────────

    [Fact]
    public void DescribeMiniservers_NamesHostsButNeverCredentials()
    {
        var two = new List<LoxoneMiniserver>
        {
            new("SERIAL-1", "10.0.0.5", "admin", "topsecret"),
            new("SERIAL-2", "10.0.0.6", "admin", "topsecret"),
        };

        Assert.Equal("2 Miniservers: 10.0.0.5, 10.0.0.6", LoxoneBridgeActor.DescribeMiniservers(two));
        Assert.Equal("1 Miniserver: 10.0.0.5", LoxoneBridgeActor.DescribeMiniservers(two.Take(1).ToList()));
        Assert.StartsWith("No Miniserver added yet", LoxoneBridgeActor.DescribeMiniservers(new List<LoxoneMiniserver>()));
        Assert.DoesNotContain("topsecret", LoxoneBridgeActor.DescribeMiniservers(two));
    }

    [Fact]
    public void StatusCarriesTheMiniserverDetail()
    {
        var statusProbe = CreateTestProbe();
        DistributedPubSub.Get(Sys).Mediator.Tell(new Subscribe("application-status", statusProbe), statusProbe);
        statusProbe.ExpectMsg<SubscribeAck>();

        CreateBridge(WhatTheHostControllerWrote(new Entry("SERIAL-1", "10.0.0.5", "admin", "p1")), enabled: true);

        var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.ApplicationId == "loxone" && m.Detail is not null);
        Assert.Equal("1 Miniserver: 10.0.0.5", update.Detail);
    }

    // ── Discovery carries the generic room labels ───────────────────────────

    [Fact]
    public void Discovery_LabelsEachControlWithItsExternalRoom_AndTheMiniserverAsScope()
    {
        var discovered = CreateTestProbe();
        DistributedPubSub.Get(Sys).Mediator.Tell(new Subscribe("device-discovered", discovered), discovered);
        discovered.ExpectMsg<SubscribeAck>();
        var (bridge, _) = CreateBridge();

        var structure = new LoxoneStructure(
            "AAA",
            [
                new LoxoneControl("uuid-1", "Kitchen Switch", "Switch", "room-1", []),
                new LoxoneControl("uuid-2", "Hall Switch", "Switch", null, []),
            ],
            [new LoxoneRoom("room-1", "Kitchen")]);
        bridge.Tell(new ControlsDiscovered("AAA", structure), TestActor);
        ExpectMsg<ControlIds>();

        var kitchen = discovered.ExpectMsg<DeviceDiscovered>(TimeSpan.FromSeconds(5));
        Assert.Equal("AAA/uuid-1", kitchen.NativeId);
        Assert.Equal("room-1", kitchen.Metadata["externalRoomId"]);
        Assert.Equal("Kitchen", kitchen.Metadata["externalRoomName"]);
        Assert.Equal("AAA", kitchen.Metadata["externalScope"]);
        Assert.Equal("AAA", kitchen.Metadata["serial"]);          // Loxone still needs it for itself
        Assert.False(kitchen.Metadata.ContainsKey("loxoneRoomUuid"));
        Assert.False(kitchen.Metadata.ContainsKey("loxoneRoomName"));

        // A control without a room carries an empty room id: the platform lists no room for it.
        var hall = discovered.ExpectMsg<DeviceDiscovered>(TimeSpan.FromSeconds(5));
        Assert.Equal("", hall.Metadata["externalRoomId"]);
        Assert.Equal("AAA", hall.Metadata["externalScope"]);
    }
}
