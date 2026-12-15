using Vidar.Host.Energy;

namespace Vidar.Host.Tests.Energy;

public sealed class EnergyCurveTests
{
    // Two hours ahead of UTC all year, so the tests do not depend on the machine's zone data.
    private static readonly TimeZoneInfo Plus2 =
        TimeZoneInfo.CreateCustomTimeZone("test+2", TimeSpan.FromHours(2), "test+2", "test+2");

    private static DateTimeOffset Local(int hour, int minute = 0, int day = 15) =>
        new(2026, 6, day, hour, minute, 0, TimeSpan.FromHours(2));

    private static (DateTimeOffset, double)[] None => [];

    [Fact]
    public void Afternoon_IntervalsFromLocalMidnightUpToNow()
    {
        var today = EnergyCurve.Build(Local(14), Plus2, None, None);

        Assert.Equal(15, today.IntervalMinutes);
        Assert.Equal(Local(0), today.Start);
        // 14 hours of four intervals, plus the one that has just begun at 14:00.
        Assert.Equal(57, today.Points.Count);
        Assert.Equal(Local(0), today.Points[0].T);
        Assert.Equal(Local(0, 15), today.Points[1].T);
        Assert.Equal(Local(14), today.Points[^1].T);
    }

    [Fact]
    public void DayBoundary_IsLocalMidnight_NotUtcMidnight()
    {
        // 00:30 local on the 15th is still the 14th in UTC.
        var justAfter = EnergyCurve.Build(Local(0, 30), Plus2, None, None);
        Assert.Equal(new DateTimeOffset(2026, 6, 14, 22, 0, 0, TimeSpan.Zero), justAfter.Start);
        Assert.Equal(3, justAfter.Points.Count);

        // 23:50 local on the 14th belongs to the day before.
        var justBefore = EnergyCurve.Build(Local(23, 50, day: 14), Plus2, None, None);
        Assert.Equal(new DateTimeOffset(2026, 6, 13, 22, 0, 0, TimeSpan.Zero), justBefore.Start);
        Assert.Equal(96, justBefore.Points.Count);
    }

    [Fact]
    public void LastValueBeforeLocalMidnight_IsWhatTheDayStartsWith()
    {
        // 500 W stands from 23:59 until 00:01, then 100 W; an older entry is superseded.
        var today = EnergyCurve.Build(Local(0, 20), Plus2,
            [(Local(22, 0, day: 14), 9000), (Local(23, 59, day: 14), 500), (Local(0, 1), 100)],
            None);

        // One minute at 500 W and fourteen at 100 W.
        Assert.Equal(127, today.Points[0].SolarW);
        Assert.Equal(100, today.Points[1].SolarW);
    }

    [Fact]
    public void Interval_IsTheAverageWeightedByHowLongEachValueStood()
    {
        // 300 W for fourteen minutes, then one minute of jumping around 2 kW.
        var today = EnergyCurve.Build(Local(0, 15), Plus2,
            None,
            [(Local(0, 0), 300), (Local(0, 14), 2000), (Local(0, 14).AddSeconds(20), 2100), (Local(0, 14).AddSeconds(40), 2050)]);

        // (300 * 14 + (2000 + 2100 + 2050) / 3) / 15, not the plain average of 1612.
        Assert.Equal(417, today.Points[0].ConsumptionW);
    }

    [Fact]
    public void UnchangedValue_IsCarriedThroughIntervalsWithoutAnEntry()
    {
        // Solar reaches 0 W in the evening and is not recorded again until sunrise.
        var today = EnergyCurve.Build(Local(6), Plus2,
            [(Local(21, 30, day: 14), 0), (Local(5, 40), 300)],
            [(Local(0, 40), 410)]);

        for (var i = 0; i < 22; i++) Assert.Equal(0, today.Points[i].SolarW);
        // 05:30 to 05:45: ten minutes at 0 W, five at 300 W.
        Assert.Equal(100, today.Points[22].SolarW);
        Assert.Equal(300, today.Points[23].SolarW);
        Assert.Equal(300, today.Points[24].SolarW);
    }

    [Fact]
    public void BeforeTheFirstValue_IsNull_NotZero()
    {
        var today = EnergyCurve.Build(Local(1), Plus2, None, [(Local(0, 40), 410)]);

        Assert.Null(today.Points[0].ConsumptionW);
        Assert.Null(today.Points[1].ConsumptionW);
        // Known for the last five minutes of the interval: their average, not diluted by the rest.
        Assert.Equal(410, today.Points[2].ConsumptionW);
        Assert.Equal(410, today.Points[4].ConsumptionW);
        Assert.All(today.Points, p => Assert.Null(p.SolarW));
    }

    [Fact]
    public void IntervalThatHasJustBegun_ShowsTheValueInEffect()
    {
        // At 00:15 sharp the second interval has no length yet.
        var reportedNow = EnergyCurve.Build(Local(0, 15), Plus2, [(Local(0, 15), 800)], None);
        Assert.Null(reportedNow.Points[0].SolarW);
        Assert.Equal(800, reportedNow.Points[1].SolarW);

        var reportedEarlier = EnergyCurve.Build(Local(0, 15), Plus2, [(Local(0, 5), 800)], None);
        Assert.Equal(800, reportedEarlier.Points[0].SolarW);
        Assert.Equal(800, reportedEarlier.Points[1].SolarW);
    }

    [Fact]
    public void Produced_IsPowerTimesTheTimeItStood()
    {
        // 4 kW from 00:05 to 00:35 is 2 kWh, then 2 kW until 01:00 is 0.83 kWh. Before the first
        // value nothing is known and nothing is added.
        var today = EnergyCurve.Build(Local(1), Plus2,
            [(Local(0, 5), 4000), (Local(0, 35), 2000)],
            None);

        Assert.Equal(2.83, today.ProducedKwh);
    }

    [Fact]
    public void Produced_CountsFromMidnight_ForAValueRecordedBeforeIt()
    {
        // 6 kW since yesterday evening: the six minutes of today are 0.6 kWh.
        var today = EnergyCurve.Build(Local(0, 6), Plus2, [(Local(23, 0, day: 14), 6000)], None);

        Assert.Equal(0.6, today.ProducedKwh);
    }

    [Fact]
    public void ValuesAfterNow_AreIgnored()
    {
        var today = EnergyCurve.Build(Local(0, 10), Plus2, [(Local(3), 6000)], None);

        Assert.Single(today.Points);
        Assert.Null(today.Points[0].SolarW);
    }

    [Fact]
    public void ClockChange_TheDayStillStartsAtLocalMidnight()
    {
        TimeZoneInfo vienna;
        try { vienna = TimeZoneInfo.FindSystemTimeZoneById("Europe/Vienna"); }
        catch (TimeZoneNotFoundException) { return; } // no zone data on this machine

        // 29 March 2026: the clocks go from 02:00 to 03:00. Noon is 10:00 UTC, midnight was 23:00 UTC.
        var noon = new DateTimeOffset(2026, 3, 29, 10, 0, 0, TimeSpan.Zero);
        var today = EnergyCurve.Build(noon, vienna, None, None);

        Assert.Equal(new DateTimeOffset(2026, 3, 28, 23, 0, 0, TimeSpan.Zero), today.Start);
        // Eleven hours have passed since midnight, not twelve.
        Assert.Equal(45, today.Points.Count);
    }
}
