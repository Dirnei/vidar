namespace Vidar.Host.Energy;

public sealed record ChargingAdvice(Guid DeviceId, string Name, string Kind, int? Amps, bool Urgent);

/// <summary>
/// The energy summary as the API returns it. Without a reachable energy system only
/// <see cref="Available"/> (false) and an empty <see cref="Advice"/> carry meaning.
/// </summary>
public sealed record EnergySummary(
    bool Available,
    Guid? EnergySystemId,
    int? SolarW,
    int? HouseW,
    int? ConsumptionW,
    int? BatteryW,
    int? BatteryLevel,
    int? GridW,
    int? SpareW,
    int? ToBatteryW,
    int? ToGridW,
    int? FromGridW,
    int? FromBatteryW,
    int? SpareAmps,
    bool? Enough,
    string? MainSource,
    IReadOnlyList<ChargingAdvice> Advice)
{
    /// <summary>
    /// The most power the inverter can deliver to the house, in watts: a setting of the energy
    /// system device (<see cref="Vidar.Core.Model.EnergySystemSettings"/>), 12 kW while it is not set.
    /// </summary>
    public int InverterLimitW { get; init; } = Vidar.Core.Model.EnergySystemSettings.DefaultInverterLimitW;

    public static EnergySummary Unavailable { get; } = new(
        false, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, []);
}

/// <summary>
/// Calculation, hold and advice rules put together: values in, summary out. Keeps what the holds
/// need between evaluations and reads the time from the clock it is given. It only advises;
/// nothing here can reach a vehicle.
/// </summary>
public sealed class EnergyAdvisor
{
    private readonly SparePowerOptions _options;
    private readonly TimeProvider _time;
    private readonly HeldFlag _enough;
    private readonly Dictionary<Guid, AdviceHold> _adviceHolds = new();

    public EnergyAdvisor(SparePowerOptions? options = null, TimeProvider? time = null)
    {
        _options = options ?? new SparePowerOptions();
        _time = time ?? TimeProvider.System;
        _enough = new HeldFlag(_options.Hold);
    }

    /// <param name="flows">Null when there is no reachable energy system.</param>
    public EnergySummary Evaluate(Guid? energySystemId, EnergyFlows? flows, IReadOnlyCollection<VehicleSnapshot> vehicles)
    {
        var now = _time.GetUtcNow();

        if (flows is null)
        {
            // Advice goes at once; "enough" runs out over its hold, so that a restart of the
            // energy system's worker does not cost the five minutes again.
            _enough.Update(false, now);
            _adviceHolds.Clear();
            return EnergySummary.Unavailable;
        }

        var spare = SparePowerCalculator.Calculate(flows, vehicles, _options);
        var enough = _enough.Update(spare.EnoughNow, now);

        var candidates = ChargingAdvisor.Candidates(spare, vehicles, _options);
        var advice = new List<ChargingAdvice>();
        foreach (var vehicle in vehicles.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ThenBy(v => v.DeviceId))
        {
            if (!_adviceHolds.TryGetValue(vehicle.DeviceId, out var hold))
                _adviceHolds[vehicle.DeviceId] = hold = new AdviceHold(_options.Hold);
            if (hold.Update(candidates.GetValueOrDefault(vehicle.DeviceId), now) is { } held)
                advice.Add(new ChargingAdvice(vehicle.DeviceId, vehicle.Name, held.Kind, held.Amps, held.Urgent));
        }

        // Vehicles that no longer exist take their hold with them.
        foreach (var gone in _adviceHolds.Keys.Where(id => vehicles.All(v => v.DeviceId != id)).ToList())
            _adviceHolds.Remove(gone);

        return new EnergySummary(
            true, energySystemId,
            spare.SolarW, spare.HouseW, spare.ConsumptionW,
            spare.BatteryW, spare.BatteryLevel, spare.GridW,
            spare.SpareW, spare.ToBatteryW, spare.ToGridW, spare.FromGridW, spare.FromBatteryW,
            spare.SpareAmps, enough, spare.MainSource, advice);
    }
}
