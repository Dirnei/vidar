using Vidar.Host.Energy;

namespace Vidar.Host.Tests.Energy;

// Calculation, hold and advice together, on a clock the test moves.
public sealed class EnergyAdvisorTests
{
    private static readonly Guid SystemId = Guid.NewGuid();
    private readonly ManualTimeProvider _time = new();
    private readonly EnergyAdvisor _advisor;

    public EnergyAdvisorTests() => _advisor = new EnergyAdvisor(new SparePowerOptions(), _time);

    // 1,200 W in the house and enough on the roof for this many amperes to be spare. A car that
    // charges is part of the consumption, as it is in what the energy system measures.
    private static EnergyFlows Sun(int amps, double houseBattery = 50, int carAmps = 0) =>
        new(1200 + amps * 690 + 50, 1200 + carAmps * 690, 0, 0, houseBattery);

    private static VehicleSnapshot Car(
        Guid id, bool atHome = true, bool pluggedIn = true, bool charging = false, double? amps = null,
        double level = 41, double limit = 80) =>
        new(id, "Model 3", atHome, pluggedIn, charging, null, amps, level, limit);

    private EnergySummary Evaluate(EnergyFlows? flows, params VehicleSnapshot[] vehicles) =>
        _advisor.Evaluate(flows is null ? null : SystemId, flows, vehicles);

    // Evaluates once a minute, as the actor's timer does, and returns the last summary.
    private EnergySummary Hold(int minutes, EnergyFlows flows, params VehicleSnapshot[] vehicles)
    {
        var summary = Evaluate(flows, vehicles);
        for (var passed = 0; passed < minutes; passed++)
        {
            _time.AdvanceMinutes(1);
            summary = Evaluate(flows, vehicles);
        }
        return summary;
    }

    [Fact]
    public void Summary_CarriesTheFlowsAndTheSparePower()
    {
        var summary = Evaluate(new EnergyFlows(5800, 1200, 4300, -300, 78));

        Assert.True(summary.Available);
        Assert.Equal(SystemId, summary.EnergySystemId);
        Assert.Equal(5800, summary.SolarW);
        Assert.Equal(1200, summary.HouseW);
        Assert.Equal(1200, summary.ConsumptionW);
        Assert.Equal(4300, summary.BatteryW);
        Assert.Equal(78, summary.BatteryLevel);
        Assert.Equal(-300, summary.GridW);
        Assert.Equal(4600, summary.SpareW);
        Assert.Equal(4300, summary.ToBatteryW);
        Assert.Equal(300, summary.ToGridW);
        Assert.Equal(0, summary.FromGridW);
        Assert.Equal(0, summary.FromBatteryW);
        Assert.Equal(6, summary.SpareAmps);
        Assert.Equal(MainSources.Solar, summary.MainSource);
        Assert.Empty(summary.Advice);
    }

    [Fact]
    public void NoEnergySystem_Unavailable_WithoutSparePowerOrNotices()
    {
        var car = Car(Guid.NewGuid(), pluggedIn: false);
        Assert.Single(Hold(6, Sun(6), car).Advice);

        var summary = Evaluate(null, car);

        Assert.False(summary.Available);
        Assert.Null(summary.SpareW);
        Assert.Null(summary.SpareAmps);
        Assert.Null(summary.Enough);
        Assert.Empty(summary.Advice);
    }

    [Fact]
    public void Enough_OnlyAfterFiveMinutes_ButTheCurrentIsReportedAtOnce()
    {
        var first = Evaluate(Sun(6));
        Assert.Equal(6, first.SpareAmps);
        Assert.False(first.Enough);

        _time.AdvanceMinutes(4);
        Assert.False(Evaluate(Sun(6)).Enough);
        _time.AdvanceMinutes(1);
        Assert.True(Evaluate(Sun(6)).Enough);
    }

    [Fact]
    public void Enough_BelowFiveAmperes_ReportsTheCurrentButNotEnough()
    {
        var summary = Hold(10, Sun(4));

        Assert.Equal(4, summary.SpareAmps);
        Assert.False(summary.Enough);
    }

    [Fact]
    public void Enough_SurvivesAPassingCloud()
    {
        Assert.True(Hold(10, Sun(6)).Enough);

        Assert.True(Evaluate(Sun(2)).Enough);
        _time.AdvanceMinutes(2);
        Assert.True(Evaluate(Sun(2)).Enough);
        Assert.True(Evaluate(Sun(6)).Enough);
        Assert.True(Hold(10, Sun(6)).Enough);
    }

    [Fact]
    public void Enough_NeverOnAfterAShortSunnySpell()
    {
        Assert.False(Hold(3, Sun(6)).Enough);
        Assert.False(Hold(10, Sun(2)).Enough);
    }

    [Fact]
    public void Enough_GoesAfterFiveMinutesBelow()
    {
        Hold(6, Sun(6));

        Assert.True(Hold(4, Sun(2)).Enough);
        _time.AdvanceMinutes(1);
        Assert.False(Evaluate(Sun(2)).Enough);
    }

    [Fact]
    public void CarAtHomeUnpluggedSunOut_PlugInAfterFiveMinutes()
    {
        var car = Car(Guid.NewGuid(), pluggedIn: false, level: 41, limit: 80);

        Assert.Empty(Hold(4, Sun(6), car).Advice);
        var advice = Assert.Single(Hold(1, Sun(6), car).Advice);

        Assert.Equal(new ChargingAdvice(car.DeviceId, "Model 3", AdviceKinds.PlugIn, 6, false), advice);
    }

    [Fact]
    public void BatteryNearlyFull_PlugInIsUrgent()
    {
        var car = Car(Guid.NewGuid(), pluggedIn: false);

        var advice = Assert.Single(Hold(5, Sun(6, houseBattery: 92), car).Advice);

        Assert.Equal(AdviceKinds.PlugIn, advice.Kind);
        Assert.True(advice.Urgent);
    }

    [Fact]
    public void PluggedIn_WithdrawsPlugInAtOnce()
    {
        var id = Guid.NewGuid();
        Assert.Single(Hold(5, Sun(6), Car(id, pluggedIn: false)).Advice);

        // The next advice ("start") has its own five minutes to wait.
        Assert.Empty(Evaluate(Sun(6), Car(id, pluggedIn: true)).Advice);
        var start = Assert.Single(Hold(5, Sun(6), Car(id, pluggedIn: true)).Advice);
        Assert.Equal(AdviceKinds.Start, start.Kind);
        Assert.Equal(6, start.Amps);
    }

    [Fact]
    public void CarLeaves_WithdrawsAdviceAtOnce()
    {
        var id = Guid.NewGuid();
        Assert.Single(Hold(5, Sun(6), Car(id, pluggedIn: false)).Advice);

        Assert.Empty(Evaluate(Sun(6), Car(id, atHome: false, pluggedIn: false)).Advice);
    }

    [Fact]
    public void CarReachesItsLimit_WithdrawsAdviceAtOnce()
    {
        var id = Guid.NewGuid();
        Assert.Single(Hold(5, Sun(10, carAmps: 6), Car(id, charging: true, amps: 6)).Advice);

        Assert.Empty(Evaluate(Sun(10, carAmps: 6), Car(id, charging: true, amps: 6, level: 80, limit: 80)).Advice);
    }

    [Fact]
    public void SurplusDropsWhileCharging_ReduceAfterFiveMinutes_NotAfterThree()
    {
        var car = Car(Guid.NewGuid(), charging: true, amps: 11);

        Assert.Empty(Hold(3, Sun(8, carAmps: 11), car).Advice);
        var advice = Assert.Single(Hold(2, Sun(8, carAmps: 11), car).Advice);

        Assert.Equal(AdviceKinds.Reduce, advice.Kind);
        Assert.Equal(8, advice.Amps);
    }

    [Fact]
    public void SurplusGrowsWhileCharging_RaiseAfterFiveMinutes()
    {
        var car = Car(Guid.NewGuid(), charging: true, amps: 6);

        var advice = Assert.Single(Hold(5, Sun(10, carAmps: 6), car).Advice);

        Assert.Equal(AdviceKinds.Raise, advice.Kind);
        Assert.Equal(10, advice.Amps);
    }

    [Fact]
    public void NotEnoughWhileCharging_StopWithoutACurrent()
    {
        var car = Car(Guid.NewGuid(), charging: true, amps: 8);

        var advice = Assert.Single(Hold(5, Sun(2, carAmps: 8), car).Advice);

        Assert.Equal(AdviceKinds.Stop, advice.Kind);
        Assert.Null(advice.Amps);
    }

    [Fact]
    public void WithinOneAmpere_NeverAnyAdvice()
    {
        var car = Car(Guid.NewGuid(), charging: true, amps: 8);

        Assert.Empty(Hold(20, Sun(8, carAmps: 8), car).Advice);
    }

    [Fact]
    public void ActedOn_TheAdviceGoes()
    {
        var id = Guid.NewGuid();
        Assert.Single(Hold(5, Sun(8, carAmps: 11), Car(id, charging: true, amps: 11)).Advice);

        // Nobody but the user changes the current; once the car reports 8 A there is nothing left to say.
        Assert.Empty(Evaluate(Sun(8, carAmps: 8), Car(id, charging: true, amps: 8)).Advice);
    }

    [Fact]
    public void NotActedOn_TheAdviceStays()
    {
        var car = Car(Guid.NewGuid(), charging: true, amps: 11);
        Hold(5, Sun(8, carAmps: 11), car);

        var advice = Assert.Single(Hold(30, Sun(8, carAmps: 11), car).Advice);

        Assert.Equal(AdviceKinds.Reduce, advice.Kind);
        Assert.Equal(8, advice.Amps);
    }

    [Fact]
    public void TwoCarsCharging_OnlyTheHigherOneIsAdvised()
    {
        var low = Car(Guid.NewGuid(), charging: true, amps: 7);
        var high = Car(Guid.NewGuid(), charging: true, amps: 12);

        // Both draw power, so the house is what is left of the consumption.
        var flows = new EnergyFlows(1200 + 6 * 690 + 50, 1200 + 19 * 690, 0, 0, 50);
        var advice = Assert.Single(Hold(5, flows, low, high).Advice);

        Assert.Equal(high.DeviceId, advice.DeviceId);
        Assert.Equal(AdviceKinds.Reduce, advice.Kind);
        Assert.Equal(6, advice.Amps);
    }

    [Fact]
    public void Advice_IsListedByVehicleName()
    {
        var b = Car(Guid.NewGuid(), pluggedIn: false) with { Name = "Model Y" };
        var a = Car(Guid.NewGuid(), pluggedIn: false) with { Name = "Model 3" };

        var advice = Hold(5, Sun(6), b, a).Advice;

        Assert.Equal(["Model 3", "Model Y"], advice.Select(x => x.Name));
    }
}
