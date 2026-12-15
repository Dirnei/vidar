namespace Vidar.Communication.CalDav.Tests;

// iCalendar text in, occurrences of a range out. The worker's zone is Vienna (UTC+1 in December).
public class CalendarExpanderTests
{
    private static readonly DateTimeOffset MondayThe7th = Fixture.Utc(2026, 12, 6, 23);

    private static IReadOnlyList<CalendarOccurrence> Expand(string fixture, DateTimeOffset from, int days) =>
        CalendarExpander.Expand(new[] { Fixture.Event(fixture) }, from, from.AddDays(days), Fixture.Vienna).Occurrences;

    [Fact]
    public void A_single_event_is_one_occurrence_with_its_place()
    {
        var occurrence = Assert.Single(Expand("single.ics", MondayThe7th, 7));

        Assert.Equal("dentist-1#2026-12-08T09:00:00Z", occurrence.Id);
        Assert.Equal("Dentist", occurrence.Title);
        Assert.Equal(Fixture.Utc(2026, 12, 8, 9), occurrence.Start);
        Assert.Equal(Fixture.Utc(2026, 12, 8, 10), occurrence.End);
        Assert.False(occurrence.AllDay);
        Assert.Equal("Hauptplatz 3", occurrence.Location);
    }

    [Fact]
    public void A_single_event_outside_the_range_is_left_out()
    {
        Assert.Empty(Expand("single.ics", Fixture.Utc(2026, 12, 8, 23), 7));
        Assert.Empty(Expand("single.ics", Fixture.Utc(2026, 12, 1), 7));
        // An event that ends exactly where the range begins does not touch it.
        Assert.Empty(Expand("single.ics", Fixture.Utc(2026, 12, 8, 10), 1));
        // One that is under way when the range begins does.
        Assert.Single(Expand("single.ics", Fixture.Utc(2026, 12, 8, 9, 30), 1));
    }

    [Fact]
    public void A_weekly_event_appears_once_in_seven_days()
    {
        var occurrence = Assert.Single(Expand("weekly.ics", MondayThe7th, 7));

        // 09:00 in Vienna.
        Assert.Equal(Fixture.Utc(2026, 12, 7, 8), occurrence.Start);
        Assert.Equal(Fixture.Utc(2026, 12, 7, 9), occurrence.End);
        Assert.Equal("weekly-1#2026-12-07T08:00:00Z", occurrence.Id);
        Assert.Null(occurrence.Location);
    }

    [Fact]
    public void A_weekly_event_appears_once_per_week_in_the_window()
    {
        var occurrences = Expand("weekly.ics", MondayThe7th, 31);

        Assert.Equal(new[] { 7, 14, 21, 28, 4 }, occurrences.Select(o => o.Start.Day));
        Assert.Equal(5, occurrences.Select(o => o.Id).Distinct().Count());
    }

    [Fact]
    public void A_weekly_event_follows_its_zone_into_summer_time()
    {
        // 09:00 in Vienna is 07:00 UTC once summer time has begun.
        var occurrence = Assert.Single(Expand("weekly.ics", Fixture.Utc(2027, 4, 4, 22), 7));

        Assert.Equal(Fixture.Utc(2027, 4, 5, 7), occurrence.Start);
    }

    [Fact]
    public void A_moved_occurrence_shows_at_its_new_time_only()
    {
        var occurrences = Expand("weekly-moved.ics", Fixture.Utc(2026, 12, 13, 23), 7);

        var moved = Assert.Single(occurrences);
        // Tuesday 14:00 in Vienna instead of Monday 09:00.
        Assert.Equal(Fixture.Utc(2026, 12, 15, 13), moved.Start);
        Assert.Equal(Fixture.Utc(2026, 12, 15, 14), moved.End);
        Assert.Equal("Team sync (moved)", moved.Title);
        Assert.Equal("Room 2", moved.Location);
        // It keeps the identity of the occurrence it replaces.
        Assert.Equal("weekly-1#2026-12-14T08:00:00Z", moved.Id);
    }

    [Fact]
    public void A_moved_occurrence_leaves_the_others_where_they_are()
    {
        var occurrences = Expand("weekly-moved.ics", MondayThe7th, 21);

        Assert.Equal(new[] { Fixture.Utc(2026, 12, 7, 8), Fixture.Utc(2026, 12, 15, 13), Fixture.Utc(2026, 12, 21, 8) },
            occurrences.Select(o => o.Start));
    }

    [Theory]
    [InlineData("weekly-exdate.ics")]
    [InlineData("weekly-cancelled.ics")]
    public void A_cancelled_occurrence_is_not_there(string fixture)
    {
        Assert.Empty(Expand(fixture, Fixture.Utc(2026, 12, 13, 23), 7));

        Assert.Equal(new[] { 7, 21 }, Expand(fixture, MondayThe7th, 21).Select(o => o.Start.Day));
    }

    [Fact]
    public void An_all_day_series_is_dates_with_an_exclusive_end()
    {
        var occurrences = Expand("allday-series.ics", MondayThe7th, 14);

        Assert.Equal(2, occurrences.Count);
        var first = occurrences[0];
        Assert.True(first.AllDay);
        Assert.Equal(new DateOnly(2026, 12, 8), first.StartDate);
        Assert.Equal(new DateOnly(2026, 12, 9), first.EndDate);
        Assert.Equal("bins-1#2026-12-08", first.Id);
        Assert.Equal("Bins out", first.Title);
        // Compared and ordered as the day in the worker's zone.
        Assert.Equal(Fixture.Utc(2026, 12, 7, 23), first.Start);
        Assert.Equal(Fixture.Utc(2026, 12, 8, 23), first.End);
        Assert.Equal(new DateOnly(2026, 12, 15), occurrences[1].StartDate);
    }

    [Fact]
    public void An_all_day_event_belongs_to_its_day_in_the_workers_zone()
    {
        // Tuesday the 8th in Vienna is 23:00 UTC on the 7th to 23:00 UTC on the 8th.
        Assert.Single(Expand("allday-series.ics", Fixture.Utc(2026, 12, 7, 23), 1));
        Assert.Empty(Expand("allday-series.ics", Fixture.Utc(2026, 12, 8, 23), 1));
        Assert.Empty(Expand("allday-series.ics", Fixture.Utc(2026, 12, 6, 23), 1));
    }

    [Fact]
    public void An_event_in_another_zone_becomes_the_same_instant()
    {
        var occurrence = Assert.Single(Expand("tzid.ics", MondayThe7th, 7));

        // 18:00 in New York (UTC-5 in December).
        Assert.Equal(Fixture.Utc(2026, 12, 9, 23), occurrence.Start);
        Assert.Equal(Fixture.Utc(2026, 12, 10, 0), occurrence.End);
        Assert.Equal("call-1#2026-12-09T23:00:00Z", occurrence.Id);
        Assert.False(occurrence.AllDay);
    }

    [Fact]
    public void A_time_without_a_zone_is_the_workers_wall_clock()
    {
        var occurrence = Assert.Single(Expand("floating.ics", MondayThe7th, 7));

        Assert.Equal(Fixture.Utc(2026, 12, 8, 11), occurrence.Start);
        Assert.Equal(Fixture.Utc(2026, 12, 8, 12), occurrence.End);
    }

    [Fact]
    public void Occurrences_of_several_resources_are_ordered_all_day_first()
    {
        var expansion = CalendarExpander.Expand(
            new[] { Fixture.Event("single.ics"), Fixture.Event("allday-series.ics"), Fixture.Event("weekly.ics") },
            MondayThe7th, MondayThe7th.AddDays(7), Fixture.Vienna);

        Assert.Equal(new[] { "Team sync", "Bins out", "Dentist" }, expansion.Occurrences.Select(o => o.Title));
        Assert.Equal(0, expansion.Unreadable);
    }

    [Fact]
    public void A_broken_resource_is_counted_and_does_not_hide_the_rest()
    {
        var broken = Fixture.Event("single.ics").Replace("DTSTART:20261208T090000Z", "DTSTART;TZID=Nowhere/Atlantis:20261208T090000");

        var expansion = CalendarExpander.Expand(new[] { broken, "this is no calendar", Fixture.Event("weekly.ics") },
            MondayThe7th, MondayThe7th.AddDays(7), Fixture.Vienna);

        Assert.Equal("Team sync", Assert.Single(expansion.Occurrences).Title);
        Assert.Equal(2, expansion.Unreadable);
    }
}
