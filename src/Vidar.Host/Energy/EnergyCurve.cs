namespace Vidar.Host.Energy;

public sealed record EnergyCurvePoint(DateTimeOffset T, int? SolarW, int? ConsumptionW);

public sealed record EnergyToday(
    int IntervalMinutes,
    DateTimeOffset Start,
    double ProducedKwh,
    IReadOnlyList<EnergyCurvePoint> Points);

/// <summary>
/// Today's curve from recorded values: the local day cut into fixed intervals, each with the
/// average of whatever was recorded in it, and the energy produced since midnight.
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

    /// <param name="solar">Recorded solar production in watts, in any order.</param>
    /// <param name="consumption">Recorded consumption in watts, in any order.</param>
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

        var solarAverages = Averages(solar, start, count);
        var consumptionAverages = Averages(consumption, start, count);

        var points = new List<EnergyCurvePoint>(count);
        var producedWh = 0.0;
        for (var i = 0; i < count; i++)
        {
            var intervalStart = start + i * Interval;
            points.Add(new EnergyCurvePoint(intervalStart, Whole(solarAverages[i]), Whole(consumptionAverages[i])));

            // The interval still running counts for the time that has passed of it.
            var end = intervalStart + Interval;
            var length = (end < now ? end : now) - intervalStart;
            producedWh += (solarAverages[i] ?? 0) * length.TotalHours;
        }

        return new EnergyToday((int)Interval.TotalMinutes, start, Math.Round(producedWh / 1000, 2), points);
    }

    private static double?[] Averages(IEnumerable<(DateTimeOffset At, double Watts)> samples, DateTimeOffset start, int count)
    {
        var sums = new double[count];
        var counts = new int[count];
        foreach (var (at, watts) in samples)
        {
            if (at < start) continue;
            var index = (int)Math.Floor((at - start) / Interval);
            if (index >= count) continue;
            sums[index] += watts;
            counts[index]++;
        }

        var averages = new double?[count];
        for (var i = 0; i < count; i++)
            averages[i] = counts[i] == 0 ? null : sums[i] / counts[i];
        return averages;
    }

    private static int? Whole(double? watts) => watts is { } w ? (int)Math.Round(w) : null;
}
