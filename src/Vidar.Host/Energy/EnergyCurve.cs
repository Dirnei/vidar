namespace Vidar.Host.Energy;

public sealed record EnergyCurvePoint(DateTimeOffset T, int? SolarW, int? ConsumptionW);

public sealed record EnergyToday(
    int IntervalMinutes,
    DateTimeOffset Start,
    double ProducedKwh,
    IReadOnlyList<EnergyCurvePoint> Points);

/// <summary>
/// Today's curve from recorded values: the local day cut into fixed intervals, each with the
/// average power in it, and the energy produced since midnight.
///
/// The state history holds changes, not samples: a recorded value stands from the time it was
/// reported until the next one. So an interval's average weights each value by how long it stood,
/// and a value is carried through intervals without an entry (solar at 0 W all night is one
/// entry). The value in effect at midnight is the last one recorded before it.
/// </summary>
public static class EnergyCurve
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    /// <summary>Midnight of the local day <paramref name="now"/> falls in, as an instant.</summary>
    public static DateTimeOffset LocalMidnight(DateTimeOffset now, TimeZoneInfo zone)
    {
        var midnight = TimeZoneInfo.ConvertTime(now, zone).Date;
        // Where the clocks go forward at midnight the day starts at the first time that exists.
        while (zone.IsInvalidTime(midnight)) midnight = midnight.AddMinutes(30);
        return new DateTimeOffset(midnight, zone.GetUtcOffset(midnight)).ToUniversalTime();
    }

    /// <param name="solar">Recorded solar production in watts, in any order. Entries before midnight give the value the day starts with.</param>
    /// <param name="consumption">Recorded consumption in watts, in any order, likewise.</param>
    public static EnergyToday Build(
        DateTimeOffset now,
        TimeZoneInfo zone,
        IEnumerable<(DateTimeOffset At, double Watts)> solar,
        IEnumerable<(DateTimeOffset At, double Watts)> consumption)
    {
        var start = LocalMidnight(now, zone);
        // Intervals are counted in elapsed time from midnight, so a day with a clock change simply
        // has four intervals more or fewer.
        var count = (int)Math.Floor((now - start) / Interval) + 1;

        var solarAverages = Averages(solar, start, now, count, out var producedWh);
        var consumptionAverages = Averages(consumption, start, now, count, out _);

        var points = new List<EnergyCurvePoint>(count);
        for (var i = 0; i < count; i++)
            points.Add(new EnergyCurvePoint(start + i * Interval, Whole(solarAverages[i]), Whole(consumptionAverages[i])));

        return new EnergyToday((int)Interval.TotalMinutes, start, Math.Round(producedWh / 1000, 2), points);
    }

    // The average per interval over the time a value is known in it (null when none is: before
    // the first entry), and the energy of the whole day so far in watt-hours.
    private static double?[] Averages(
        IEnumerable<(DateTimeOffset At, double Watts)> samples, DateTimeOffset start, DateTimeOffset now, int count,
        out double totalWh)
    {
        var wattHours = new double[count];
        var known = new TimeSpan[count];

        var ordered = samples.Where(s => s.At <= now).OrderBy(s => s.At).ToList();
        for (var s = 0; s < ordered.Count; s++)
        {
            // A value stands until the next entry, or until now for the last one.
            var from = ordered[s].At < start ? start : ordered[s].At;
            var to = s + 1 < ordered.Count ? ordered[s + 1].At : now;
            if (to <= from) continue;

            for (var i = (int)Math.Floor((from - start) / Interval); i < count; i++)
            {
                var intervalStart = start + i * Interval;
                if (intervalStart >= to) break;
                var intervalEnd = intervalStart + Interval;
                var length = (to < intervalEnd ? to : intervalEnd) - (from > intervalStart ? from : intervalStart);
                wattHours[i] += ordered[s].Watts * length.TotalHours;
                known[i] += length;
            }
        }

        totalWh = wattHours.Sum();
        var averages = new double?[count];
        for (var i = 0; i < count; i++)
            averages[i] = known[i] > TimeSpan.Zero ? wattHours[i] / known[i].TotalHours : null;
        // An interval that has only just begun has no length to average over: it shows the value
        // in effect now.
        if (ordered.Count > 0 && averages[count - 1] is null)
            averages[count - 1] = ordered[^1].Watts;
        return averages;
    }

    private static int? Whole(double? watts) => watts is { } w ? (int)Math.Round(w) : null;
}
