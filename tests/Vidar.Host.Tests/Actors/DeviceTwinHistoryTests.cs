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
using Vidar.Core.Plugins;
using Vidar.Host.Actors;
using Vidar.Host.History;
using Vidar.Host.Persistence;
using Vidar.Host.Tests.History;
using Vidar.Host.Tests.Persistence;

namespace Vidar.Host.Tests.Actors;

/// <summary>
/// The device twin and the state history: which updates reach the sinks, that state and event
/// follow for every update regardless, and that an id without a device configuration is ignored.
/// </summary>
public sealed class DeviceTwinHistoryTests : TestKit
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

    private readonly Guid _deviceId = Guid.NewGuid();
    private readonly IDeviceStateRepository _stateRepo = Substitute.For<IDeviceStateRepository>();
    private readonly List<DeviceState> _persisted = new();
    private readonly CapturingHistorySink _sink = new();

    public DeviceTwinHistoryTests() : base(TestConfig, "DeviceTwinHistoryTests")
    {
        _stateRepo.GetByDeviceIdAsync(_deviceId).Returns((DeviceState?)null);
        _stateRepo.UpsertAsync(Arg.Do<DeviceState>(s => { lock (_persisted) _persisted.Add(s); })).Returns(Task.CompletedTask);
        ActorRegistry.For(Sys).Register<PluginRegistry>(CreateTestProbe());
    }

    private List<DeviceState> Persisted
    {
        get { lock (_persisted) return _persisted.ToList(); }
    }

    private DeviceConfiguration Device(params CapabilityDescriptor[] capabilities) => new()
    {
        Id = _deviceId, Name = "Device", CommunicationType = "test", NativeId = "native",
        Capabilities = capabilities.ToList(),
    };

    private static CapabilityDescriptor Cap(string key, CapabilityHistory? history = null) => new()
    {
        Key = key, Label = key, Unit = UnitType.Celsius, Type = CapabilityTypes.Temperature, Kind = ValueKind.Numeric,
        History = history,
    };

    private IActorRef Twin(IDeviceRepository devices, TimeSpan? configRetry = null, params IStateHistorySink[] sinks) =>
        Sys.ActorOf(DeviceTwinActor.Props(
            _deviceId.ToString(), _stateRepo, devices, Substitute.For<IHistoryRepository>(),
            sinks.Length == 0 ? [_sink] : sinks, configRetry));

    private IActorRef Twin(params CapabilityDescriptor[] capabilities) =>
        Twin(new InMemoryDeviceRepository(Device(capabilities)));

    private TestProbe Subscribed(string topic)
    {
        var probe = CreateTestProbe();
        DistributedPubSub.Get(Sys).Mediator.Tell(new Subscribe(topic, probe.Ref), probe.Ref);
        probe.ExpectMsg<SubscribeAck>();
        return probe;
    }

    private void Report(IActorRef twin, string key, double value) =>
        twin.Tell(new DeviceStateUpdate(_deviceId, key, value));

    [Fact]
    public void UnchangedValue_WritesNoEntry_ButStateAndEventFollowEveryUpdate()
    {
        var changes = Subscribed("device-state-changes");
        var twin = Twin(Cap("temperature"));

        Report(twin, "temperature", 21.5);
        Report(twin, "temperature", 21.5);
        Report(twin, "temperature", 21.6);
        Report(twin, "temperature", 21.6);

        for (var i = 0; i < 4; i++) changes.ExpectMsg<DeviceStateChanged>(TimeSpan.FromSeconds(5));
        AwaitCondition(() => Persisted.Count == 4, TimeSpan.FromSeconds(5));
        Assert.Equal(new object?[] { 21.5, 21.6 }, _sink.Values.Select(v => v.Value));
        Assert.All(_sink.Values, v => Assert.Equal(_deviceId, v.DeviceId));
    }

    [Fact]
    public void RecordedValue_CarriesTheCapabilitysTypeUnitAndKeepForever()
    {
        var twin = Twin(Cap("kept", new CapabilityHistory { KeepForever = true }), Cap("plain"));

        Report(twin, "kept", 1);
        Report(twin, "plain", 1);
        Report(twin, "undeclared", 1);

        AwaitCondition(() => _sink.Values.Count == 3, TimeSpan.FromSeconds(5));
        var values = _sink.Values.ToDictionary(v => v.Capability);
        Assert.True(values["kept"].KeepForever);
        Assert.Equal(CapabilityTypes.Temperature, values["kept"].Type);
        Assert.Equal(UnitType.Celsius, values["kept"].Unit);
        Assert.False(values["plain"].KeepForever);
        Assert.False(values["undeclared"].KeepForever);
        Assert.Null(values["undeclared"].Type);
        Assert.Null(values["undeclared"].Unit);
    }

    [Fact]
    public void HeldValue_IsShownAtOnce_AndWrittenWhenTheIntervalEnds_WithItsReportTime()
    {
        var changes = Subscribed("device-state-changes");
        var twin = Twin(Cap("fan", new CapabilityHistory { MinIntervalSeconds = 1 }));

        Report(twin, "fan", 10);
        Report(twin, "fan", 20);
        Report(twin, "fan", 30);

        // State and browsers see every value immediately.
        for (var i = 0; i < 3; i++) changes.ExpectMsg<DeviceStateChanged>(TimeSpan.FromSeconds(5));
        AwaitCondition(() => Persisted.Count == 3, TimeSpan.FromSeconds(5));
        Assert.Equal(30.0, Persisted[2].States["fan"]);
        Assert.Equal(new object?[] { 10.0 }, _sink.Values.Select(v => v.Value));

        // The interval ends: one entry, the latest value, stamped with the time it was reported.
        AwaitCondition(() => _sink.Values.Count == 2, TimeSpan.FromSeconds(5));
        var held = _sink.Values[1];
        Assert.Equal(30.0, held.Value);
        Assert.Equal(Persisted[2].LastUpdated, held.Timestamp);
        Assert.True(held.Timestamp - _sink.Values[0].Timestamp < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void HeldValue_ThatReturnsToTheRecordedOne_IsNotWritten()
    {
        var twin = Twin(Cap("fan", new CapabilityHistory { MinIntervalSeconds = 1 }));

        Report(twin, "fan", 10);
        Report(twin, "fan", 20);
        Report(twin, "fan", 10);

        AwaitCondition(() => Persisted.Count == 3, TimeSpan.FromSeconds(5));
        ExpectNoMsg(TimeSpan.FromMilliseconds(1500));
        Assert.Single(_sink.Values);
    }

    [Fact]
    public void ExcludedCapability_UpdatesTheState_AndWritesNoEntry()
    {
        var twin = Twin(Cap("nozzle", new CapabilityHistory { Record = false }));

        Report(twin, "nozzle", 0.4);
        Report(twin, "nozzle", 0.6);

        AwaitCondition(() => Persisted.Count == 2, TimeSpan.FromSeconds(5));
        Assert.Equal(0.6, Persisted[1].States["nozzle"]);
        Assert.Empty(_sink.Values);
    }

    [Fact]
    public void AfterARestart_TheSameValueIsNotRecorded_AndADifferentOneIs()
    {
        // What the twin finds persisted when it starts.
        _stateRepo.GetByDeviceIdAsync(_deviceId).Returns(new DeviceState
        {
            DeviceId = _deviceId,
            LastUpdated = DateTime.UtcNow.AddMinutes(-5),
            States = new Dictionary<string, object> { ["temperature"] = 21.5, ["humidity"] = 40L },
        });
        var twin = Twin(Cap("temperature"), Cap("humidity"));

        Report(twin, "temperature", 21.5);
        Report(twin, "humidity", 40);
        Report(twin, "temperature", 21.6);

        AwaitCondition(() => Persisted.Count == 3, TimeSpan.FromSeconds(5));
        var recorded = Assert.Single(_sink.Values);
        Assert.Equal("temperature", recorded.Capability);
        Assert.Equal(21.6, recorded.Value);
    }

    [Fact]
    public async Task FailingSink_IsLogged_AndTheOtherSinkStillGetsTheValue()
    {
        var failing = new CapturingHistorySink(fails: true);
        var twin = Twin(new InMemoryDeviceRepository(Device(Cap("temperature"))), null, failing, _sink);

        await EventFilter.Warning(contains: "failed to record").ExpectOneAsync(TimeSpan.FromSeconds(5), () =>
        {
            Report(twin, "temperature", 21.5);
            return Task.CompletedTask;
        });

        AwaitCondition(() => _sink.Values.Count == 1, TimeSpan.FromSeconds(5));
        Assert.Equal(1, failing.Calls);
        // State and the next value are unaffected.
        Report(twin, "temperature", 21.6);
        AwaitCondition(() => _sink.Values.Count == 2 && Persisted.Count == 2, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void UnknownId_NothingIsStoredRecordedOrPublished()
    {
        var changes = Subscribed("device-state-changes");
        var health = Subscribed("device-health-changes");
        var twin = Twin(new InMemoryDeviceRepository());

        Report(twin, "temperature", 21.5);
        twin.Tell(new DeviceUnhealthy(_deviceId, "gone"));
        twin.Tell(new DeviceOffline(_deviceId));
        twin.Tell(new DeviceHealthy(_deviceId));
        Report(twin, "temperature", 21.6);

        changes.ExpectNoMsg(TimeSpan.FromMilliseconds(700));
        health.ExpectNoMsg(TimeSpan.FromMilliseconds(100));
        Assert.Empty(Persisted);
        Assert.Empty(_sink.Values);
    }

    [Fact]
    public async Task UnknownId_TheConfigurationIsNotReadAgainBeforeTheRetryTime()
    {
        var devices = Substitute.For<IDeviceRepository>();
        devices.GetByIdAsync(_deviceId).Returns((DeviceConfiguration?)null);
        var twin = Twin(devices);

        for (var i = 0; i < 20; i++) Report(twin, "temperature", i);
        await Task.Delay(500);

        // Once at start; the 30 seconds of the default have not passed.
        await devices.Received(1).GetByIdAsync(_deviceId);
        Assert.Empty(Persisted);
    }

    [Fact]
    public async Task DeviceAcceptedLater_IsHandledNormally_OnceTheRetryTimeHasPassed()
    {
        var changes = Subscribed("device-state-changes");
        var devices = new InMemoryDeviceRepository();
        var twin = Twin(devices, TimeSpan.FromMilliseconds(300));

        Report(twin, "temperature", 21.5);
        changes.ExpectNoMsg(TimeSpan.FromMilliseconds(200));

        // The device is accepted; the twin is not told.
        await devices.CreateAsync(Device(Cap("temperature")));
        await Task.Delay(400);
        Report(twin, "temperature", 21.6);

        Assert.Equal("temperature", changes.ExpectMsg<DeviceStateChanged>(TimeSpan.FromSeconds(5)).CapabilityKey);
        AwaitCondition(() => Persisted.Count == 1 && _sink.Values.Count == 1, TimeSpan.FromSeconds(5));
        Assert.Equal(21.6, _sink.Values[0].Value);

        // Health reports count again too.
        var health = Subscribed("device-health-changes");
        twin.Tell(new DeviceUnhealthy(_deviceId, "gone"));
        Assert.False(health.ExpectMsg<DeviceHealthChanged>(TimeSpan.FromSeconds(5)).Online);
    }

    [Fact]
    public async Task Reload_AppliesAChangedDeclaration_WithoutARestart()
    {
        var devices = new InMemoryDeviceRepository(Device(Cap("signal")));
        var twin = Twin(devices);

        Report(twin, "signal", 1);
        AwaitCondition(() => _sink.Values.Count == 1, TimeSpan.FromSeconds(5));

        // The worker announced the capability again, now excluded from the history.
        await devices.UpdateAsync(Device(Cap("signal", new CapabilityHistory { Record = false })));
        twin.Tell(new ReloadDeviceConfiguration(_deviceId));
        Report(twin, "signal", 2);

        AwaitCondition(() => Persisted.Count == 2, TimeSpan.FromSeconds(5));
        Assert.Single(_sink.Values);
    }
}
