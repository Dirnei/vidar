namespace Vidar.Host.Energy;

/// <summary>
/// The only place that knows which way an energy system's raw grid and battery power point.
/// Everything else works on the normalized <see cref="EnergyFlows"/>.
/// </summary>
public static class EnergySystemSigns
{
    // ASSUMPTION, NOT YET VERIFIED AGAINST THE LIVE SYSTEM (energy-dashboard task 1.2).
    // The only energy system today is the E3/DC. Its worker passes EMS_POWER_BAT and
    // EMS_POWER_GRID through untouched (E3dc.Net's ToEmsPowerSnapshot reads the raw RSCP
    // integers), and RSCP defines them as:
    //   battery power  > 0  the battery charges,   < 0  it discharges
    //   grid power     > 0  the house buys,        < 0  it feeds in
    // which already is the normalized convention, so both factors are +1. The sample values in
    // the E3/DC tests of this repository do not balance under any convention and are no evidence.
    // To verify live: solar + grid - battery must come out at about the consumption. If a value
    // points the other way, flip its factor here; nothing else changes.
    private const double BatteryChargingFactor = 1;
    private const double GridImportFactor = 1;

    /// <summary>
    /// The normalized flows, or null while solar production or consumption is unknown. A system
    /// without a battery or without a grid reading counts as zero there.
    /// </summary>
    public static EnergyFlows? ToFlows(
        double? solarW, double? consumptionW, double? rawBatteryW, double? rawGridW, double? batteryLevel)
    {
        if (solarW is not { } solar || consumptionW is not { } consumption) return null;
        return new EnergyFlows(
            solar,
            consumption,
            (rawBatteryW ?? 0) * BatteryChargingFactor,
            (rawGridW ?? 0) * GridImportFactor,
            batteryLevel);
    }
}
