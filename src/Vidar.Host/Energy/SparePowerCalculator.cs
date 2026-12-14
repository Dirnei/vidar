namespace Vidar.Host.Energy;

public static class MainSources
{
    public const string Solar = "solar";
    public const string Battery = "battery";
    public const string Grid = "grid";
}

/// <summary>What the flows amount to right now, before any hold is applied. Whole watts.</summary>
public sealed record SparePower(
    int SolarW,
    int HouseW,
    int ConsumptionW,
    int BatteryW,
    int GridW,
    int? BatteryLevel,
    int SpareW,
    int ToBatteryW,
    int ToGridW,
    int FromGridW,
    int FromBatteryW,
    int SpareAmps,
    bool EnoughNow,
    string? MainSource);

public static class SparePowerCalculator
{
    public static SparePower Calculate(
        EnergyFlows flows, IReadOnlyCollection<VehicleSnapshot> vehicles, SparePowerOptions options)
    {
        var solar = Math.Max(0, flows.SolarW);
        var consumption = Math.Max(0, flows.ConsumptionW);

        // The energy system measures everything behind the meter, so a car charging at home is
        // inside the consumption. Taking it out keeps the power the car already uses spare.
        var carPower = vehicles.Where(v => v.ChargingAtHome).Sum(v => CarPower(v, options));
        var house = Math.Max(0, consumption - carPower);
        var spare = (int)Math.Round(Math.Max(0, solar - house));

        var toBattery = Math.Max(0, flows.BatteryW);
        var toGrid = Math.Max(0, -flows.GridW);
        // The two shares are drawn as segments of the spare power. With a car taking part of it
        // (or the battery charging from the grid) they would overshoot, so they shrink together.
        var shares = toBattery + toGrid;
        if (shares > spare)
        {
            var scale = shares > 0 ? spare / shares : 0;
            toBattery *= scale;
            toGrid *= scale;
        }

        var fromGrid = Math.Max(0, flows.GridW);
        var fromBattery = Math.Max(0, -flows.BatteryW);

        var amps = (int)Math.Min(options.MaxAmps, Math.Floor(spare / options.WattsPerAmp));

        return new SparePower(
            SolarW: (int)Math.Round(solar),
            HouseW: (int)Math.Round(house),
            ConsumptionW: (int)Math.Round(consumption),
            BatteryW: (int)Math.Round(flows.BatteryW),
            GridW: (int)Math.Round(flows.GridW),
            BatteryLevel: flows.BatteryLevel is { } level ? (int)Math.Round(level) : null,
            SpareW: spare,
            ToBatteryW: (int)Math.Round(toBattery),
            ToGridW: (int)Math.Round(toGrid),
            FromGridW: (int)Math.Round(fromGrid),
            FromBatteryW: (int)Math.Round(fromBattery),
            SpareAmps: amps,
            EnoughNow: amps >= options.MinAmps,
            MainSource: MainSource(solar, consumption, fromBattery, fromGrid));
    }

    // A car that reports no charge power is taken at its charging current on all phases.
    private static double CarPower(VehicleSnapshot vehicle, SparePowerOptions options) =>
        Math.Max(0, vehicle.ChargePowerW ?? (vehicle.ChargeAmps ?? 0) * options.WattsPerAmp);

    // Whichever supplies the largest share of the consumption; the roof wins a tie, then the battery.
    private static string? MainSource(double solar, double consumption, double fromBattery, double fromGrid)
    {
        var solarDirect = Math.Min(solar, consumption);
        if (solarDirect <= 0 && fromBattery <= 0 && fromGrid <= 0) return null;
        if (solarDirect >= fromBattery && solarDirect >= fromGrid) return MainSources.Solar;
        return fromBattery >= fromGrid ? MainSources.Battery : MainSources.Grid;
    }
}
