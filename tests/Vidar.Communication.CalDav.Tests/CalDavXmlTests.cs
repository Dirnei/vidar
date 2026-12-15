namespace Vidar.Communication.CalDav.Tests;

// The answers are written by hand in the shape Nextcloud (sabre/dav: prefixes, a 404 propstat for
// what a collection does not have) and iCloud (default namespace, absolute home set on another
// host, colours with an alpha byte) give; none was recorded from a live server.
public class CalDavXmlTests
{
    private static readonly Uri Nextcloud = new("https://cloud.example.com/remote.php/dav/");
    private static readonly Uri ICloud = new("https://caldav.icloud.com/");

    [Fact]
    public void Nextcloud_names_the_principal_relative_to_the_server()
    {
        var principal = CalDavXml.ParsePrincipal(Fixture.Read("nextcloud/principal.xml"), Nextcloud);

        Assert.Equal("https://cloud.example.com/remote.php/dav/principals/users/anna/", principal!.AbsoluteUri);
    }

    [Fact]
    public void Nextcloud_names_the_home_set()
    {
        var home = CalDavXml.ParseHomeSet(Fixture.Read("nextcloud/home-set.xml"),
            new Uri("https://cloud.example.com/remote.php/dav/principals/users/anna/"));

        Assert.Equal("https://cloud.example.com/remote.php/dav/calendars/anna/", home!.AbsoluteUri);
    }

    [Fact]
    public void Nextcloud_calendars_that_hold_events_are_kept_with_name_colour_and_tag()
    {
        var calendars = CalDavXml.ParseCalendars(Fixture.Read("nextcloud/calendars.xml"),
            new Uri("https://cloud.example.com/remote.php/dav/calendars/anna/"));

        // The home set itself, the task list and the scheduling inbox are no event calendars.
        Assert.Equal(new[] { "Personal", "Family", "work shifts" }, calendars.Select(c => c.Name));

        var personal = calendars[0];
        Assert.Equal("https://cloud.example.com/remote.php/dav/calendars/anna/personal/", personal.Url);
        Assert.Equal("#0082C9", personal.Color);
        Assert.Equal("http://sabre.io/ns/sync/142", personal.CTag);

        // No name and no colour on the server: named after its address, no colour.
        var shifts = calendars[2];
        Assert.Equal("https://cloud.example.com/remote.php/dav/calendars/anna/work%20shifts/", shifts.Url);
        Assert.Null(shifts.Color);
    }

    [Fact]
    public void ICloud_names_the_principal_and_a_home_set_on_another_host()
    {
        var principal = CalDavXml.ParsePrincipal(Fixture.Read("icloud/principal.xml"), ICloud);
        Assert.Equal("https://caldav.icloud.com/1234567890/principal/", principal!.AbsoluteUri);

        var home = CalDavXml.ParseHomeSet(Fixture.Read("icloud/home-set.xml"), principal);
        Assert.Equal("https://p42-caldav.icloud.com/1234567890/calendars/", home!.AbsoluteUri);
    }

    [Fact]
    public void ICloud_calendars_lose_the_alpha_byte_of_their_colour_and_the_reminders_list()
    {
        var calendars = CalDavXml.ParseCalendars(Fixture.Read("icloud/calendars.xml"),
            new Uri("https://p42-caldav.icloud.com/1234567890/calendars/"));

        Assert.Equal(new[] { "Home", "Kinder" }, calendars.Select(c => c.Name));
        Assert.Equal(new[] { "#1BADF8", "#7FB2E5" }, calendars.Select(c => c.Color));
        Assert.Equal("https://p42-caldav.icloud.com/1234567890/calendars/6A1F3C0E-52B7-4E0B-9C6D-0A7B8F2D4E11/", calendars[1].Url);
        Assert.Equal("HwoQEgwAAAh4yw8ntwAAAAAYARgAIhUJ", calendars[1].CTag);
    }

    [Fact]
    public void An_answer_that_names_no_principal_yields_none()
    {
        const string unauthenticated =
            """<d:multistatus xmlns:d="DAV:"><d:response><d:href>/</d:href><d:propstat><d:prop><d:current-user-principal><d:unauthenticated/></d:current-user-principal></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response></d:multistatus>""";

        Assert.Null(CalDavXml.ParsePrincipal(unauthenticated, Nextcloud));
        Assert.Null(CalDavXml.ParsePrincipal("<html><body>Welcome</body></html>", Nextcloud));
        Assert.Null(CalDavXml.ParsePrincipal("not xml at all", Nextcloud));
        Assert.Empty(CalDavXml.ParseCalendars("", Nextcloud));
    }

    [Fact]
    public void The_tag_is_read_and_missing_on_a_server_without_one()
    {
        Assert.Equal("http://sabre.io/ns/sync/143", CalDavXml.ParseCTag(Fixture.Read("ctag.xml")));
        Assert.Null(CalDavXml.ParseCTag(Fixture.Read("no-ctag.xml")));
    }

    [Fact]
    public void A_report_yields_the_text_of_every_resource()
    {
        var resources = CalDavXml.ParseCalendarData(Fixture.Read("report.xml"));

        Assert.Equal(2, resources.Count);
        Assert.Contains("UID:dentist-1", resources[0]);
        // XML escaping is the transport's, not the calendar's.
        Assert.Contains("SUMMARY:Dentist & hygienist", resources[0]);
        Assert.Contains("RRULE:FREQ=WEEKLY;BYDAY=MO", resources[1]);
    }

    [Fact]
    public void The_events_request_limits_the_time_range_in_utc()
    {
        var body = CalDavXml.EventsRequest(
            new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.FromHours(1)), Fixture.Utc(2027, 1, 6, 23));

        Assert.Contains("""<c:time-range start="20261206T230000Z" end="20270106T230000Z"/>""", body);
        Assert.Contains("""<c:comp-filter name="VEVENT">""", body);
        Assert.Contains("<c:calendar-data/>", body);
    }

    [Theory]
    [InlineData("#7FB2E5FF", "#7FB2E5")]
    [InlineData("#7fb2e5", "#7FB2E5")]
    [InlineData("7FB2E5", "#7FB2E5")]
    [InlineData(" #0082c9 ", "#0082C9")]
    [InlineData("#abc", "#AABBCC")]
    [InlineData("#abcd", "#AABBCC")]
    [InlineData("blue", null)]
    [InlineData("#12345", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Colours_become_six_hex_digits(string? fromServer, string? expected) =>
        Assert.Equal(expected, CalDavXml.NormalizeColor(fromServer));
}
