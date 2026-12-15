using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Vidar.Communication.CalDav;

// What is sent to and read from a CalDAV server, as text: no I/O here. Every answer is a WebDAV
// multistatus; servers differ in prefixes and in which properties they answer, never in namespaces.
public static class CalDavXml
{
    private static readonly XNamespace Dav = "DAV:";
    private static readonly XNamespace Cal = "urn:ietf:params:xml:ns:caldav";
    private static readonly XNamespace Apple = "http://apple.com/ns/ical/";
    private static readonly XNamespace CalendarServer = "http://calendarserver.org/ns/";

    public const string PrincipalRequest =
        """<?xml version="1.0" encoding="utf-8"?><d:propfind xmlns:d="DAV:"><d:prop><d:current-user-principal/></d:prop></d:propfind>""";

    public const string HomeSetRequest =
        """<?xml version="1.0" encoding="utf-8"?><d:propfind xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav"><d:prop><c:calendar-home-set/></d:prop></d:propfind>""";

    public const string CalendarsRequest =
        """<?xml version="1.0" encoding="utf-8"?><d:propfind xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav" xmlns:cs="http://calendarserver.org/ns/" xmlns:a="http://apple.com/ns/ical/"><d:prop><d:resourcetype/><d:displayname/><a:calendar-color/><cs:getctag/><c:supported-calendar-component-set/></d:prop></d:propfind>""";

    public const string CTagRequest =
        """<?xml version="1.0" encoding="utf-8"?><d:propfind xmlns:d="DAV:" xmlns:cs="http://calendarserver.org/ns/"><d:prop><cs:getctag/></d:prop></d:propfind>""";

    /// <summary>A calendar-query for the events that touch [from, to).</summary>
    public static string EventsRequest(DateTimeOffset from, DateTimeOffset to) =>
        """<?xml version="1.0" encoding="utf-8"?><c:calendar-query xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav"><d:prop><d:getetag/><c:calendar-data/></d:prop><c:filter><c:comp-filter name="VCALENDAR"><c:comp-filter name="VEVENT">"""
        + $"""<c:time-range start="{Stamp(from)}" end="{Stamp(to)}"/>"""
        + "</c:comp-filter></c:comp-filter></c:filter></c:calendar-query>";

    /// <summary>A calendar-query for the resource of the event with this UID.</summary>
    public static string EventByUidRequest(string uid) =>
        """<?xml version="1.0" encoding="utf-8"?><c:calendar-query xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav"><d:prop><d:getetag/><c:calendar-data/></d:prop><c:filter><c:comp-filter name="VCALENDAR"><c:comp-filter name="VEVENT"><c:prop-filter name="UID"><c:text-match collation="i;octet">"""
        + System.Security.SecurityElement.Escape(uid)
        + "</c:text-match></c:prop-filter></c:comp-filter></c:comp-filter></c:filter></c:calendar-query>";

    private static string Stamp(DateTimeOffset t) =>
        t.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    /// <summary>The signed-in user's principal, or null when the answer names none.</summary>
    public static Uri? ParsePrincipal(string xml, Uri requested) =>
        FirstHref(xml, requested, Dav + "current-user-principal");

    /// <summary>The collection that holds the principal's calendars, or null.</summary>
    public static Uri? ParseHomeSet(string xml, Uri requested) =>
        FirstHref(xml, requested, Cal + "calendar-home-set");

    private static Uri? FirstHref(string xml, Uri requested, XName property)
    {
        if (Load(xml) is not { } doc) return null;
        var href = doc.Descendants(property).Elements(Dav + "href").Select(e => e.Value.Trim())
            .FirstOrDefault(v => v.Length > 0);
        return href is null ? null : Resolve(requested, href);
    }

    /// <summary>
    /// The calendars among the collections of a home set that can hold events. A task list or an
    /// address book is left out; a calendar that does not say what it holds may hold anything.
    /// </summary>
    public static IReadOnlyList<CalDavCalendar> ParseCalendars(string xml, Uri requested)
    {
        var calendars = new List<CalDavCalendar>();
        if (Load(xml) is not { } doc) return calendars;

        foreach (var response in doc.Descendants(Dav + "response"))
        {
            var href = response.Element(Dav + "href")?.Value.Trim();
            if (string.IsNullOrEmpty(href)) continue;
            // A property the server does not know sits, empty, in a propstat of its own with 404.
            var props = response.Elements(Dav + "propstat").Where(IsOk).Elements(Dav + "prop").ToList();

            if (!props.Elements(Dav + "resourcetype").Elements(Cal + "calendar").Any()) continue;
            var components = props.Elements(Cal + "supported-calendar-component-set").Elements(Cal + "comp")
                .Select(c => (string?)c.Attribute("name")).ToList();
            if (components.Count > 0 && !components.Contains("VEVENT", StringComparer.OrdinalIgnoreCase)) continue;

            var url = Resolve(requested, href);
            var name = props.Elements(Dav + "displayname").Select(e => e.Value.Trim()).FirstOrDefault(v => v.Length > 0);
            var ctag = props.Elements(CalendarServer + "getctag").Select(e => e.Value.Trim()).FirstOrDefault(v => v.Length > 0);
            calendars.Add(new CalDavCalendar(url.AbsoluteUri,
                name ?? Uri.UnescapeDataString(url.AbsolutePath.TrimEnd('/').Split('/')[^1]),
                NormalizeColor(props.Elements(Apple + "calendar-color").Select(e => e.Value).FirstOrDefault()),
                ctag));
        }
        return calendars;
    }

    /// <summary>The collection's change tag, or null when the server offers none.</summary>
    public static string? ParseCTag(string xml) =>
        Load(xml)?.Descendants(CalendarServer + "getctag").Select(e => e.Value.Trim()).FirstOrDefault(v => v.Length > 0);

    /// <summary>The iCalendar text of every resource a calendar-query returned.</summary>
    public static IReadOnlyList<string> ParseCalendarData(string xml) =>
        Load(xml)?.Descendants(Cal + "calendar-data").Select(e => e.Value).Where(v => !string.IsNullOrWhiteSpace(v)).ToList()
        ?? new List<string>();

    /// <summary>Every resource a calendar-query returned, with its address and version.</summary>
    public static IReadOnlyList<CalDavResource> ParseResources(string xml, Uri requested)
    {
        var resources = new List<CalDavResource>();
        if (Load(xml) is not { } doc) return resources;
        foreach (var response in doc.Descendants(Dav + "response"))
        {
            var href = response.Element(Dav + "href")?.Value.Trim();
            var data = response.Descendants(Cal + "calendar-data").Select(e => e.Value).FirstOrDefault();
            if (string.IsNullOrEmpty(href) || string.IsNullOrWhiteSpace(data)) continue;
            var etag = response.Descendants(Dav + "getetag").Select(e => e.Value.Trim()).FirstOrDefault(v => v.Length > 0);
            resources.Add(new CalDavResource(Resolve(requested, href).AbsoluteUri, etag, data));
        }
        return resources;
    }

    /// <summary>
    /// A server's calendar colour as <c>#RRGGBB</c>. Apple's property carries an alpha byte
    /// (<c>#RRGGBBAA</c>), which is dropped; anything that is not a hex colour yields null.
    /// </summary>
    public static string? NormalizeColor(string? value)
    {
        var text = value?.Trim().TrimStart('#') ?? "";
        if (!text.All(Uri.IsHexDigit)) return null;
        var rgb = text.Length switch
        {
            6 or 8 => text[..6],
            3 or 4 => string.Concat(text[..3].Select(c => new string(c, 2))),
            _ => null,
        };
        return rgb is null ? null : "#" + rgb.ToUpperInvariant();
    }

    private static bool IsOk(XElement propstat)
    {
        var status = propstat.Element(Dav + "status")?.Value;
        return status is null || status.Contains(" 200", StringComparison.Ordinal);
    }

    private static Uri Resolve(Uri requested, string href) => new(requested, href);

    // An answer that is no XML (a web page, nothing at all) reads as "nothing found".
    private static XDocument? Load(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        try { return XDocument.Parse(xml); }
        catch (XmlException) { return null; }
    }
}
