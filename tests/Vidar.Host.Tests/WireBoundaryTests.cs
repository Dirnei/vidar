using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit.Xunit2;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Core.Plugins;
using Vidar.Core.Wire;
using Vidar.Host.Actors;
using Vidar.Host.Api;
using Vidar.Host.Api.Dto;
using Vidar.Host.Persistence;
using Vidar.Host.Tests.Api;
using Vidar.Host.Tests.Persistence;

namespace Vidar.Host.Tests;

/// <summary>
/// The host's three boundaries around the typed wire value, end to end: REST command → wire →
/// plugin, and plugin → wire → stored state, history and the published change.
///
/// The actor system serializes every message (<c>serialize-messages = on</c>) with the real wire
/// serializer bound, so a value that is not a wire type riding inside a wire message fails here
/// as it would between two containers.
/// </summary>
public sealed class WireBoundaryTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            actor.serialize-messages = on
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://test@127.0.0.1:2552""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(ConfigurationFactory.ParseString(VidarWireSerializer.Hocon))
      .WithFallback(DistributedPubSub.DefaultConfig());

    private readonly IDeviceStateRepository _stateRepo = Substitute.For<IDeviceStateRepository>();
    private readonly IHistoryRepository _historyRepo = Substitute.For<IHistoryRepository>();
    private readonly List<DeviceState> _persisted = new();
    private readonly List<StateHistoryEntry> _stateHistory = new();
    private readonly List<CommandHistoryEntry> _commandHistory = new();

    private readonly DeviceConfiguration _device = TestDevices.Device("Fan", null, null,
        TestDevices.Cap("fan_speed", UnitType.Number, true, 0, 6),
        TestDevices.Cap("switch", UnitType.OnOff, true),
        TestDevices.Cap("dock", UnitType.Action, true),
        TestDevices.DimmableLight());

    public WireBoundaryTests() : base(TestConfig, "WireBoundaryTests")
    {
        _stateRepo.UpsertAsync(Arg.Do<DeviceState>(s => { lock (_persisted) _persisted.Add(s); })).Returns(Task.CompletedTask);
        _historyRepo.AddStateEntryAsync(Arg.Do<StateHistoryEntry>(e => { lock (_stateHistory) _stateHistory.Add(e); }))
            .Returns(Task.CompletedTask);
        _historyRepo.AddCommandEntryAsync(Arg.Do<CommandHistoryEntry>(e => { lock (_commandHistory) _commandHistory.Add(e); }))
            .Returns(Task.CompletedTask);
    }

    // The real registry with one registered plugin (a probe), and the real twin of the device.
    private (IActorRef Twin, Akka.TestKit.TestProbe Plugin) StartTwinAndPlugin(DeviceState? stored = null)
    {
        var deviceRepo = new InMemoryDeviceRepository(_device);
        _stateRepo.GetByDeviceIdAsync(_device.Id).Returns(stored);

        var registry = Sys.ActorOf(PluginRegistryActor.Props(deviceRepo,
            Substitute.For<IApplicationConfigRepository>(), Substitute.For<IPluginManifestRepository>()));
        ActorRegistry.For(Sys).Register<PluginRegistry>(registry);

        var plugin = CreateTestProbe();
        registry.Tell(new RegisterPlugin(_device.CommunicationType, plugin));
        plugin.ExpectMsg<PluginRegistered>(TimeSpan.FromSeconds(5));

        var twin = Sys.ActorOf(DeviceTwinActor.Props(_device.Id.ToString(), _stateRepo, deviceRepo, _historyRepo));
        return (twin, plugin);
    }

    private async Task<DeviceCommand> AcceptedCommand(string capability, string json)
    {
        var region = new RegionRecorder();
        var controller = new DevicesController(
            new InMemoryDeviceRepository(_device),
            Substitute.For<IDeviceStateRepository>(), Substitute.For<IRoomRepository>(),
            Substitute.For<IGroupRepository>(), Substitute.For<IHistoryRepository>(),
            region.Provider,
            Substitute.For<IRequiredActor<PluginRegistry>>(), Substitute.For<IRequiredActor<ApplicationStatusActor>>(),
            Substitute.For<IPluginManifestRepository>(), new CapturingLogger<DevicesController>(),
            new CommandValidationOptions(CommandValidationMode.Enforce));

        var result = await controller.SendCommand(_device.Id, new DeviceCommandRequest(capability, TestDevices.Json(json)));

        Assert.IsType<AcceptedResult>(result);
        return Assert.Single(region.Commands);
    }

    private T Eventually<T>(Func<T?> read) where T : class
    {
        T? found = null;
        AwaitCondition(() => (found = read()) is not null, TimeSpan.FromSeconds(5));
        return found!;
    }

    [Fact]
    public async Task CommandSentAsJsonZero_ReachesThePluginAsTheNumberZero_AndIsStoredAsBefore()
    {
        var (twin, plugin) = StartTwinAndPlugin();

        twin.Tell(await AcceptedCommand("fan_speed", "0"));

        var received = plugin.ExpectMsg<DeviceCommand>(TimeSpan.FromSeconds(5));
        Assert.Equal("fan_speed", received.CapabilityKey);
        Assert.Equal(CapabilityValueKind.Number, received.Value.Kind);
        Assert.True(received.Value.TryGetNumber(out var number));
        Assert.Equal(0d, number);
        Assert.Equal(0, received.Value.AsInt32());

        // The command history holds the double 0 it always held.
        var entry = Eventually(() => { lock (_commandHistory) return _commandHistory.SingleOrDefault(); });
        Assert.Equal("fan_speed", entry.Capability);
        Assert.Equal(0.0, Assert.IsType<double>(entry.Value));
    }

    [Fact]
    public async Task CompositeCommand_ReachesThePluginAsAnObjectOfFields_AndIsStoredAsADocument()
    {
        var (twin, plugin) = StartTwinAndPlugin();

        twin.Tell(await AcceptedCommand("light", """{"brightness":50}"""));

        var received = plugin.ExpectMsg<DeviceCommand>(TimeSpan.FromSeconds(5));
        Assert.Equal(CapabilityValueKind.Object, received.Value.Kind);
        Assert.True(received.Value.TryGetField("brightness", out var brightness));
        Assert.True(brightness.TryGetNumber(out var percent));
        Assert.Equal(50d, percent);

        var entry = Eventually(() => { lock (_commandHistory) return _commandHistory.SingleOrDefault(); });
        Assert.Equal(50.0, Assert.IsType<Dictionary<string, object>>(entry.Value)["brightness"]);
    }

    [Fact]
    public async Task BooleanAndTriggerCommands_ReachThePluginAsBooleans_AndAreStoredAsBooleans()
    {
        var (twin, plugin) = StartTwinAndPlugin();

        twin.Tell(await AcceptedCommand("switch", "false"));
        twin.Tell(await AcceptedCommand("dock", "null"));

        Assert.Equal(CapabilityValue.Boolean(false), plugin.ExpectMsg<DeviceCommand>(TimeSpan.FromSeconds(5)).Value);
        // A trigger takes any or no value; the plugin always sees true.
        Assert.Equal(CapabilityValue.Boolean(true), plugin.ExpectMsg<DeviceCommand>(TimeSpan.FromSeconds(5)).Value);

        AwaitCondition(() => { lock (_commandHistory) return _commandHistory.Count == 2; }, TimeSpan.FromSeconds(5));
        lock (_commandHistory)
            Assert.Equal(new object[] { false, true }, _commandHistory.OrderBy(e => e.Capability == "dock").Select(e => e.Value).ToArray());
    }

    [Fact]
    public void ReportedState_IsStoredPushedAndRecordedAsPlainValues()
    {
        var (twin, _) = StartTwinAndPlugin();
        var changes = CreateTestProbe();
        DistributedPubSub.Get(Sys).Mediator.Tell(new Subscribe("device-state-changes", changes), changes);
        changes.ExpectMsg<SubscribeAck>();

        var light = CapabilityValue.From(new Dictionary<string, object> { ["on"] = true, ["brightness"] = 50 });
        var zones = CapabilityValue.From(new List<object> { new Dictionary<string, object> { ["id"] = "kitchen", ["active"] = true } });
        (string Key, CapabilityValue Value)[] reports =
        [
            ("switch", true), ("temperature", 21.5), ("volume", 30), ("mode", "auto"),
            ("light", light), ("zones", zones), ("now_playing", CapabilityValue.None),
        ];

        foreach (var (key, value) in reports)
        {
            twin.Tell(new DeviceStateUpdate(_device.Id, key, value));
            var changed = changes.ExpectMsg<DeviceStateChanged>(TimeSpan.FromSeconds(5));
            Assert.Equal(key, changed.CapabilityKey);
            Assert.Equal(value, changed.Value);
        }

        var state = Eventually(() => { lock (_persisted) return _persisted.LastOrDefault(s => s.States.Count == reports.Length); });
        Assert.True(Assert.IsType<bool>(state.States["switch"]));
        Assert.Equal(21.5, Assert.IsType<double>(state.States["temperature"]));
        Assert.Equal(30.0, Assert.IsType<double>(state.States["volume"]));
        Assert.Equal("auto", Assert.IsType<string>(state.States["mode"]));
        Assert.Equal(50.0, Assert.IsType<Dictionary<string, object>>(state.States["light"])["brightness"]);
        var zone = Assert.IsType<Dictionary<string, object>>(Assert.Single(Assert.IsType<List<object>>(state.States["zones"])));
        Assert.Equal("kitchen", zone["id"]);
        Assert.Null(state.States["now_playing"]);
        // Never the wire type itself.
        Assert.DoesNotContain(state.States.Values, v => v is CapabilityValue);

        AwaitCondition(() => { lock (_stateHistory) return _stateHistory.Count == reports.Length; }, TimeSpan.FromSeconds(5));
        lock (_stateHistory)
        {
            Assert.DoesNotContain(_stateHistory, e => e.Value is CapabilityValue);
            Assert.True(Assert.IsType<bool>(_stateHistory.Single(e => e.Capability == "switch").Value));
            Assert.Equal(21.5, Assert.IsType<double>(_stateHistory.Single(e => e.Capability == "temperature").Value));
        }
    }

    [Fact]
    public void ReportedNumber_KeepsTheIntegerTypeTheDeviceIsStoredWith()
    {
        // What MongoDB hands back for a device stored before the wire contract: 64- and 32-bit
        // integers where the plugin reported them, also inside an object of fields.
        var light = new Dictionary<string, object> { ["on"] = true, ["brightness"] = 40 };
        var (twin, _) = StartTwinAndPlugin(new DeviceState
        {
            DeviceId = _device.Id,
            LastUpdated = DateTime.UtcNow,
            States = new Dictionary<string, object>
            {
                ["volume"] = 30L, ["level"] = 7, ["temperature"] = 21.0, ["light"] = light, ["online"] = true,
            },
        });

        twin.Tell(new DeviceStateUpdate(_device.Id, "volume", 31));
        twin.Tell(new DeviceStateUpdate(_device.Id, "level", 8));
        twin.Tell(new DeviceStateUpdate(_device.Id, "temperature", 22));
        twin.Tell(new DeviceStateUpdate(_device.Id, "light",
            CapabilityValue.From(new Dictionary<string, object> { ["on"] = false, ["brightness"] = 50 })));

        var state = Eventually(() =>
        {
            lock (_persisted) return _persisted.LastOrDefault(s => s.States["light"] is Dictionary<string, object>);
        });
        Assert.Equal(31L, Assert.IsType<long>(state.States["volume"]));
        Assert.Equal(8, Assert.IsType<int>(state.States["level"]));
        Assert.Equal(22.0, Assert.IsType<double>(state.States["temperature"]));
        var storedLight = Assert.IsType<Dictionary<string, object>>(state.States["light"]);
        Assert.Equal(50, Assert.IsType<int>(storedLight["brightness"]));
        Assert.False(Assert.IsType<bool>(storedLight["on"]));
        // Untouched capabilities keep exactly what was loaded.
        Assert.True(Assert.IsType<bool>(state.States["online"]));

        AwaitCondition(() => { lock (_stateHistory) return _stateHistory.Count == 4; }, TimeSpan.FromSeconds(5));
        lock (_stateHistory)
            Assert.Equal(31L, Assert.IsType<long>(_stateHistory.Single(e => e.Capability == "volume").Value));
    }
}
