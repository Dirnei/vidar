using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Vidar.Communication.CalDav;

/// <summary>
/// What a user enters for an event. A timed event is the instants <paramref name="Start"/> to
/// <paramref name="End"/>; an all-day event is the dates <paramref name="StartDate"/> to
/// <paramref name="EndDate"/>, the end exclusive.
/// </summary>
public sealed record CalendarEventInput(
    string Title,
    bool AllDay,
    DateTimeOffset Start,
    DateTimeOffset End,
    DateOnly? StartDate,
    DateOnly? EndDate,
    string? Location,
    string? Description)
{
    /// <summary>Reads the body of a create or change request; null with the reason when it is not usable.</summary>
    public static CalendarEventInput? Parse(byte[]? body, out string error)
    {
        error = "";
        JsonElement json;
        try
        {
            using var doc = JsonDocument.Parse(body ?? Array.Empty<byte>());
            json = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            error = "The event is not valid JSON";
            return null;
        }
        if (json.ValueKind != JsonValueKind.Object)
        {
            error = "The event is not valid JSON";
            return null;
        }

        var title = Text(json, "title");
        if (title is null)
        {
            error = "The event needs a title";
            return null;
        }
        var allDay = json.TryGetProperty("allDay", out var flag) && flag.ValueKind == JsonValueKind.True;
        var start = Text(json, "start");
        var end = Text(json, "end");

        if (allDay)
        {
            if (!TryDate(start, out var first) || !TryDate(end, out var last))
            {
                error = "An all-day event needs start and end as dates, for example 2026-12-24";
                return null;
            }
            if (last <= first)
            {
                error = "The end of an all-day event is the day after its last day";
                return null;
            }
            return new CalendarEventInput(title, true, default, default, first, last, Text(json, "location"), Text(json, "description"));
        }

        if (!TryInstant(start, out var from) || !TryInstant(end, out var to))
        {
            error = "The event needs start and end as ISO 8601 instants, for example 2026-12-24T17:00:00Z";
            return null;
        }
        if (to < from)
        {
            error = "The event ends before it starts";
            return null;
        }
        return new CalendarEventInput(title, false, from, to, null, null, Text(json, "location"), Text(json, "description"));
    }

    private static string? Text(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString()!.Trim() is { Length: > 0 } text
            ? text
            : null;

    private static bool TryDate(string? text, out DateOnly date) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static bool TryInstant(string? text, out DateTimeOffset instant) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out instant);
}

// Writes events as iCalendar text (RFC 5545). A new event is a resource of its own. A changed
// event keeps everything of its resource that is not one of the entered fields (reminders,
// attendees, a provider's own properties): only those lines are replaced. Timed events are
// written as UTC instants, all-day events as dates.
public static class CalendarEventWriter
{
    private const string ProductId = "-//Vidar//CalDAV//EN";

    // The properties an edit replaces. DURATION goes too: the end is always written as DTEND.
    private static readonly string[] Replaced =
        ["SUMMARY", "DTSTART", "DTEND", "DURATION", "LOCATION", "DESCRIPTION", "DTSTAMP", "LAST-MODIFIED"];

    public static string NewUid() => $"{Guid.NewGuid():D}@vidar";

    public static string Create(string uid, CalendarEventInput input, DateTimeOffset now)
    {
        var lines = new List<string>
        {
            "BEGIN:VCALENDAR", "VERSION:2.0", $"PRODID:{ProductId}", "BEGIN:VEVENT",
            $"UID:{uid}", $"CREATED:{Stamp(now)}",
        };
        lines.AddRange(Fields(input, now));
        lines.Add("END:VEVENT");
        lines.Add("END:VCALENDAR");
        return Fold(lines);
    }

    /// <summary>The resource with the event's entered fields replaced. Throws
    /// <see cref="InvalidOperationException"/> when the resource holds no single event.</summary>
    public static string Update(string resource, CalendarEventInput input, DateTimeOffset now)
    {
        var lines = Unfold(resource);
        var (begin, end) = EventBlock(lines);
        if (begin < 0) throw new InvalidOperationException("The resource holds no event");

        var kept = new List<string>();
        var sequence = 0;
        var depth = 0;
        for (var i = begin + 1; i < end; i++)
        {
            var line = lines[i];
            // Lines of a nested component (a reminder) are not the event's own.
            if (line.StartsWith("BEGIN:", StringComparison.OrdinalIgnoreCase)) depth++;
            if (depth == 0)
            {
                var name = NameOf(line);
                if (name == "SEQUENCE" && int.TryParse(line[(line.IndexOf(':') + 1)..], out var n)) { sequence = n; continue; }
                if (Replaced.Contains(name)) continue;
            }
            if (line.StartsWith("END:", StringComparison.OrdinalIgnoreCase)) depth--;
            kept.Add(line);
        }

        var result = new List<string>(lines.Take(begin + 1));
        // The event's own lines first, the fields after them, then what was nested.
        var firstNested = kept.FindIndex(l => l.StartsWith("BEGIN:", StringComparison.OrdinalIgnoreCase));
        var own = firstNested < 0 ? kept : kept.Take(firstNested).ToList();
        result.AddRange(own);
        result.AddRange(Fields(input, now));
        result.Add($"SEQUENCE:{sequence + 1}");
        if (firstNested >= 0) result.AddRange(kept.Skip(firstNested));
        result.AddRange(lines.Skip(end));
        return Fold(result);
    }

    /// <summary>Whether the resource is an event that repeats (a rule, extra dates, or changed
    /// occurrences next to the event).</summary>
    public static bool IsRecurring(string resource)
    {
        var lines = Unfold(resource);
        var events = lines.Count(l => l.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase));
        return events > 1 || lines.Any(l => NameOf(l) is "RRULE" or "RDATE" or "RECURRENCE-ID");
    }

    private static IEnumerable<string> Fields(CalendarEventInput input, DateTimeOffset now)
    {
        yield return $"DTSTAMP:{Stamp(now)}";
        yield return $"LAST-MODIFIED:{Stamp(now)}";
        yield return $"SUMMARY:{Escape(input.Title)}";
        if (input.AllDay)
        {
            yield return $"DTSTART;VALUE=DATE:{input.StartDate!.Value:yyyyMMdd}";
            yield return $"DTEND;VALUE=DATE:{input.EndDate!.Value:yyyyMMdd}";
        }
        else
        {
            yield return $"DTSTART:{Stamp(input.Start)}";
            yield return $"DTEND:{Stamp(input.End)}";
        }
        if (input.Location is not null) yield return $"LOCATION:{Escape(input.Location)}";
        if (input.Description is not null) yield return $"DESCRIPTION:{Escape(input.Description)}";
    }

    private static (int Begin, int End) EventBlock(List<string> lines)
    {
        var begin = lines.FindIndex(l => l.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase));
        if (begin < 0) return (-1, -1);
        var end = lines.FindIndex(begin, l => l.Equals("END:VEVENT", StringComparison.OrdinalIgnoreCase));
        return end < 0 ? (-1, -1) : (begin, end);
    }

    // "DTSTART;TZID=Europe/Vienna:2026…" → "DTSTART"
    private static string NameOf(string line)
    {
        var end = line.IndexOfAny([':', ';']);
        return (end < 0 ? line : line[..end]).ToUpperInvariant();
    }

    private static string Stamp(DateTimeOffset t) =>
        t.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    private static string Escape(string text) => text
        .Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,")
        .Replace("\r\n", "\\n").Replace("\n", "\\n").Replace("\r", "\\n");

    // A long line continues on the next one, which then starts with a space.
    private static List<string> Unfold(string text)
    {
        var lines = new List<string>();
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (raw.Length > 0 && (raw[0] == ' ' || raw[0] == '\t') && lines.Count > 0) lines[^1] += raw[1..];
            else if (raw.Length > 0) lines.Add(raw);
        }
        return lines;
    }

    // Lines of at most 75 octets, continued with CRLF and a space; never cut inside a character.
    private static string Fold(IEnumerable<string> lines)
    {
        var text = new StringBuilder();
        foreach (var line in lines)
        {
            var octets = 0;
            foreach (var rune in line.EnumerateRunes())
            {
                var size = rune.Utf8SequenceLength;
                if (octets + size > 75)
                {
                    text.Append("\r\n ");
                    octets = 1;
                }
                text.Append(rune.ToString());
                octets += size;
            }
            text.Append("\r\n");
        }
        return text.ToString();
    }
}
