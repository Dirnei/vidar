using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.TestKit.Xunit2;
using NSubstitute;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Host.Actors;
using Vidar.Host.Energy;
using Vidar.Host.Persistence;
using Vidar.Host.Tests.Energy;
using Vidar.Host.Tests.Persistence;

namespace Vidar.Host.Tests.Actors;

public sealed class EnergyAdvisorActorTests : TestKit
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

    private readonly InMemoryDeviceRepository _deviceRepo = new();
    private readonly IDeviceStateRepository _stateRepo = Substitute.For<IDeviceStateRepository>();
    private readonly Dictionary<Guid, DeviceState> _stored = new();
    private readonly ManualTimeProvider _time = new();

    public EnergyAdvisorActorTests() : base(TestConfig, "EnergyAdvisorTests")
    {
        _stateRepo.GetByDeviceIdsAsync(Arg.Any<IEnumerable<Guid>>()).Returns(call =>
            call.Arg<IEnumerable<Guid>>().Where(_stored.ContainsKey).Select(id => _stored[id]).ToList());
    }

    private DeviceConfiguration AddEnergySystem(Dictionary<string, object?>? state = null, bool online = true)
    {
        var system = EnergyFakes.EnergySystem();
        _deviceRepo.CreateAsync(system);
        if (state is not null) _stored[system.Id] = EnergyFakes.Stored(system.Id, state, online);
        return system;
    }

    private DeviceConfiguration AddVehicle(string name, Dictionary<string, object?>? state = null)
    {
        var car = EnergyFakes.Vehicle(name);
        _deviceRepo.CreateAsync(car);
        if (state is not null) _stored[car.Id] = EnergyFakes.Stored(car.Id, state);
        return car;
    }

    // No settling and no throttle unless a test is about them; the clock is the test's.
    private IActorRef CreateActor(
        IActorRef? statusActor = null, TimeProvider? time = null, TimeSpan? minPublishInterval = null, TimeSpan? settleDelay = null) =>
        Sys.ActorOf(EnergyAdvisorActor.Props(
            _deviceRepo, _stateRepo, statusActor,
            time: time ?? _time,
            tickInterval: TimeSpan.FromHours(1),
            settleDelay: settleDelay ?? TimeSpan.Zero,
            minPublishInterval: minPublishInterval ?? TimeSpan.Zero));

    private EnergySummary Summary(IActorRef actor) =>
        actor.Ask<EnergySummary>(GetEnergySummary.Instance, TimeSpan.FromSeconds(3)).Result;

    private EnergySummary AwaitSummary(IActorRef actor, Func<EnergySummary, bool> condition)
    {
        EnergySummary summary = EnergySummary.Unavailable;
        AwaitAssert(() =>
        {
            summary = Summary(actor);
            Assert.True(condition(summary), $"summary was {summary}");
        }, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(50));
        return summary;
    }

    private void SubscribeToChanges()
    {
        var mediator = DistributedPubSub.Get(Sys).Mediator;
        mediator.Tell(new Subscribe(EnergyAdvisorActor.ChangesTopic, TestActor));
        ExpectMsg<SubscribeAck>();
        Thread.Sleep(500);
    }

    private static DeviceStateChanged Changed(DeviceConfiguration device, string key, Vidar.Core.Wire.CapabilityValue value) =>
        new(device.Id, key, value, DateTime.UtcNow);

    [Fact]
    public void Summary_FromTheStoredStateOfTheEnergySystem()
    {
        var system = AddEnergySystem(EnergyFakes.EnergyState(solar: 5800, consumption: 1200, battery: 4300, grid: -300, level: 78));
        var actor = CreateActor();

        var summary = AwaitSummary(actor, s => s.Available);

        Assert.Equal(system.Id, summary.EnergySystemId);
        Assert.Equal(5800, summary.SolarW);
        Assert.Equal(1200, summary.HouseW);
        Assert.Equal(4600, summary.SpareW);
        Assert.Equal(4300, summary.ToBatteryW);
        Assert.Equal(300, summary.ToGridW);
        Assert.Equal(6, summary.SpareAmps);
        Assert.Equal(78, summary.BatteryLevel);
        Assert.Equal(MainSources.Solar, summary.MainSource);
        Assert.False(summary.Enough);
        Assert.Empty(summary.Advice);
    }

    [Fact]
    public void NoEnergySystem_Unavailable()
    {
        AddVehicle("Model 3", EnergyFakes.VehicleState());
        var actor = CreateActor();

        // Give the first read of the devices time to come back before trusting the answer.
        Thread.Sleep(300);
        var summary = Summary(actor);

        Assert.False(summary.Available);
        Assert.Empty(summary.Advice);
    }

    [Fact]
    public void EnergySystemWithoutValuesYet_Unavailable()
    {
        AddEnergySystem();
        var actor = CreateActor();

        Thread.Sleep(300);
        Assert.False(Summary(actor).Available);
    }

    [Fact]
    public void StateChange_UpdatesTheSummary_AndNotifies()
    {
        var system = AddEnergySystem(EnergyFakes.EnergyState(solar: 5800, consumption: 1200, battery: 4300, grid: -300));
        SubscribeToChanges();
        var actor = CreateActor();
        // The first summary after the start is a change from "nothing known".
        ExpectMsg<EnergySummaryChanged>(TimeSpan.FromSeconds(5));

        actor.Tell(Changed(system, "pv", 9000.0));

        ExpectMsg<EnergySummaryChanged>(TimeSpan.FromSeconds(3));
        var summary = Summary(actor);
        Assert.Equal(9000, summary.SolarW);
        Assert.Equal(7800, summary.SpareW);
        Assert.Equal(11, summary.SpareAmps);
    }

    [Fact]
    public void SmallMovement_DoesNotNotify()
    {
        var system = AddEnergySystem(EnergyFakes.EnergyState(solar: 5800, consumption: 1200, battery: 4300, grid: -300));
        SubscribeToChanges();
        var actor = CreateActor();
        ExpectMsg<EnergySummaryChanged>(TimeSpan.FromSeconds(5));

        // 5,800 W to 5,830 W: the same step for a client, and still six amperes.
        actor.Tell(Changed(system, "pv", 5830.0));

        ExpectNoMsg(TimeSpan.FromMilliseconds(500));
        Assert.Equal(5830, Summary(actor).SolarW);
    }

    [Fact]
    public void Notifications_AreThrottled()
    {
        var system = AddEnergySystem(EnergyFakes.EnergyState(solar: 5800, consumption: 1200));
        SubscribeToChanges();
        var actor = CreateActor(time: TimeProvider.System, minPublishInterval: TimeSpan.FromSeconds(1.5));
        ExpectMsg<EnergySummaryChanged>(TimeSpan.FromSeconds(5));

        actor.Tell(Changed(system, "pv", 7000.0));
        actor.Tell(Changed(system, "pv", 8000.0));
        actor.Tell(Changed(system, "pv", 9000.0));

        // Nothing while the interval since the last notification runs, then one for all three.
        ExpectNoMsg(TimeSpan.FromMilliseconds(700));
        ExpectMsg<EnergySummaryChanged>(TimeSpan.FromSeconds(3));
        ExpectNoMsg(TimeSpan.FromMilliseconds(500));
        Assert.Equal(9000, Summary(actor).SolarW);
    }

    [Fact]
    public void ValuesOfOneReport_AreEvaluatedTogether()
    {
        var system = AddEnergySystem(EnergyFakes.EnergyState(solar: 5800, consumption: 1200));
        SubscribeToChanges();
        var actor = CreateActor(settleDelay: TimeSpan.FromMilliseconds(300));
        ExpectMsg<EnergySummaryChanged>(TimeSpan.FromSeconds(5));

        actor.Tell(Changed(system, "pv", 9000.0));
        actor.Tell(Changed(system, "home", 3000.0));
        actor.Tell(Changed(system, "bat", 6000.0));

        ExpectMsg<EnergySummaryChanged>(TimeSpan.FromSeconds(3));
        ExpectNoMsg(TimeSpan.FromMilliseconds(500));
        Assert.Equal(6000, Summary(actor).SpareW);
    }

    [Fact]
    public void EnergySystemBecomesUnreachable_Unavailable_AndBackWithData()
    {
        var system = AddEnergySystem(EnergyFakes.EnergyState(solar: 5800, consumption: 1200));
        var actor = CreateActor();
        AwaitSummary(actor, s => s.Available);

        actor.Tell(new DeviceHealthChanged(system.Id, false, "timeout"));
        Assert.False(Summary(actor).Available);

        // Arriving data is what makes a device healthy again.
        actor.Tell(Changed(system, "pv", 6000.0));
        Assert.True(Summary(actor).Available);
    }

    [Fact]
    public void EnergySystemStoredAsOffline_Unavailable()
    {
        AddEnergySystem(EnergyFakes.EnergyState(solar: 5800, consumption: 1200), online: false);
        var actor = CreateActor();

        Thread.Sleep(300);
        Assert.False(Summary(actor).Available);
    }

    [Fact]
    public void PluginOfTheEnergySystemUnreachable_Unavailable()
    {
        var system = AddEnergySystem(EnergyFakes.EnergyState(solar: 5800, consumption: 1200));
        var actor = CreateActor();
        AwaitSummary(actor, s => s.Available);

        actor.Tell(new PluginHealthChanged(system.CommunicationType, ApplicationStatusActor.UnreachableStatus, "no heartbeat"));
        Assert.False(Summary(actor).Available);

        actor.Tell(new PluginHealthChanged(system.CommunicationType, "running", null));
        Assert.True(Summary(actor).Available);
    }

    [Fact]
    public void PluginStatus_IsAskedFromTheStatusActorAtTheStart()
    {
        var system = AddEnergySystem(EnergyFakes.EnergyState(solar: 5800, consumption: 1200));
        var status = CreateTestProbe();
        var actor = CreateActor(statusActor: status.Ref);

        status.ExpectMsg<ApplicationStatusActor.GetAllStatuses>(TimeSpan.FromSeconds(3));
        status.Reply(new ApplicationStatusActor.AllStatusesResponse(new Dictionary<string, ApplicationStatusUpdate>
        {
            [system.CommunicationType] = new(system.CommunicationType, "error", 0),
        }));

        Thread.Sleep(300);
        Assert.False(Summary(actor).Available);
    }

    [Fact]
    public void Advice_AppearsAfterTheHold_AndNotifies()
    {
        AddEnergySystem(EnergyFakes.EnergyState(solar: 5800, consumption: 1200, battery: 4600, level: 92));
        var car = AddVehicle("Model 3", EnergyFakes.VehicleState(atHome: true, pluggedIn: false));
        SubscribeToChanges();
        var actor = CreateActor();
        ExpectMsg<EnergySummaryChanged>(TimeSpan.FromSeconds(5));
        Assert.Empty(Summary(actor).Advice);

        _time.AdvanceMinutes(5);
        // Any value of the car makes the actor look again; the level is unchanged.
        actor.Tell(Changed(car, "soc", 41.0));

        ExpectMsg<EnergySummaryChanged>(TimeSpan.FromSeconds(3));
        var summary = Summary(actor);
        Assert.True(summary.Enough);
        Assert.Equal(new ChargingAdvice(car.Id, "Model 3", AdviceKinds.PlugIn, 6, true), Assert.Single(summary.Advice));
    }

    [Fact]
    public void Advice_IsWithdrawnWhenTheCarReportsItIsPluggedIn()
    {
        AddEnergySystem(EnergyFakes.EnergyState(solar: 5800, consumption: 1200, battery: 4600));
        var car = AddVehicle("Model 3", EnergyFakes.VehicleState(atHome: true, pluggedIn: false));
        var actor = CreateActor();
        AwaitSummary(actor, s => s.Available);
        _time.AdvanceMinutes(5);
        Assert.Single(Summary(actor).Advice);

        actor.Tell(Changed(car, "cable", true));

        Assert.Empty(Summary(actor).Advice);
    }

    [Fact]
    public void ChargingCar_IsTakenOutOfTheHouse_ByItsTypedValues()
    {
        AddEnergySystem(EnergyFakes.EnergyState(solar: 9000, consumption: 6720));
        AddVehicle("Model 3", EnergyFakes.VehicleState(atHome: true, pluggedIn: true, charging: true, powerKw: 5.52, amps: 8));
        var actor = CreateActor();

        var summary = AwaitSummary(actor, s => s.Available);

        Assert.Equal(1200, summary.HouseW);
        Assert.Equal(6720, summary.ConsumptionW);
        Assert.Equal(7800, summary.SpareW);
    }

    [Fact]
    public void VehicleAddedLater_IsPickedUpWithItsFirstValue()
    {
        AddEnergySystem(EnergyFakes.EnergyState(solar: 5800, consumption: 1200, battery: 4600));
        var actor = CreateActor();
        AwaitSummary(actor, s => s.Available);

        var car = AddVehicle("Model Y", EnergyFakes.VehicleState(atHome: true, pluggedIn: false));
        actor.Tell(Changed(car, "here", true));
        // The read of the devices comes back on its own time; the hold starts when it has.
        Thread.Sleep(300);
        Summary(actor);
        _time.AdvanceMinutes(5);

        var advice = Assert.Single(Summary(actor).Advice);
        Assert.Equal(car.Id, advice.DeviceId);
        Assert.Equal("Model Y", advice.Name);
    }

    [Fact]
    public void LiveValues_AreNotOverwrittenByAnOlderRead()
    {
        var system = AddEnergySystem(EnergyFakes.EnergyState(solar: 5800, consumption: 1200));
        var actor = CreateActor();
        AwaitSummary(actor, s => s.Available);

        // A value heard after a read was started is newer than what that read brings back.
        _time.Advance(TimeSpan.FromSeconds(1));
        actor.Tell(Changed(system, "pv", 9000.0));
        Assert.Equal(9000, Summary(actor).SolarW);
        var unknown = Guid.NewGuid();
        _time.Advance(TimeSpan.FromSeconds(-1));
        actor.Tell(new DeviceStateChanged(unknown, "x", 1.0, DateTime.UtcNow));
        Thread.Sleep(300);

        Assert.Equal(9000, Summary(actor).SolarW);
    }

    // --- The inverter limit: a setting of the energy system device ---------------------------

    [Fact]
    public void InverterLimit_IsTwelveKilowatts_WhileItIsNotSet()
    {
        AddEnergySystem(EnergyFakes.EnergyState(solar: 3000, consumption: 1000));

        var summary = AwaitSummary(CreateActor(), s => s.Available);

        Assert.Equal(12000, summary.InverterLimitW);
    }

    [Fact]
    public void InverterLimit_IsWhatTheUserSet()
    {
        var system = EnergyFakes.EnergySystem();
        system.Settings[EnergySystemSettings.InverterLimitKw] = "10";
        _deviceRepo.CreateAsync(system);
        _stored[system.Id] = EnergyFakes.Stored(system.Id, EnergyFakes.EnergyState(solar: 3000, consumption: 1000));

        var summary = AwaitSummary(CreateActor(), s => s.Available);

        Assert.Equal(10000, summary.InverterLimitW);
    }

    [Fact]
    public void InverterLimit_ChangedWhileRunning_ShowsWithoutARestart_AndIsToldToClients()
    {
        var system = AddEnergySystem(EnergyFakes.EnergyState(solar: 3000, consumption: 1000));
        var changes = CreateTestProbe();
        DistributedPubSub.Get(Sys).Mediator.Tell(new Subscribe(EnergyAdvisorActor.ChangesTopic, changes.Ref), changes.Ref);
        changes.ExpectMsg<SubscribeAck>();
        var actor = Sys.ActorOf(EnergyAdvisorActor.Props(
            _deviceRepo, _stateRepo, null,
            time: _time, tickInterval: TimeSpan.FromMilliseconds(200), settleDelay: TimeSpan.Zero, minPublishInterval: TimeSpan.Zero));
        AwaitSummary(actor, s => s.Available && s.InverterLimitW == 12000);
        changes.ExpectMsg<EnergySummaryChanged>(TimeSpan.FromSeconds(5));

        // The user saves the setting on the device page.
        system.Settings[EnergySystemSettings.InverterLimitKw] = "8.5";
        _deviceRepo.UpdateAsync(system);

        AwaitSummary(actor, s => s.InverterLimitW == 8500);
        changes.ExpectMsg<EnergySummaryChanged>(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData(null, 12000)]
    [InlineData("", 12000)]
    [InlineData("abc", 12000)]
    [InlineData("0", 12000)]
    [InlineData("-3", 12000)]
    [InlineData("NaN", 12000)]
    [InlineData("10", 10000)]
    [InlineData(" 12.5 ", 12500)]
    [InlineData("7,2", 7200)]
    public void InverterLimit_IsReadLeniently(string? setting, int expectedWatts)
    {
        var system = EnergyFakes.EnergySystem();
        if (setting is not null) system.Settings[EnergySystemSettings.InverterLimitKw] = setting;

        Assert.Equal(expectedWatts, EnergyDeviceReader.InverterLimitW(system));
    }
}
