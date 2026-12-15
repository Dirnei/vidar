using Vidar.Core.Capabilities;

namespace Vidar.Communication.CalDav;

/// <summary>A calendar device's four values. The next-event values are empty when nothing is ahead.</summary>
public sealed record CalendarValues(bool EventActive, string NextEvent, string NextStart, int EventsToday);

// What a calendar device reports, from its occurrences and a clock. An all-day event counts for
// the day but is never "running": the value is meant for "is someone in a meeting", not for
// "is it somebody's birthday".
public static class CalendarValuesDerivation
{
    /// <summary>How far ahead the next event is looked for.</summary>
    public static readonly TimeSpan NextEventHorizon = TimeSpan.FromDays(14);

    public const string EventActiveKey = "event_active";
    public const string NextEventKey = "next_event";
    public const string NextStartKey = "next_start";
    public const string EventsTodayKey = "events_today";

    // `new List<T> { ... }` on purpose: never a collection expression in a cluster message.
    public static List<CapabilityDescriptor> Capabilities() => new List<CapabilityDescriptor>
    {
        new() { Key = EventActiveKey, Label = "Event running", Unit = UnitType.YesNo, Type = CapabilityTypes.CalendarEventActive },
        new() { Key = NextEventKey, Label = "Next event", Unit = UnitType.Text, Type = CapabilityTypes.CalendarNextEvent },
        new() { Key = NextStartKey, Label = "Next event starts", Unit = UnitType.Text, Type = CapabilityTypes.CalendarNextStart },
        new() { Key = EventsTodayKey, Label = "Events today", Unit = UnitType.Number, Type = CapabilityTypes.CalendarEventsToday },
    };

    public static CalendarValues Derive(IReadOnlyList<CalendarOccurrence> occurrences, DateTimeOffset now, TimeZoneInfo local)
    {
        var (dayStart, dayEnd) = Today(now, local);
        var active = occurrences.Any(o => !o.AllDay && o.Start <= now && now < o.End);
        var today = occurrences.Count(o => o.Overlaps(dayStart, dayEnd));
        var next = occurrences
            .Where(o => o.Start > now && o.Start <= now + NextEventHorizon)
            .MinBy(o => o.Start);
        return new CalendarValues(active, next?.Title ?? "",
            next is null ? "" : CalendarExpander.Instant(next.Start), today);
    }

    /// <summary>
    /// The next instant after <paramref name="now"/> at which <see cref="Derive"/> can answer
    /// differently: an event starts, ends or comes within the horizon, or the day turns.
    /// </summary>
    public static DateTimeOffset NextChange(IReadOnlyList<CalendarOccurrence> occurrences, DateTimeOffset now, TimeZoneInfo local)
    {
        var next = Today(now, local).End;
        foreach (var o in occurrences)
            foreach (var at in new[] { o.Start, o.End, o.Start - NextEventHorizon })
                if (at > now && at < next) next = at;
        return next;
    }

    /// <summary>The worker's current day as instants: [start, end).</summary>
    public static (DateTimeOffset Start, DateTimeOffset End) Today(DateTimeOffset now, TimeZoneInfo local)
    {
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, local).DateTime);
        return (CalendarExpander.Midnight(date, local), CalendarExpander.Midnight(date.AddDays(1), local));
    }
}
