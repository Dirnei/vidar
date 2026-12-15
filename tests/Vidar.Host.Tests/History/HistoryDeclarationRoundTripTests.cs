using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit.Xunit2;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using NSubstitute;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Core.Plugins;
using Vidar.Host.Actors;
using Vidar.Host.Api;
using Vidar.Host.Api.Dto;
using Vidar.Host.Persistence;
using Vidar.Host.Tests.Persistence;

namespace Vidar.Host.Tests.History;

/// <summary>
/// A capability's history declaration from the announcement to the stored device: discovery,
/// acceptance, the BSON document, and the sync when a worker announces a changed declaration.
/// </summary>
public sealed class HistoryDeclarationRoundTripTests : TestKit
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

    public HistoryDeclarationRoundTripTests() : base(TestConfig, "HistoryDeclarationRoundTripTests")
    {
    }

    private static CapabilityDescriptor Cap(string key, CapabilityHistory? history) =>
        new() { Key = key, Label = key, Unit = UnitType.Celsius, History = history };

    private static DeviceDiscovered Announcement(params CapabilityDescriptor[] caps) =>
        new(Guid.NewGuid(), "test", "station", caps.ToList(), new Dictionary<string, string>(), DeviceClasses.Sensor);

    [Fact]
    public async Task Declaration_SurvivesDiscovery_Acceptance_AndTheStoredDocument()
    {
        var discovered = new InMemoryDiscoveredDeviceRepository();
        var devices = new InMemoryDeviceRepository();
        var manager = Sys.ActorOf(DiscoveryManagerActor.Props(discovered, devices, CreateTestProbe()));

        // No type or kind declared, so the descriptors also pass through the upgrade.
        manager.Tell(Announcement(
            Cap("temperature", new CapabilityHistory { KeepForever = true }),
            Cap("signal", new CapabilityHistory { Record = false }),
            Cap("fan", new CapabilityHistory { Tolerance = 2.5, MinIntervalSeconds = 60 }),
            Cap("plain", null)));
        await AwaitConditionAsync(() => Task.FromResult(discovered.Writes >= 1), TimeSpan.FromSeconds(5));
        var pending = (await discovered.GetByNativeIdAsync("test", "station"))!;

        var registry = Substitute.For<IRequiredActor<PluginRegistry>>();
        registry.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(Substitute.For<IActorRef>()));
        var controller = new DiscoveredDevicesController(discovered, devices, registry, new InMemoryRoomMappingRepository());
        await controller.Configure(pending.Id, new ConfigureDeviceRequest("Station", Guid.NewGuid()));

        // What MongoDB stores and hands back.
        BsonClassMapRegistration.Register();
        var stored = BsonSerializer.Deserialize<DeviceConfiguration>(devices.LastCreated!.ToBsonDocument());
        var caps = stored.Capabilities.ToDictionary(c => c.Key);

        Assert.True(caps["temperature"].History!.KeepForever);
        Assert.True(caps["temperature"].History!.Record);
        Assert.False(caps["signal"].History!.Record);
        Assert.Equal(2.5, caps["fan"].History!.Tolerance);
        Assert.Equal(60, caps["fan"].History!.MinIntervalSeconds);
        Assert.False(caps["fan"].History!.KeepForever);
        Assert.Null(caps["plain"].History);
    }

    [Fact]
    public void DeviceStoredBeforeTheDeclaration_ReadsAsNotDeclared()
    {
        BsonClassMapRegistration.Register();
        var document = new DeviceConfiguration
        {
            Id = Guid.NewGuid(), Name = "Old", CommunicationType = "test", NativeId = "old",
            Capabilities = new List<CapabilityDescriptor> { Cap("temperature", new CapabilityHistory()) },
        }.ToBsonDocument();
        document["Capabilities"][0].AsBsonDocument.Remove("History");

        var stored = BsonSerializer.Deserialize<DeviceConfiguration>(document);

        Assert.Null(stored.Capabilities.Single().History);
    }

    [Fact]
    public async Task ReAnnounce_WithAChangedDeclaration_SyncsTheDevice_AndTellsItsTwin()
    {
        var configured = new DeviceConfiguration
        {
            Id = Guid.NewGuid(), Name = "Station", CommunicationType = "test", NativeId = "station",
            Capabilities = CapabilityUpgrade.UpgradeAll([Cap("temperature", null)]),
            DeviceClass = DeviceClasses.Sensor,
        };
        var devices = new InMemoryDeviceRepository(configured);
        var twins = CreateTestProbe();
        var manager = Sys.ActorOf(DiscoveryManagerActor.Props(new InMemoryDiscoveredDeviceRepository(), devices, twins));

        // The same capability, now declared as kept forever: nothing else about it changed.
        manager.Tell(Announcement(Cap("temperature", new CapabilityHistory { KeepForever = true })));

        var reload = twins.ExpectMsg<ReloadDeviceConfiguration>(TimeSpan.FromSeconds(5));
        Assert.Equal(configured.Id, reload.DeviceId);
        Assert.True((await devices.GetByIdAsync(configured.Id))!.Capabilities.Single().History!.KeepForever);

        // Announced again unchanged: no write, no reload.
        var writes = devices.Writes;
        manager.Tell(Announcement(Cap("temperature", new CapabilityHistory { KeepForever = true })));
        twins.ExpectNoMsg(TimeSpan.FromMilliseconds(500));
        Assert.Equal(writes, devices.Writes);
    }
}
