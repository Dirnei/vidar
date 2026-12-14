using Vidar.Host.Energy;

namespace Vidar.Host.Tests.Energy;

// Flows are given normalized: battery > 0 charges, grid > 0 buys.
public sealed class SparePowerCalculatorTests
{
    private static readonly SparePowerOptions Options = new();

    private static SparePower Calculate(EnergyFlows flows, params VehicleSnapshot[] vehicles) =>
        SparePowerCalculator.Calculate(flows, vehicles, Options);

    private static VehicleSnapshot Car(bool atHome = true, bool charging = true, double? powerW = null, double? amps = null) =>
        new(Guid.NewGuid(), "Car", atHome, true, charging, powerW, amps, 50, 80);

    [Fact]
    public void Options_DefaultToTheFixedRule()
    {
        Assert.Equal(3, Options.Phases);
        Assert.Equal(230, Options.Volts);
        Assert.Equal(5, Options.MinAmps);
        Assert.Equal(16, Options.MaxAmps);
        Assert.Equal(TimeSpan.FromMinutes(5), Options.Hold);
        Assert.Equal(90, Options.UrgentBatteryLevel);
        Assert.Equal(690, Options.WattsPerAmp);
    }

    [Fact]
    public void BatteryCharging_CountsAsSpare()
    {
        var result = Calculate(new EnergyFlows(5800, 1200, 4300, -300, 78));

        Assert.Equal(4600, result.SpareW);
        Assert.Equal(4300, result.ToBatteryW);
        Assert.Equal(300, result.ToGridW);
        Assert.Equal(0, result.FromGridW);
        Assert.Equal(0, result.FromBatteryW);
        Assert.Equal(1200, result.HouseW);
        Assert.Equal(1200, result.ConsumptionW);
        Assert.Equal(4300, result.BatteryW);
        Assert.Equal(-300, result.GridW);
        Assert.Equal(78, result.BatteryLevel);
    }

    [Fact]
    public void ChargingCar_DoesNotHideThePowerItUses()
    {
        var result = Calculate(new EnergyFlows(9000, 6720, 2280, 0, 50), Car(powerW: 5520));

        Assert.Equal(7800, result.SpareW);
        Assert.Equal(1200, result.HouseW);
        Assert.Equal(6720, result.ConsumptionW);
    }

    [Fact]
    public void CarAwayFromHome_OrNotCharging_IsNotTakenOut()
    {
        var flows = new EnergyFlows(9000, 6720, 0, 0, 50);

        Assert.Equal(2280, Calculate(flows, Car(atHome: false, powerW: 5520)).SpareW);
        Assert.Equal(2280, Calculate(flows, Car(charging: false, powerW: 5520)).SpareW);
    }

    [Fact]
    public void CarWithoutChargePower_IsTakenAtItsCurrent()
    {
        var result = Calculate(new EnergyFlows(9000, 6720, 0, 0, 50), Car(amps: 8));

        Assert.Equal(6720 - 8 * 690, result.HouseW);
    }

    [Fact]
    public void TwoCarsCharging_AreBothTakenOut()
    {
        var result = Calculate(new EnergyFlows(12000, 9000, 0, 0, 50), Car(powerW: 4140), Car(powerW: 3450));

        Assert.Equal(1410, result.HouseW);
        Assert.Equal(10590, result.SpareW);
    }

    [Fact]
    public void House_NeverBelowZero()
    {
        var result = Calculate(new EnergyFlows(3000, 2000, 0, 0, 50), Car(powerW: 5520));

        Assert.Equal(0, result.HouseW);
        Assert.Equal(3000, result.SpareW);
    }

    [Fact]
    public void HouseBuysPower()
    {
        var result = Calculate(new EnergyFlows(400, 2800, -600, 1800, 20));

        Assert.Equal(0, result.SpareW);
        Assert.Equal(1800, result.FromGridW);
        Assert.Equal(600, result.FromBatteryW);
        Assert.Equal(0, result.ToBatteryW);
        Assert.Equal(0, result.ToGridW);
        Assert.Equal(0, result.SpareAmps);
        Assert.False(result.EnoughNow);
    }

    [Fact]
    public void Shares_NeverExceedTheSparePower()
    {
        // 7,800 W spare; the car takes 5,520 W of it, the battery 1,500 W and the grid 780 W.
        var withCar = Calculate(new EnergyFlows(9000, 6720, 1500, -780, 50), Car(powerW: 5520));
        Assert.Equal(1500, withCar.ToBatteryW);
        Assert.Equal(780, withCar.ToGridW);

        // The battery also charges from the grid: more goes into it than is spare.
        var overshoot = Calculate(new EnergyFlows(2000, 1000, 3000, 2000, 50));
        Assert.Equal(1000, overshoot.SpareW);
        Assert.Equal(1000, overshoot.ToBatteryW);
        Assert.Equal(0, overshoot.ToGridW);

        // Both shrink by the same factor.
        var both = Calculate(new EnergyFlows(2000, 1000, 1500, -500, 50));
        Assert.Equal(750, both.ToBatteryW);
        Assert.Equal(250, both.ToGridW);
    }

    [Theory]
    [InlineData(4600, 6, true)]   // enough for six amperes
    [InlineData(3400, 4, false)]  // just under the minimum
    [InlineData(3449, 4, false)]
    [InlineData(3450, 5, true)]
    [InlineData(13000, 16, true)] // more than a car can take
    [InlineData(0, 0, false)]
    public void SparePower_AsChargingCurrent(int spareW, int amps, bool enough)
    {
        var result = Calculate(new EnergyFlows(spareW + 1000, 1000, 0, 0, 50));

        Assert.Equal(spareW, result.SpareW);
        Assert.Equal(amps, result.SpareAmps);
        Assert.Equal(enough, result.EnoughNow);
    }

    [Fact]
    public void MainSource_Solar_OnASunnyDay() =>
        Assert.Equal(MainSources.Solar, Calculate(new EnergyFlows(5800, 1200, 4300, -300, 78)).MainSource);

    [Fact]
    public void MainSource_Battery_InTheEvening() =>
        Assert.Equal(MainSources.Battery, Calculate(new EnergyFlows(0, 900, -900, 0, 60)).MainSource);

    [Fact]
    public void MainSource_Grid_WhenMostlyBought() =>
        Assert.Equal(MainSources.Grid, Calculate(new EnergyFlows(400, 2800, -600, 1800, 20)).MainSource);

    [Fact]
    public void MainSource_None_WhenNothingFlows() =>
        Assert.Null(Calculate(new EnergyFlows(0, 0, 0, 0, 50)).MainSource);

    [Fact]
    public void Signs_RawValuesAreTakenAsNormalized_AndMissingOnesAsZero()
    {
        // The assumption documented in EnergySystemSigns: battery > 0 charges, grid > 0 buys.
        Assert.Equal(new EnergyFlows(5800, 1200, 4300, -300, 78), EnergySystemSigns.ToFlows(5800, 1200, 4300, -300, 78));

        Assert.Equal(new EnergyFlows(100, 200, 0, 0, null), EnergySystemSigns.ToFlows(100, 200, null, null, null));
        Assert.Null(EnergySystemSigns.ToFlows(null, 200, 0, 0, 50));
        Assert.Null(EnergySystemSigns.ToFlows(100, null, 0, 0, 50));
    }
}
