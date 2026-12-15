using System.Globalization;
using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Calendar = Ical.Net.Calendar;

namespace Vidar.Communication.CalDav;

/// <summary>The occurrences in a range, ordered by start, and how many resources could not be read.</summary>
public sealed record CalendarExpansion(IReadOnlyList<CalendarOccurrence> Occurrences, int Unreadable);

// Turns the iCalendar text of a calendar's resources into the occurrences that touch a range.
// Recurrence (rules, moved and removed occurrences, time zones) is Ical.Net's work; here its
// answer is brought into the two shapes Vidar knows: instants, and dates for all-day events.
public static class CalendarExpander
{
    // Ical.Net is asked for a day more on both sides, and the exact cut is made here: an all-day
    // event has no zone, and where its day begins depends on the worker's.
    private static readonly TimeSpan Margin = TimeSpan.FromDays(1);

    /// <param name="resources">One iCalendar text per resource; a recurring event and its
    /// changed occurrences share one.</param>
    /// <param name="local">The worker's zone: where an all-day event's day begins, and the zone
    /// of a time that names none.</param>
    public static CalendarExpansion Expand(IEnumerable<string> resources, DateTimeOffset from, DateTimeOffset to,
        TimeZoneInfo local)
    {
        var start = new CalDateTime((from - Margin).UtcDateTime, CalDateTime.UtcTzId);
        var end = new CalDateTime((to + Margin).UtcDateTime, CalDateTime.UtcTzId);

        var found = new List<CalendarOccurrence>();
        var unreadable = 0;
        foreach (var text in resources)
        {
            try
            {
                if (Calendar.Load(text) is not { } calendar) continue;
                foreach (var occurrence in calendar.GetOccurrences<CalendarEvent>(start).TakeWhileBefore(end))
                {
                    if (occurrence.Source is not CalendarEvent source) continue;
                    // A cancelled event, or a single occurrence cancelled by a changed copy of it.
                    if (string.Equals(source.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase)) continue;
                    var mapped = Map(source, occurrence.Period, local);
                    if (mapped.Overlaps(from, to)) found.Add(mapped);
                }
            }
            // One resource a server sends broken (or a zone nobody knows) must not hide the rest.
            catch (Exception)
            {
                unreadable++;
            }
        }

        var ordered = found
            .OrderBy(o => o.Start).ThenByDescending(o => o.AllDay).ThenBy(o => o.Title, StringComparer.Ordinal)
            .ToList();
        return new CalendarExpansion(ordered, unreadable);
    }

    private static CalendarOccurrence Map(CalendarEvent source, Period period, TimeZoneInfo local)
    {
        var start = period.StartTime;
        var end = period.EffectiveEndTime ?? start;
        var title = source.Summary?.Trim() ?? "";
        var location = string.IsNullOrWhiteSpace(source.Location) ? null : source.Location.Trim();
        // A moved occurrence keeps the identity of the one it replaces.
        var key = source.RecurrenceIdentifier?.StartTime ?? start;
        var id = $"{source.Uid}#{(key.HasTime ? Instant(ToInstant(key, local)) : Date(key.Date))}";
        var description = string.IsNullOrWhiteSpace(source.Description) ? null : source.Description.Trim();
        var recurring = source.RecurrenceIdentifier is not null
            || source.RecurrenceRule is not null;

        if (!start.HasTime)
        {
            var first = start.Date;
            var last = end.Date > first ? end.Date : first.AddDays(1);
            return new CalendarOccurrence(id, title, Midnight(first, local), Midnight(last, local), true, first, last, location,
                description, recurring);
        }

        var startsAt = ToInstant(start, local);
        var endsAt = ToInstant(end, local);
        return new CalendarOccurrence(id, title, startsAt, endsAt < startsAt ? startsAt : endsAt, false, null, null, location,
            description, recurring);
    }

    // A time without a zone ("floating") means that wall-clock time wherever the reader is.
    private static DateTimeOffset ToInstant(CalDateTime time, TimeZoneInfo local) =>
        time.IsFloating
            ? FromLocal(time.Value, local)
            : new DateTimeOffset(DateTime.SpecifyKind(time.AsUtc, DateTimeKind.Utc));

    /// <summary>The instant a date begins in <paramref name="local"/>.</summary>
    public static DateTimeOffset Midnight(DateOnly date, TimeZoneInfo local) =>
        FromLocal(date.ToDateTime(TimeOnly.MinValue), local);

    private static DateTimeOffset FromLocal(DateTime wallClock, TimeZoneInfo local)
    {
        var unspecified = DateTime.SpecifyKind(wallClock, DateTimeKind.Unspecified);
        // A wall-clock time skipped by a change to summer time does not exist; the hour after does.
        while (local.IsInvalidTime(unspecified)) unspecified = unspecified.AddMinutes(30);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(unspecified, local));
    }

    public static string Instant(DateTimeOffset instant) =>
        instant.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
