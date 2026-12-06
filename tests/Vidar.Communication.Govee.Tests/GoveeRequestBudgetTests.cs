namespace Vidar.Communication.Govee.Tests;

public sealed class FakeClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(TimeSpan by) => Now += by;
}

public class GoveeRequestBudgetTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static void Count(GoveeRequestBudget budget, int requests)
    {
        for (var i = 0; i < requests; i++) budget.CountCommand();
    }

    [Fact]
    public void Counts_background_and_command_requests()
    {
        var budget = new GoveeRequestBudget(new FakeClock(Noon));

        Assert.True(budget.TryCountBackground());
        budget.CountCommand();

        Assert.Equal(2, budget.Count);
        Assert.False(budget.BackgroundStopped);
    }

    [Fact]
    public void Background_requests_stop_at_the_threshold_and_commands_continue()
    {
        var budget = new GoveeRequestBudget(new FakeClock(Noon));
        Count(budget, GoveeRequestBudget.BackgroundStopAt - 1);

        Assert.True(budget.TryCountBackground());
        Assert.True(budget.BackgroundStopped);
        Assert.False(budget.TryCountBackground());
        Assert.Equal(GoveeRequestBudget.BackgroundStopAt, budget.Count);

        budget.CountCommand();
        Assert.Equal(GoveeRequestBudget.BackgroundStopAt + 1, budget.Count);
    }

    [Fact]
    public void A_new_utc_day_starts_from_zero()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 6, 23, 59, 0, TimeSpan.Zero));
        var budget = new GoveeRequestBudget(clock);
        Count(budget, GoveeRequestBudget.BackgroundStopAt);
        Assert.True(budget.BackgroundStopped);

        clock.Advance(TimeSpan.FromMinutes(2));

        Assert.False(budget.BackgroundStopped);
        Assert.Equal(0, budget.Count);
        Assert.True(budget.TryCountBackground());
    }

    [Fact]
    public void The_day_is_utc_whatever_the_offset_of_the_clock()
    {
        // 00:30 at +02:00 is still the day before in UTC.
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 7, 0, 30, 0, TimeSpan.FromHours(2)));
        var budget = new GoveeRequestBudget(clock);
        Count(budget, GoveeRequestBudget.SaveEvery);

        Assert.Equal($"2026-12-06:{GoveeRequestBudget.SaveEvery}", budget.TakeUnsaved());
    }

    [Fact]
    public void Too_many_requests_stops_background_requests_for_the_rest_of_the_day()
    {
        var clock = new FakeClock(Noon);
        var budget = new GoveeRequestBudget(clock);
        budget.CountCommand();

        budget.MarkLimitReached();

        Assert.True(budget.BackgroundStopped);
        Assert.False(budget.TryCountBackground());

        clock.Advance(TimeSpan.FromHours(12));
        Assert.False(budget.BackgroundStopped);
    }

    [Fact]
    public void Is_stored_only_after_growing_by_the_save_step()
    {
        var budget = new GoveeRequestBudget(new FakeClock(Noon));

        Count(budget, GoveeRequestBudget.SaveEvery - 1);
        Assert.Null(budget.TakeUnsaved());

        budget.CountCommand();
        Assert.Equal($"2026-12-06:{GoveeRequestBudget.SaveEvery}", budget.TakeUnsaved());
        Assert.Null(budget.TakeUnsaved());

        Count(budget, GoveeRequestBudget.SaveEvery);
        Assert.Equal($"2026-12-06:{GoveeRequestBudget.SaveEvery * 2}", budget.TakeUnsaved());
    }

    [Fact]
    public void Is_stored_on_the_first_request_of_a_new_day()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 6, 23, 59, 0, TimeSpan.Zero));
        var budget = new GoveeRequestBudget(clock);
        Count(budget, 40);
        Assert.Equal("2026-12-06:40", budget.TakeUnsaved());

        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Null(budget.TakeUnsaved());

        budget.CountCommand();
        Assert.Equal("2026-12-07:1", budget.TakeUnsaved());
    }

    [Fact]
    public void A_restart_continues_from_the_stored_count_of_today()
    {
        var budget = new GoveeRequestBudget(new FakeClock(Noon));

        budget.Restore("2026-12-06:7990");

        Assert.Equal(7990, budget.Count);
        Assert.Null(budget.TakeUnsaved());
        Count(budget, 10);
        Assert.True(budget.BackgroundStopped);
    }

    [Fact]
    public void A_stored_count_of_another_day_is_ignored()
    {
        var budget = new GoveeRequestBudget(new FakeClock(Noon));

        budget.Restore("2026-12-05:9000");

        Assert.Equal(0, budget.Count);
        Assert.False(budget.BackgroundStopped);
    }

    [Fact]
    public void Restoring_never_lowers_the_count()
    {
        // The host answers a save with the stored settings; by then more may have been counted.
        var budget = new GoveeRequestBudget(new FakeClock(Noon));
        Count(budget, 60);

        budget.Restore("2026-12-06:25");

        Assert.Equal(60, budget.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nonsense")]
    [InlineData("2026-12-06")]
    [InlineData("2026-12-06:many")]
    [InlineData("06.12.2026:5")]
    public void An_unreadable_stored_value_is_ignored(string? stored)
    {
        var budget = new GoveeRequestBudget(new FakeClock(Noon));

        budget.Restore(stored);

        Assert.Equal(0, budget.Count);
    }
}
