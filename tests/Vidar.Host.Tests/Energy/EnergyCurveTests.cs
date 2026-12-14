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
    public void ValuesBeforeLocalMidnight_AreNotPartOfToday()
    {
        var today = EnergyCurve.Build(Local(0, 20), Plus2,
            [(Local(23, 59, day: 14), 500), (Local(0, 1), 100)],
            None);

        Assert.Equal(100, today.Points[0].SolarW);
        Assert.Null(today.Points[1].SolarW);
    }

    [Fact]
    public void Interval_IsTheAverageOfWhatWasRecordedInIt()
    {
        var today = EnergyCurve.Build(Local(1), Plus2,
            [(Local(0, 16), 1000), (Local(0, 20), 2000), (Local(0, 29), 3000), (Local(0, 30), 500)],
            [(Local(0, 17), 400), (Local(0, 18), 422)]);

        Assert.Equal(2000, today.Points[1].SolarW);
        Assert.Equal(500, today.Points[2].SolarW);
        Assert.Equal(411, today.Points[1].ConsumptionW);
    }

    [Fact]
    public void Gap_IsNull_NotZero()
    {
        var today = EnergyCurve.Build(Local(1), Plus2,
            [(Local(0, 5), 0), (Local(0, 40), 300)],
            [(Local(0, 40), 410)]);

        Assert.Equal(0, today.Points[0].SolarW);
        Assert.Null(today.Points[0].ConsumptionW);
        Assert.Null(today.Points[1].SolarW);
        Assert.Null(today.Points[1].ConsumptionW);
        Assert.Equal(300, today.Points[2].SolarW);
        Assert.Equal(410, today.Points[2].ConsumptionW);
    }

    [Fact]
    public void Produced_IsAveragePowerTimesIntervalLength()
    {
        // Two full intervals at 4 kW and 2 kW: 1 kWh + 0.5 kWh. A gap adds nothing.
        var today = EnergyCurve.Build(Local(1), Plus2,
            [(Local(0, 5), 4000), (Local(0, 35), 2000)],
            None);

        Assert.Equal(1.5, today.ProducedKwh);
    }

    [Fact]
    public void Produced_TheRunningIntervalCountsForTheTimePassed()
    {
        // 6 kW for the six minutes since 12:00 is 0.6 kWh.
        var today = EnergyCurve.Build(Local(12, 6), Plus2, [(Local(12, 1), 6000)], None);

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
