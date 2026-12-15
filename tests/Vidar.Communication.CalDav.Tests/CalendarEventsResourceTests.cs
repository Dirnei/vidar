using System.Text.Json;

namespace Vidar.Communication.CalDav.Tests;

public class CalendarEventsResourceTests
{
    [Fact]
    public void The_range_is_read_from_the_path()
    {
        var range = CalendarEventsResource.ParseRange("events/2026-12-07T23:00:00.000Z/2026-12-10T23:00:00.000Z");

        Assert.True(range.IsValid);
        Assert.Equal(Fixture.Utc(2026, 12, 7, 23), range.From);
        Assert.Equal(Fixture.Utc(2026, 12, 10, 23), range.To);
    }

    [Theory]
    [InlineData("events/2026-12-08T00:00:00+01:00/2026-12-09T00:00:00+01:00")]
    [InlineData("/events/2026-12-07T23:00:00Z/2026-12-08T23:00:00Z/")]
    [InlineData("events/2026-12-07T23%3A00%3A00Z/2026-12-08T23%3A00%3A00Z")]
    public void Offsets_slashes_and_escapes_are_understood(string path)
    {
        var range = CalendarEventsResource.ParseRange(path);

        Assert.True(range.IsValid);
        Assert.Equal(Fixture.Utc(2026, 12, 7, 23), range.From);
        Assert.Equal(Fixture.Utc(2026, 12, 8, 23), range.To);
    }

    [Fact]
    public void Exactly_31_days_are_allowed_and_more_are_refused()
    {
        Assert.True(CalendarEventsResource.ParseRange("events/2026-12-01T00:00:00Z/2027-01-01T00:00:00Z").IsValid);

        var tooLong = CalendarEventsResource.ParseRange("events/2026-12-01T00:00:00Z/2027-01-01T00:00:01Z");
        Assert.Equal(400, tooLong.Status);
        Assert.Contains("31 days", tooLong.Error);
    }

    [Theory]
    [InlineData("events", 400)]
    [InlineData("events/2026-12-08T00:00:00Z", 400)]
    [InlineData("events/yesterday/tomorrow", 400)]
    [InlineData("events/2026-12-08T00:00:00Z/2026-12-08T00:00:00Z", 400)]
    [InlineData("events/2026-12-09T00:00:00Z/2026-12-08T00:00:00Z", 400)]
    [InlineData("events/a/b/c", 400)]
    [InlineData("tasks/2026-12-08T00:00:00Z/2026-12-09T00:00:00Z", 404)]
    [InlineData("", 404)]
    public void Anything_else_is_refused(string path, int status)
    {
        var range = CalendarEventsResource.ParseRange(path);

        Assert.False(range.IsValid);
        Assert.Equal(status, range.Status);
        Assert.False(string.IsNullOrEmpty(range.Error));
    }

    [Fact]
    public void Timed_events_are_instants_and_all_day_events_dates()
    {
        var json = CalendarEventsResource.ToJson(new[]
        {
            new CalendarOccurrence("weekly-1#2026-12-08T09:00:00Z", "Team sync", Fixture.Utc(2026, 12, 8, 8),
                Fixture.Utc(2026, 12, 8, 11), false, null, null, "Room 2"),
            new CalendarOccurrence("bday#2026-12-09", "Geburtstag Jörg", Fixture.Utc(2026, 12, 8, 23),
                Fixture.Utc(2026, 12, 9, 23), true, new DateOnly(2026, 12, 9), new DateOnly(2026, 12, 10), null),
        });

        using var doc = JsonDocument.Parse(json);
        var events = doc.RootElement.EnumerateArray().ToList();
        Assert.Equal(2, events.Count);

        var timed = events[0];
        Assert.Equal("weekly-1#2026-12-08T09:00:00Z", timed.GetProperty("id").GetString());
        Assert.Equal("Team sync", timed.GetProperty("title").GetString());
        Assert.Equal("2026-12-08T08:00:00Z", timed.GetProperty("start").GetString());
        Assert.Equal("2026-12-08T11:00:00Z", timed.GetProperty("end").GetString());
        Assert.False(timed.GetProperty("allDay").GetBoolean());
        Assert.Equal("Room 2", timed.GetProperty("location").GetString());
        Assert.Equal(new[] { "id", "title", "start", "end", "allDay", "location" },
            timed.EnumerateObject().Select(p => p.Name));

        var allDay = events[1];
        Assert.Equal("Geburtstag Jörg", allDay.GetProperty("title").GetString());
        Assert.Equal("2026-12-09", allDay.GetProperty("start").GetString());
        Assert.Equal("2026-12-10", allDay.GetProperty("end").GetString());
        Assert.True(allDay.GetProperty("allDay").GetBoolean());
        Assert.False(allDay.TryGetProperty("location", out _));
    }

    [Fact]
    public void No_events_are_an_empty_list()
    {
        Assert.Equal("[]", CalendarEventsResource.ToJson(Array.Empty<CalendarOccurrence>()));
    }
}
