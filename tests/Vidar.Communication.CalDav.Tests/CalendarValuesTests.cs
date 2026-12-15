using Vidar.Core.Capabilities;

namespace Vidar.Communication.CalDav.Tests;

// The four device values from a list of occurrences and a clock. The worker's zone is Vienna
// (UTC+1 in December), so "today" runs from 23:00 UTC to 23:00 UTC.
public class CalendarValuesTests
{
    private static CalendarOccurrence Timed(string title, DateTimeOffset start, DateTimeOffset end) =>
        new($"{title}#{CalendarExpander.Instant(start)}", title, start, end, false, null, null, null);

    private static CalendarOccurrence AllDay(string title, DateOnly day, int days = 1) =>
        new($"{title}#{CalendarExpander.Date(day)}", title, CalendarExpander.Midnight(day, Fixture.Vienna),
            CalendarExpander.Midnight(day.AddDays(days), Fixture.Vienna), true, day, day.AddDays(days), null);

    private static CalendarValues Derive(DateTimeOffset now, params CalendarOccurrence[] occurrences) =>
        CalendarValuesDerivation.Derive(occurrences, now, Fixture.Vienna);

    private static readonly CalendarOccurrence Meeting =
        Timed("Meeting", Fixture.Utc(2026, 12, 8, 13), Fixture.Utc(2026, 12, 8, 14));

    [Fact]
    public void Before_an_event_it_is_the_next_one()
    {
        var values = Derive(Fixture.Utc(2026, 12, 8, 12, 59), Meeting);

        Assert.False(values.EventActive);
        Assert.Equal("Meeting", values.NextEvent);
        Assert.Equal("2026-12-08T13:00:00Z", values.NextStart);
        Assert.Equal(1, values.EventsToday);
    }

    [Fact]
    public void An_event_is_running_from_its_start_until_its_end()
    {
        Assert.True(Derive(Fixture.Utc(2026, 12, 8, 13), Meeting).EventActive);
        Assert.True(Derive(Fixture.Utc(2026, 12, 8, 13, 59), Meeting).EventActive);
        Assert.False(Derive(Fixture.Utc(2026, 12, 8, 14), Meeting).EventActive);
    }

    [Fact]
    public void A_running_event_is_not_the_next_one()
    {
        var later = Timed("Dinner", Fixture.Utc(2026, 12, 8, 18), Fixture.Utc(2026, 12, 8, 20));

        var values = Derive(Fixture.Utc(2026, 12, 8, 13, 30), Meeting, later);

        Assert.True(values.EventActive);
        Assert.Equal("Dinner", values.NextEvent);
        Assert.Equal("2026-12-08T18:00:00Z", values.NextStart);
        Assert.Equal(2, values.EventsToday);
    }

    [Fact]
    public void Nothing_ahead_leaves_the_next_event_empty()
    {
        var values = Derive(Fixture.Utc(2026, 12, 8, 15), Meeting);

        Assert.False(values.EventActive);
        Assert.Equal("", values.NextEvent);
        Assert.Equal("", values.NextStart);
        // It was today all the same.
        Assert.Equal(1, values.EventsToday);
    }

    [Fact]
    public void An_empty_calendar_reports_nothing()
    {
        Assert.Equal(new CalendarValues(false, "", "", 0), Derive(Fixture.Utc(2026, 12, 8, 15)));
    }

    [Fact]
    public void An_event_more_than_fourteen_days_ahead_is_not_the_next_one_yet()
    {
        var far = Timed("Holiday", Fixture.Utc(2026, 12, 23, 9), Fixture.Utc(2026, 12, 23, 10));

        Assert.Equal("", Derive(Fixture.Utc(2026, 12, 9, 8, 59), far).NextEvent);
        Assert.Equal("Holiday", Derive(Fixture.Utc(2026, 12, 9, 9), far).NextEvent);
    }

    [Fact]
    public void An_all_day_event_counts_for_today_and_is_not_running()
    {
        var values = Derive(Fixture.Utc(2026, 12, 8, 12), AllDay("Birthday", new DateOnly(2026, 12, 8)));

        Assert.False(values.EventActive);
        Assert.Equal(1, values.EventsToday);
        Assert.Equal("", values.NextEvent);
    }

    [Fact]
    public void An_all_day_event_tomorrow_is_the_next_one_from_local_midnight()
    {
        var values = Derive(Fixture.Utc(2026, 12, 8, 12), AllDay("Birthday", new DateOnly(2026, 12, 9)));

        Assert.Equal(0, values.EventsToday);
        Assert.Equal("Birthday", values.NextEvent);
        Assert.Equal("2026-12-08T23:00:00Z", values.NextStart);
    }

    [Fact]
    public void Today_is_the_day_of_the_workers_zone()
    {
        // 23:30 UTC on the 7th is already Tuesday the 8th in Vienna.
        var lateEvening = Timed("Late", Fixture.Utc(2026, 12, 7, 22), Fixture.Utc(2026, 12, 7, 22, 30));
        var severalDays = AllDay("Trip", new DateOnly(2026, 12, 6), 3);

        var values = Derive(Fixture.Utc(2026, 12, 7, 23, 30), lateEvening, Meeting, severalDays);

        Assert.Equal(2, values.EventsToday);
    }

    [Fact]
    public void An_event_across_midnight_counts_on_both_days()
    {
        var party = Timed("Party", Fixture.Utc(2026, 12, 8, 20), Fixture.Utc(2026, 12, 9, 1));

        Assert.Equal(1, Derive(Fixture.Utc(2026, 12, 8, 12), party).EventsToday);
        Assert.Equal(1, Derive(Fixture.Utc(2026, 12, 9, 12), party).EventsToday);
        Assert.Equal(0, Derive(Fixture.Utc(2026, 12, 10, 12), party).EventsToday);
    }

    [Fact]
    public void The_values_are_looked_at_again_when_an_event_starts_or_ends_or_the_day_turns()
    {
        var occurrences = new[] { Meeting };

        Assert.Equal(Fixture.Utc(2026, 12, 8, 13),
            CalendarValuesDerivation.NextChange(occurrences, Fixture.Utc(2026, 12, 8, 9), Fixture.Vienna));
        Assert.Equal(Fixture.Utc(2026, 12, 8, 14),
            CalendarValuesDerivation.NextChange(occurrences, Fixture.Utc(2026, 12, 8, 13), Fixture.Vienna));
        // Nothing left today: local midnight, when "today" becomes another day.
        Assert.Equal(Fixture.Utc(2026, 12, 8, 23),
            CalendarValuesDerivation.NextChange(occurrences, Fixture.Utc(2026, 12, 8, 14), Fixture.Vienna));
    }

    [Fact]
    public void The_values_are_looked_at_again_when_an_event_comes_within_fourteen_days()
    {
        var far = Timed("Holiday", Fixture.Utc(2026, 12, 23, 9), Fixture.Utc(2026, 12, 23, 10));

        Assert.Equal(Fixture.Utc(2026, 12, 9, 9),
            CalendarValuesDerivation.NextChange(new[] { far }, Fixture.Utc(2026, 12, 9, 8), Fixture.Vienna));
    }

    [Fact]
    public void The_capabilities_are_read_only_and_carry_the_calendar_types()
    {
        var capabilities = CalendarValuesDerivation.Capabilities();

        Assert.Equal(new[] { "event_active", "next_event", "next_start", "events_today" }, capabilities.Select(c => c.Key));
        Assert.Equal(new[]
        {
            "calendar.event_active", "calendar.next_event", "calendar.next_start", "calendar.events_today",
        }, capabilities.Select(c => c.Type));
        Assert.Equal(new[] { UnitType.YesNo, UnitType.Text, UnitType.Text, UnitType.Number }, capabilities.Select(c => c.Unit));
        Assert.All(capabilities, c => Assert.False(c.Commandable));
        Assert.Equal("calendar", DeviceClasses.Calendar);
    }
}
