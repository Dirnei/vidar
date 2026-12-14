using Vidar.Host.Energy;

namespace Vidar.Host.Tests.Energy;

// The rules without time; the hold is covered in HoldsTests and EnergyAdvisorTests.
public sealed class ChargingAdvisorTests
{
    private static readonly SparePowerOptions Options = new();

    // Spare power that is enough for exactly this many amperes.
    private static SparePower Spare(int amps, int? houseBattery = 50) =>
        SparePowerCalculator.Calculate(new EnergyFlows(amps * 690 + 100, 0, 0, 0, houseBattery), [], Options);

    private static VehicleSnapshot Car(
        bool? atHome = true, bool? pluggedIn = true, bool? charging = false, double? amps = null,
        double? level = 41, double? limit = 80, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), "Car", atHome, pluggedIn, charging, null, amps, level, limit);

    private static AdviceCandidate? Advice(SparePower spare, VehicleSnapshot car) =>
        ChargingAdvisor.Candidates(spare, [car], Options).GetValueOrDefault(car.DeviceId);

    [Fact]
    public void PluggedInAndIdle_Start() =>
        Assert.Equal(new AdviceCandidate(AdviceKinds.Start, 7), Advice(Spare(7), Car()));

    [Fact]
    public void PluggedInAndIdle_NotEnough_Nothing() =>
        Assert.Null(Advice(Spare(4), Car()));

    [Fact]
    public void NotEnoughWhileCharging_Stop() =>
        Assert.Equal(new AdviceCandidate(AdviceKinds.Stop, null), Advice(Spare(4), Car(charging: true, amps: 8)));

    [Theory]
    [InlineData(8, 8)]
    [InlineData(8, 9)]
    [InlineData(8, 7)]
    public void WithinOneAmpere_Nothing(int carAmps, int spareAmps) =>
        Assert.Null(Advice(Spare(spareAmps), Car(charging: true, amps: carAmps)));

    [Fact]
    public void AtHomeUnplugged_PlugIn() =>
        Assert.Equal(new AdviceCandidate(AdviceKinds.PlugIn, 6), Advice(Spare(6), Car(pluggedIn: false, charging: false)));

    [Fact]
    public void AtHomeUnplugged_NotEnough_Nothing() =>
        Assert.Null(Advice(Spare(4), Car(pluggedIn: false)));

    [Fact]
    public void SurplusDropsWhileCharging_Reduce() =>
        Assert.Equal(new AdviceCandidate(AdviceKinds.Reduce, 8), Advice(Spare(8), Car(charging: true, amps: 11)));

    [Fact]
    public void SurplusGrowsWhileCharging_Raise() =>
        Assert.Equal(new AdviceCandidate(AdviceKinds.Raise, 10), Advice(Spare(10), Car(charging: true, amps: 6)));

    [Fact]
    public void Raise_NeverNamesMoreThanSixteenAmperes() =>
        Assert.Equal(new AdviceCandidate(AdviceKinds.Raise, 16), Advice(Spare(20), Car(charging: true, amps: 6)));

    [Theory]
    [InlineData(80, 80)]
    [InlineData(85, 80)]
    public void AtItsLimit_Nothing(double level, double limit)
    {
        Assert.Null(Advice(Spare(10), Car(level: level, limit: limit)));
        Assert.Null(Advice(Spare(10), Car(pluggedIn: false, level: level, limit: limit)));
        Assert.Null(Advice(Spare(2), Car(charging: true, amps: 8, level: level, limit: limit)));
    }

    [Fact]
    public void AwayFromHome_Nothing()
    {
        Assert.Null(Advice(Spare(10), Car(atHome: false)));
        Assert.Null(Advice(Spare(10), Car(atHome: false, pluggedIn: false)));
        Assert.Null(Advice(Spare(2), Car(atHome: false, charging: true, amps: 8)));
    }

    [Fact]
    public void UnknownValues_Nothing()
    {
        Assert.Null(Advice(Spare(10), Car(atHome: null)));
        Assert.Null(Advice(Spare(10), Car(pluggedIn: null)));
        Assert.Null(Advice(Spare(10), Car(charging: null)));
        // Charging at an unknown current: nothing to compare the spare current with.
        Assert.Null(Advice(Spare(10), Car(charging: true, amps: null)));
    }

    [Theory]
    [InlineData(90, true)]
    [InlineData(100, true)]
    [InlineData(89, false)]
    [InlineData(null, false)]
    public void PlugIn_IsUrgentWhenTheHouseBatteryIsNearlyFull(int? houseBattery, bool urgent) =>
        Assert.Equal(urgent, Advice(Spare(6, houseBattery), Car(pluggedIn: false))!.Urgent);

    [Fact]
    public void OnlyPlugIn_IsEverUrgent()
    {
        Assert.False(Advice(Spare(7, 95), Car())!.Urgent);
        Assert.False(Advice(Spare(10, 95), Car(charging: true, amps: 6))!.Urgent);
    }

    [Fact]
    public void TwoCarsCharging_NobodyIsToldToRaise()
    {
        var a = Car(charging: true, amps: 6);
        var b = Car(charging: true, amps: 8);

        var advice = ChargingAdvisor.Candidates(Spare(14), [a, b], Options);

        Assert.Empty(advice);
    }

    [Fact]
    public void TwoCarsCharging_OnlyTheHigherCurrentIsToldToReduce()
    {
        var low = Car(charging: true, amps: 9);
        var high = Car(charging: true, amps: 12);

        var advice = ChargingAdvisor.Candidates(Spare(6), [low, high], Options);

        Assert.Equal(new AdviceCandidate(AdviceKinds.Reduce, 6), Assert.Single(advice).Value);
        Assert.Equal(high.DeviceId, advice.Keys.Single());
    }

    [Fact]
    public void TwoCarsCharging_OnlyTheHigherCurrentIsToldToStop()
    {
        var low = Car(charging: true, amps: 6);
        var high = Car(charging: true, amps: 10);

        var advice = ChargingAdvisor.Candidates(Spare(3), [high, low], Options);

        Assert.Equal(new AdviceCandidate(AdviceKinds.Stop, null), Assert.Single(advice).Value);
        Assert.Equal(high.DeviceId, advice.Keys.Single());
    }

    [Fact]
    public void TwoCarsCharging_AtTheSameCurrent_OneOfThemIsToldAndAlwaysTheSame()
    {
        var first = Car(charging: true, amps: 8, id: new Guid("00000000-0000-0000-0000-000000000001"));
        var second = Car(charging: true, amps: 8, id: new Guid("00000000-0000-0000-0000-000000000002"));

        Assert.Equal(first.DeviceId, ChargingAdvisor.Candidates(Spare(3), [first, second], Options).Keys.Single());
        Assert.Equal(first.DeviceId, ChargingAdvisor.Candidates(Spare(3), [second, first], Options).Keys.Single());
    }

    [Fact]
    public void TwoCars_OnlyOneCharging_AreJudgedOnTheirOwn()
    {
        var charging = Car(charging: true, amps: 6);
        var away = Car(atHome: false, charging: true, amps: 16);
        var idle = Car();

        var advice = ChargingAdvisor.Candidates(Spare(10), [charging, away, idle], Options);

        Assert.Equal(new AdviceCandidate(AdviceKinds.Raise, 10), advice[charging.DeviceId]);
        Assert.Equal(new AdviceCandidate(AdviceKinds.Start, 10), advice[idle.DeviceId]);
        Assert.False(advice.ContainsKey(away.DeviceId));
    }

    [Fact]
    public void TwoCarsCharging_AThirdIdleCarKeepsItsAdvice()
    {
        var a = Car(charging: true, amps: 6);
        var b = Car(charging: true, amps: 8);
        var unplugged = Car(pluggedIn: false);

        var advice = ChargingAdvisor.Candidates(Spare(14), [a, b, unplugged], Options);

        Assert.Equal(AdviceKinds.PlugIn, Assert.Single(advice).Value.Kind);
    }
}
