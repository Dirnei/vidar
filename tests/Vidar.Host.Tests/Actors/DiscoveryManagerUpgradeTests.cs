using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.TestKit.Xunit2;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Host.Actors;
using Vidar.Host.Tests.Persistence;

namespace Vidar.Host.Tests.Actors;

/// <summary>
/// DiscoveryManagerActor on DeviceDiscovered: descriptors are upgraded and the device class is
/// resolved before anything is persisted, and an already-configured device is re-synced whenever
/// the descriptors (now including type, kind, step, values and fields) or the class changed.
/// </summary>
public sealed class DiscoveryManagerUpgradeTests : TestKit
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

    public DiscoveryManagerUpgradeTests() : base(TestConfig, "DiscoveryManagerUpgradeTests")
    {
    }

    private static CapabilityDescriptor Cap(string key, UnitType unit, bool commandable = false) =>
        new() { Key = key, Label = key, Unit = unit, Commandable = commandable };

    private static CapabilityDescriptor Light(params string[] fields) => new()
    {
        Key = "light", Label = "Light", Unit = UnitType.OnOff, Commandable = true,
        Type = CapabilityTypes.Light, Kind = ValueKind.Composite,
        Fields = fields.Select(f => new CapabilityField
        {
            Key = f, Label = f, Commandable = true,
            Kind = f == "on" ? ValueKind.Boolean : ValueKind.Numeric,
        }).ToList(),
    };

    private static DeviceDiscovered Msg(string nativeId, string? deviceClass, params CapabilityDescriptor[] caps) =>
        new(Guid.NewGuid(), "test", nativeId, caps.ToList(), new Dictionary<string, string>(), deviceClass);

    private IActorRef Actor(InMemoryDiscoveredDeviceRepository discovered, InMemoryDeviceRepository devices) =>
        Sys.ActorOf(DiscoveryManagerActor.Props(discovered, devices, CreateTestProbe()));

    private async Task<DiscoveredDevice> AwaitDiscovered(InMemoryDiscoveredDeviceRepository repo, string nativeId, int writes = 1)
    {
        await AwaitConditionAsync(() => Task.FromResult(repo.Writes >= writes), TimeSpan.FromSeconds(5));
        return (await repo.GetByNativeIdAsync("test", nativeId))!;
    }

    [Fact]
    public async Task LegacyDescriptors_AreStoredUpgraded_WithAnInferredClass()
    {
        var discovered = new InMemoryDiscoveredDeviceRepository();
        var actor = Actor(discovered, new InMemoryDeviceRepository());

        actor.Tell(Msg("n1", null, Cap("temperature", UnitType.Celsius), Cap("humidity", UnitType.Percent)));

        var stored = await AwaitDiscovered(discovered, "n1");
        Assert.Equal(new[] { "temperature", "humidity" }, stored.Capabilities.Select(c => c.Type));
        Assert.All(stored.Capabilities, c => Assert.Equal(ValueKind.Numeric, c.Kind));
        Assert.Equal(DeviceClasses.Sensor, stored.DeviceClass);
    }

    [Fact]
    public async Task LegacyLight_IsStoredAsComposite()
    {
        var discovered = new InMemoryDiscoveredDeviceRepository();
        var actor = Actor(discovered, new InMemoryDeviceRepository());

        actor.Tell(Msg("n1", null, Cap("light", UnitType.OnOff, true)));

        var light = (await AwaitDiscovered(discovered, "n1")).Capabilities.Single();
        Assert.Equal(ValueKind.Composite, light.Kind);
        Assert.Equal(new[] { "on", "brightness" }, light.Fields!.Select(f => f.Key));
    }

    [Fact]
    public async Task DeclaredValues_AndDeclaredClass_AreKept()
    {
        var discovered = new InMemoryDiscoveredDeviceRepository();
        var actor = Actor(discovered, new InMemoryDeviceRepository());
        var power = new CapabilityDescriptor
        {
            Key = "power", Label = "Power", Unit = UnitType.OnOff, Commandable = true,
            Type = CapabilityTypes.MediaPower, Kind = ValueKind.Boolean,
        };

        // Declared `tv` although a plain `switch` is present too.
        actor.Tell(Msg("tv", DeviceClasses.Tv, power, Cap("switch", UnitType.OnOff, true), Light("on")));

        var stored = await AwaitDiscovered(discovered, "tv");
        Assert.Equal(DeviceClasses.Tv, stored.DeviceClass);
        Assert.Equal(CapabilityTypes.MediaPower, stored.Capabilities[0].Type);
        Assert.Equal(new[] { "on" }, stored.Capabilities[2].Fields!.Select(f => f.Key));
    }

    private static DeviceConfiguration Configured(string nativeId, string? deviceClass, params CapabilityDescriptor[] caps) => new()
    {
        Id = Guid.NewGuid(), Name = nativeId, CommunicationType = "test", NativeId = nativeId,
        Capabilities = caps.ToList(), DeviceClass = deviceClass,
    };

    [Fact]
    public async Task ConfiguredDevice_WithLegacyDescriptors_IsSyncedToTheUpgradedOnes_AndGetsTheClass()
    {
        var configured = Configured("n1", null, Cap("switch", UnitType.OnOff, true));
        var devices = new InMemoryDeviceRepository(configured);
        var discovered = new InMemoryDiscoveredDeviceRepository();
        var actor = Actor(discovered, devices);

        actor.Tell(Msg("n1", null, Cap("switch", UnitType.OnOff, true)));

        await AwaitConditionAsync(() => Task.FromResult(devices.Writes == 1), TimeSpan.FromSeconds(5));
        Assert.Equal(CapabilityTypes.Switch, configured.Capabilities.Single().Type);
        Assert.Equal(ValueKind.Boolean, configured.Capabilities.Single().Kind);
        Assert.Equal(DeviceClasses.Switch, configured.DeviceClass);
    }

    [Fact]
    public async Task ChangedFieldList_TriggersAReSync_AndAnUnchangedOneDoesNot()
    {
        var configured = Configured("lamp", DeviceClasses.Light, Light("on", "brightness"));
        var devices = new InMemoryDeviceRepository(configured);
        var discovered = new InMemoryDiscoveredDeviceRepository();
        var actor = Actor(discovered, devices);

        // Same descriptors again: nothing to sync.
        actor.Tell(Msg("lamp", null, Light("on", "brightness")));
        await AwaitDiscovered(discovered, "lamp", writes: 1);
        Assert.Equal(0, devices.Writes);

        // The light now also offers colour temperature: only the field list differs.
        actor.Tell(Msg("lamp", null, Light("on", "brightness", "color_temp")));
        await AwaitConditionAsync(() => Task.FromResult(devices.Writes == 1), TimeSpan.FromSeconds(5));

        Assert.Equal(new[] { "on", "brightness", "color_temp" },
            configured.Capabilities.Single().Fields!.Select(f => f.Key));
    }

    [Fact]
    public async Task ChangedDeclaredClass_IsSyncedToTheConfiguredDevice()
    {
        var configured = Configured("tv", DeviceClasses.Switch,
            new CapabilityDescriptor { Key = "switch", Label = "switch", Unit = UnitType.OnOff, Commandable = true, Type = CapabilityTypes.Switch, Kind = ValueKind.Boolean });
        var devices = new InMemoryDeviceRepository(configured);
        var actor = Actor(new InMemoryDiscoveredDeviceRepository(), devices);

        actor.Tell(Msg("tv", DeviceClasses.Tv, Cap("switch", UnitType.OnOff, true)));

        await AwaitConditionAsync(() => Task.FromResult(devices.Writes == 1), TimeSpan.FromSeconds(5));
        Assert.Equal(DeviceClasses.Tv, configured.DeviceClass);
    }
}
