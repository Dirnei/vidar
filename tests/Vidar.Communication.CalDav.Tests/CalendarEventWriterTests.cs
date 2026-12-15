using System.Net;
using System.Text;

namespace Vidar.Communication.CalDav.Tests;

public class CalendarEventWriterTests
{
    private static readonly DateTimeOffset Now = Fixture.Utc(2026, 12, 15, 8);

    private static CalendarEventInput Timed(string title = "Dinner", string? location = "Home", string? description = null) =>
        new(title, false, Fixture.Utc(2026, 12, 20, 18), Fixture.Utc(2026, 12, 20, 20), null, null, location, description);

    private static CalendarEventInput AllDay() =>
        new("Holiday", true, default, default, new DateOnly(2026, 12, 24), new DateOnly(2026, 12, 27), null, null);

    private static CalendarOccurrence Read(string ics, DateTimeOffset from, DateTimeOffset to) =>
        Assert.Single(CalendarExpander.Expand([ics], from, to, Fixture.Vienna).Occurrences);

    [Fact]
    public void A_new_timed_event_is_read_back_as_entered()
    {
        var ics = CalendarEventWriter.Create("abc@vidar", Timed(description: "Bring wine; and bread,\nplease"), Now);

        var read = Read(ics, Fixture.Utc(2026, 12, 20), Fixture.Utc(2026, 12, 21));
        Assert.Equal("Dinner", read.Title);
        Assert.Equal(Fixture.Utc(2026, 12, 20, 18), read.Start);
        Assert.Equal(Fixture.Utc(2026, 12, 20, 20), read.End);
        Assert.Equal("Home", read.Location);
        Assert.Equal("Bring wine; and bread,\nplease", read.Description);
        Assert.False(read.AllDay);
        Assert.False(read.Recurring);
        Assert.StartsWith("abc@vidar#", read.Id);
    }

    [Fact]
    public void A_new_all_day_event_keeps_its_dates()
    {
        var ics = CalendarEventWriter.Create("abc@vidar", AllDay(), Now);

        Assert.Contains("DTSTART;VALUE=DATE:20261224", ics);
        Assert.Contains("DTEND;VALUE=DATE:20261227", ics);
        var read = Read(ics, Fixture.Utc(2026, 12, 23), Fixture.Utc(2026, 12, 28));
        Assert.True(read.AllDay);
        Assert.Equal(new DateOnly(2026, 12, 24), read.StartDate);
        Assert.Equal(new DateOnly(2026, 12, 27), read.EndDate);
    }

    [Fact]
    public void Long_lines_are_folded_at_75_octets_without_cutting_a_character()
    {
        var ics = CalendarEventWriter.Create("abc@vidar", Timed(title: new string('ä', 120)), Now);

        Assert.All(ics.Split("\r\n"), line => Assert.True(Encoding.UTF8.GetByteCount(line) <= 75));
        Assert.Equal(new string('ä', 120), Read(ics, Fixture.Utc(2026, 12, 20), Fixture.Utc(2026, 12, 21)).Title);
    }

    [Fact]
    public void A_change_replaces_the_entered_fields_and_keeps_the_rest()
    {
        const string existing = "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Someone//EN\r\nBEGIN:VEVENT\r\nUID:keep-1\r\n"
            + "DTSTAMP:20261201T080000Z\r\nDTSTART;TZID=Europe/Vienna:20261220T190000\r\nDURATION:PT1H\r\n"
            + "SUMMARY:Old title\r\nLOCATION:Old place\r\nDESCRIPTION:Old notes\r\nSEQUENCE:3\r\nX-CUSTOM:stays\r\n"
            + "ATTENDEE;CN=Ben:mailto:ben@example.com\r\n"
            + "BEGIN:VALARM\r\nACTION:DISPLAY\r\nDESCRIPTION:Reminder\r\nTRIGGER:-PT15M\r\nEND:VALARM\r\n"
            + "END:VEVENT\r\nEND:VCALENDAR\r\n";

        var ics = CalendarEventWriter.Update(existing, Timed(location: null), Now);

        Assert.Contains("UID:keep-1", ics);
        Assert.Contains("X-CUSTOM:stays", ics);
        Assert.Contains("ATTENDEE;CN=Ben:mailto:ben@example.com", ics);
        Assert.Contains("BEGIN:VALARM\r\nACTION:DISPLAY\r\nDESCRIPTION:Reminder\r\nTRIGGER:-PT15M\r\nEND:VALARM", ics);
        Assert.Contains("SEQUENCE:4", ics);
        Assert.Contains("SUMMARY:Dinner", ics);
        Assert.Contains("DTSTART:20261220T180000Z", ics);
        Assert.DoesNotContain("DURATION", ics);
        Assert.DoesNotContain("Old", ics);
        Assert.DoesNotContain("LOCATION", ics);
        Assert.Equal("Dinner", Read(ics, Fixture.Utc(2026, 12, 20), Fixture.Utc(2026, 12, 21)).Title);
    }

    [Fact]
    public void Repeating_events_are_recognised()
    {
        Assert.True(CalendarEventWriter.IsRecurring(Fixture.Event("weekly.ics")));
        Assert.True(CalendarEventWriter.IsRecurring(Fixture.Event("weekly-moved.ics")));
        Assert.False(CalendarEventWriter.IsRecurring(Fixture.Event("single.ics")));
    }

    [Theory]
    [InlineData("""{"start":"2026-12-20T18:00:00Z","end":"2026-12-20T20:00:00Z"}""", "title")]
    [InlineData("""{"title":"x","start":"soon","end":"later"}""", "ISO 8601")]
    [InlineData("""{"title":"x","start":"2026-12-20T18:00:00Z","end":"2026-12-20T17:00:00Z"}""", "ends before")]
    [InlineData("""{"title":"x","allDay":true,"start":"2026-12-24","end":"2026-12-24"}""", "day after")]
    [InlineData("not json", "JSON")]
    public void Unusable_input_is_refused_with_the_reason(string body, string reason)
    {
        Assert.Null(CalendarEventInput.Parse(Encoding.UTF8.GetBytes(body), out var error));
        Assert.Contains(reason, error);
    }

    [Fact]
    public void Input_is_read_with_empty_fields_as_absent()
    {
        var input = CalendarEventInput.Parse(Encoding.UTF8.GetBytes(
            """{"title":" Dinner ","allDay":false,"start":"2026-12-20T19:00:00+01:00","end":"2026-12-20T20:00:00Z","location":"  ","description":"Notes"}"""),
            out _);

        Assert.Equal(new CalendarEventInput("Dinner", false, Fixture.Utc(2026, 12, 20, 18), Fixture.Utc(2026, 12, 20, 20), null, null, null, "Notes"), input);
    }

    [Fact]
    public void An_events_id_travels_as_base64url()
    {
        var segment = Convert.ToBase64String(Encoding.UTF8.GetBytes("a/b?c@host#2026-12-08T09:00:00Z"))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

        Assert.Equal("a/b?c@host", CalendarEventsResource.UidOfSegment(segment));
        Assert.Null(CalendarEventsResource.UidOfSegment("%%%"));
    }
}

// The HTTP side of writing: what is sent, and what a refusal becomes.
public class CalDavClientWriteTests
{
    private sealed class Server(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }
        public string? Answer { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(Answer ?? "") };
        }
    }

    private static readonly CalDavAccount Account = new(new Uri("https://cloud.example.com"), "anna", "app-password");
    private const string Resource = "https://cloud.example.com/cal/personal/abc.ics";

    [Fact]
    public async Task A_new_event_is_put_only_where_nothing_is()
    {
        var server = new Server(HttpStatusCode.Created);

        await new CalDavClient(new HttpClient(server)).PutEventAsync(Account, Resource, "BEGIN:VCALENDAR", null, isNew: true);

        Assert.Equal("PUT", server.Request!.Method.Method);
        Assert.Equal("*", server.Request.Headers.GetValues("If-None-Match").Single());
        Assert.Equal("text/calendar", server.Request.Content!.Headers.ContentType!.MediaType);
        Assert.Equal("BEGIN:VCALENDAR", server.Body);
        Assert.False(server.Request.Headers.Contains("Depth"));
    }

    [Fact]
    public async Task A_changed_event_names_the_version_it_replaces()
    {
        var server = new Server(HttpStatusCode.NoContent);

        await new CalDavClient(new HttpClient(server)).PutEventAsync(Account, Resource, "x", "\"v7\"", isNew: false);

        Assert.Equal("\"v7\"", server.Request!.Headers.GetValues("If-Match").Single());
        Assert.False(server.Request.Headers.Contains("If-None-Match"));
    }

    [Fact]
    public async Task A_delete_names_the_version_it_removes()
    {
        var server = new Server(HttpStatusCode.NoContent);

        await new CalDavClient(new HttpClient(server)).DeleteEventAsync(Account, Resource, "\"v7\"");

        Assert.Equal("DELETE", server.Request!.Method.Method);
        Assert.Equal("\"v7\"", server.Request.Headers.GetValues("If-Match").Single());
        Assert.Null(server.Body);
    }

    [Fact]
    public async Task Another_version_on_the_server_is_a_conflict()
    {
        var client = new CalDavClient(new HttpClient(new Server(HttpStatusCode.PreconditionFailed)));

        var ex = await Assert.ThrowsAsync<CalDavException>(() => client.PutEventAsync(Account, Resource, "x", "\"v7\"", isNew: false));

        Assert.Equal(CalDavError.Conflict, ex.Error);
    }

    [Fact]
    public async Task A_read_only_calendar_says_so()
    {
        var client = new CalDavClient(new HttpClient(new Server(HttpStatusCode.Forbidden)));

        var ex = await Assert.ThrowsAsync<CalDavException>(() => client.DeleteEventAsync(Account, Resource, null));

        Assert.Equal(403, ex.Status);
        Assert.Contains("does not allow changes", ex.Message);
    }

    [Fact]
    public async Task An_event_is_found_by_its_uid_with_address_and_version()
    {
        var server = new Server((HttpStatusCode)207)
        {
            Answer = """
                <d:multistatus xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav"><d:response>
                <d:href>/cal/personal/some-file.ics</d:href><d:propstat><d:prop><d:getetag>"v7"</d:getetag>
                <c:calendar-data>BEGIN:VCALENDAR</c:calendar-data></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat>
                </d:response></d:multistatus>
                """,
        };

        var found = await new CalDavClient(new HttpClient(server)).FindEventAsync(Account, "https://cloud.example.com/cal/personal/", "a<b&c");

        Assert.Equal(new CalDavResource("https://cloud.example.com/cal/personal/some-file.ics", "\"v7\"", "BEGIN:VCALENDAR"), found);
        Assert.Equal("REPORT", server.Request!.Method.Method);
        Assert.Contains("<c:text-match collation=\"i;octet\">a&lt;b&amp;c</c:text-match>", server.Body);
    }
}
