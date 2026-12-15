using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Vidar.Communication.CalDav;

/// <summary>A resource path read as a range, or the HTTP status and reason why it is none.</summary>
public sealed record EventsRange(int Status, string? Error, DateTimeOffset From, DateTimeOffset To)
{
    public bool IsValid => Status == 200;
}

// The "events" resource of a calendar device: the events that touch a range.
//
// The range is part of the path, events/<from>/<to>, both ISO 8601 instants: the host relays a
// resource's path to the integration but not the request's query string.
public static class CalendarEventsResource
{
    public const string Name = "events";
    public const int MaxDays = 31;

    public static EventsRange ParseRange(string path)
    {
        var segments = path.Trim('/').Split('/');
        if (segments[0] != Name) return Invalid(404, "A calendar has no such resource");
        if (segments.Length != 3)
            return Invalid(400, "The range is part of the address: events/<from>/<to>, both as ISO 8601 instants");
        if (!TryParseInstant(segments[1], out var from) || !TryParseInstant(segments[2], out var to))
            return Invalid(400, "from and to must be ISO 8601 instants, for example 2026-12-08T00:00:00Z");
        if (to <= from) return Invalid(400, "to must be after from");
        if (to - from > TimeSpan.FromDays(MaxDays))
            return Invalid(400, $"A range of more than {MaxDays} days cannot be read");
        return new EventsRange(200, null, from, to);
    }

    private static EventsRange Invalid(int status, string error) => new(status, error, default, default);

    /// <summary>
    /// The UID of the event a path segment names. An event's id (<c>uid#occurrence</c>) may hold
    /// any character, so it travels as base64url; null when the segment is none.
    /// </summary>
    public static string? UidOfSegment(string segment)
    {
        try
        {
            var padded = segment.Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
            var id = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
            var cut = id.LastIndexOf('#');
            var uid = cut < 0 ? id : id[..cut];
            return uid.Length > 0 ? uid : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // A date without a time is taken as that date's midnight UTC, a time without a zone as UTC.
    private static bool TryParseInstant(string text, out DateTimeOffset instant) =>
        DateTimeOffset.TryParse(Uri.UnescapeDataString(text), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out instant);

    /// <summary>
    /// The list as the frontend reads it. A timed event's start and end are UTC instants; an
    /// all-day event's are dates, the end exclusive. A place is only there when the event has one.
    /// </summary>
    public static string ToJson(IEnumerable<CalendarOccurrence> occurrences)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartArray();
            foreach (var o in occurrences)
            {
                json.WriteStartObject();
                json.WriteString("id", o.Id);
                json.WriteString("title", o.Title);
                json.WriteString("start", o.AllDay ? CalendarExpander.Date(o.StartDate!.Value) : CalendarExpander.Instant(o.Start));
                json.WriteString("end", o.AllDay ? CalendarExpander.Date(o.EndDate!.Value) : CalendarExpander.Instant(o.End));
                json.WriteBoolean("allDay", o.AllDay);
                if (o.Location is not null) json.WriteString("location", o.Location);
                if (o.Description is not null) json.WriteString("description", o.Description);
                if (o.Recurring) json.WriteBoolean("recurring", true);
                json.WriteEndObject();
            }
            json.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
