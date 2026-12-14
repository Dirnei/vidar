namespace Vidar.Host.Energy;

public static class AdviceKinds
{
    public const string PlugIn = "plug_in";
    public const string Start = "start";
    public const string Raise = "raise";
    public const string Reduce = "reduce";
    public const string Stop = "stop";
}

/// <summary>What a vehicle should be told right now, before the hold. Amps is null for "stop".</summary>
public sealed record AdviceCandidate(string Kind, int? Amps, bool Urgent = false);

/// <summary>
/// The advice rules, without time: which advice each vehicle would get from the present values.
/// </summary>
public static class ChargingAdvisor
{
    public static Dictionary<Guid, AdviceCandidate> Candidates(
        SparePower spare, IReadOnlyCollection<VehicleSnapshot> vehicles, SparePowerOptions options)
    {
        var result = new Dictionary<Guid, AdviceCandidate>();
        foreach (var vehicle in vehicles)
            if (CandidateFor(spare, vehicle, options) is { } candidate)
                result[vehicle.DeviceId] = candidate;

        // Each car is judged against the whole spare power, so two charging cars would both be
        // told to take all of it. Until the power is shared properly: nobody is told to raise, and
        // only the car drawing the higher current is told to reduce or stop.
        var charging = vehicles.Where(v => v.ChargingAtHome).ToList();
        if (charging.Count > 1)
        {
            var highest = charging
                .OrderByDescending(v => v.ChargeAmps ?? double.MinValue)
                .ThenBy(v => v.DeviceId)
                .First().DeviceId;
            foreach (var vehicle in charging)
            {
                if (!result.TryGetValue(vehicle.DeviceId, out var candidate)) continue;
                var keep = candidate.Kind is AdviceKinds.Reduce or AdviceKinds.Stop && vehicle.DeviceId == highest;
                if (!keep) result.Remove(vehicle.DeviceId);
            }
        }

        return result;
    }

    private static AdviceCandidate? CandidateFor(SparePower spare, VehicleSnapshot vehicle, SparePowerOptions options)
    {
        if (vehicle.AtHome != true) return null;
        if (vehicle.PluggedIn is not { } pluggedIn) return null;
        // A car at its limit takes nothing more, whatever the roof delivers.
        if (vehicle is { BatteryLevel: { } level, ChargeLimit: { } limit } && level >= limit) return null;

        if (!pluggedIn)
        {
            if (!spare.EnoughNow) return null;
            var urgent = spare.BatteryLevel is { } houseBattery && houseBattery >= options.UrgentBatteryLevel;
            return new AdviceCandidate(AdviceKinds.PlugIn, spare.SpareAmps, urgent);
        }

        if (vehicle.Charging is not { } charging) return null;
        if (!charging)
            return spare.EnoughNow ? new AdviceCandidate(AdviceKinds.Start, spare.SpareAmps) : null;

        if (!spare.EnoughNow) return new AdviceCandidate(AdviceKinds.Stop, null);
        if (vehicle.ChargeAmps is not { } chargeAmps) return null;

        var current = (int)Math.Round(chargeAmps);
        if (spare.SpareAmps > current + options.ToleranceAmps) return new AdviceCandidate(AdviceKinds.Raise, spare.SpareAmps);
        if (spare.SpareAmps < current - options.ToleranceAmps) return new AdviceCandidate(AdviceKinds.Reduce, spare.SpareAmps);
        return null;
    }
}
