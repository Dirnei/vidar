using System.Net;
using System.Text;

namespace Vidar.Communication.CalDav.Tests;

// The discovery chain and the event query against a scripted server: which address is asked for
// what, in which order, and what each kind of failure becomes. The answers are the fixtures of
// CalDavXmlTests.
public class CalDavClientTests
{
    private sealed record Call(string Method, string Url, string? Authorization, string? Depth, string Body);

    // Answers by "METHOD url"; an address nobody scripted answers 404.
    private sealed class Server : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpResponseMessage>> _answers = new();
        public List<Call> Calls { get; } = new();
        public Exception? Throw { get; set; }

        public Server Answer(string method, string url, string body, HttpStatusCode status = (HttpStatusCode)207)
        {
            _answers[$"{method} {url}"] = () => new HttpResponseMessage(status) { Content = new StringContent(body) };
            return this;
        }

        public Server Status(string method, string url, HttpStatusCode status) => Answer(method, url, "", status);

        public Server Redirect(string method, string url, string location, HttpStatusCode status = HttpStatusCode.MovedPermanently)
        {
            _answers[$"{method} {url}"] = () =>
            {
                var response = new HttpResponseMessage(status);
                response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
                return response;
            };
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Throw is not null) throw Throw;
            Calls.Add(new Call(request.Method.Method, request.RequestUri!.AbsoluteUri,
                request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("Depth", out var depth) ? depth.Single() : null,
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            return _answers.TryGetValue($"{request.Method.Method} {request.RequestUri.AbsoluteUri}", out var answer)
                ? answer()
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private static readonly string Basic = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("anna:app-password"));

    private static CalDavAccount Account(string server) => new(new Uri(server), "anna", "app-password");

    private static Server Nextcloud() => new Server()
        .Redirect("PROPFIND", "https://cloud.example.com/.well-known/caldav", "/remote.php/dav/")
        .Answer("PROPFIND", "https://cloud.example.com/remote.php/dav/", Fixture.Read("nextcloud/principal.xml"))
        .Answer("PROPFIND", "https://cloud.example.com/remote.php/dav/principals/users/anna/", Fixture.Read("nextcloud/home-set.xml"))
        .Answer("PROPFIND", "https://cloud.example.com/remote.php/dav/calendars/anna/", Fixture.Read("nextcloud/calendars.xml"));

    private static Server ICloud() => new Server()
        .Answer("PROPFIND", "https://caldav.icloud.com/.well-known/caldav", Fixture.Read("icloud/principal.xml"))
        .Redirect("PROPFIND", "https://caldav.icloud.com/1234567890/principal/",
            "https://p42-caldav.icloud.com/1234567890/principal/", HttpStatusCode.Found)
        .Answer("PROPFIND", "https://p42-caldav.icloud.com/1234567890/principal/", Fixture.Read("icloud/home-set.xml"))
        .Answer("PROPFIND", "https://p42-caldav.icloud.com/1234567890/calendars/", Fixture.Read("icloud/calendars.xml"));

    private static async Task<CalDavException> Fails(Task task) =>
        await Assert.ThrowsAsync<CalDavException>(() => task);

    [Fact]
    public async Task Nextcloud_is_found_from_the_bare_address_through_the_well_known_redirect()
    {
        var server = Nextcloud();

        var calendars = await new CalDavClient(new HttpClient(server)).DiscoverAsync(Account("https://cloud.example.com"));

        Assert.Equal(new[] { "Personal", "Family", "work shifts" }, calendars.Select(c => c.Name));
        Assert.Equal(new[]
        {
            "https://cloud.example.com/.well-known/caldav",
            "https://cloud.example.com/remote.php/dav/",
            "https://cloud.example.com/remote.php/dav/principals/users/anna/",
            "https://cloud.example.com/remote.php/dav/calendars/anna/",
        }, server.Calls.Select(c => c.Url));
        Assert.All(server.Calls, c => Assert.Equal("PROPFIND", c.Method));
        // The credentials survive the redirect.
        Assert.All(server.Calls, c => Assert.Equal(Basic, c.Authorization));
        Assert.Equal(new[] { "0", "0", "0", "1" }, server.Calls.Select(c => c.Depth));
    }

    [Fact]
    public async Task A_dav_address_is_asked_before_the_well_known_one()
    {
        var server = Nextcloud();

        var calendars = await new CalDavClient(new HttpClient(server))
            .DiscoverAsync(Account("https://cloud.example.com/remote.php/dav/"));

        Assert.Equal(3, calendars.Count);
        Assert.Equal("https://cloud.example.com/remote.php/dav/", server.Calls[0].Url);
        Assert.DoesNotContain(server.Calls, c => c.Url.Contains(".well-known"));
    }

    [Fact]
    public async Task An_address_that_is_no_dav_address_falls_back_to_the_well_known_one()
    {
        var server = Nextcloud().Status("PROPFIND", "https://cloud.example.com/apps/calendar", HttpStatusCode.MethodNotAllowed);

        var calendars = await new CalDavClient(new HttpClient(server))
            .DiscoverAsync(Account("https://cloud.example.com/apps/calendar"));

        Assert.Equal(3, calendars.Count);
        Assert.Equal(new[] { "https://cloud.example.com/apps/calendar", "https://cloud.example.com/.well-known/caldav" },
            server.Calls.Take(2).Select(c => c.Url));
    }

    [Fact]
    public async Task ICloud_is_followed_to_the_host_that_holds_the_account()
    {
        var server = ICloud();

        var calendars = await new CalDavClient(new HttpClient(server)).DiscoverAsync(Account("https://caldav.icloud.com"));

        Assert.Equal(new[] { "Home", "Kinder" }, calendars.Select(c => c.Name));
        Assert.Equal("https://p42-caldav.icloud.com/1234567890/calendars/home/", calendars[0].Url);
        Assert.Equal("#1BADF8", calendars[0].Color);
        Assert.All(server.Calls, c => Assert.Equal(Basic, c.Authorization));
    }

    [Fact]
    public async Task Refused_credentials_end_the_search_at_once()
    {
        var server = new Server().Status("PROPFIND", "https://cloud.example.com/.well-known/caldav", HttpStatusCode.Unauthorized);

        var error = await Fails(new CalDavClient(new HttpClient(server)).DiscoverAsync(Account("https://cloud.example.com")));

        Assert.Equal(CalDavError.Rejected, error.Error);
        Assert.Single(server.Calls);
        Assert.DoesNotContain("app-password", error.Message);
    }

    [Fact]
    public async Task A_web_server_without_caldav_has_no_calendars()
    {
        var server = new Server()
            .Answer("PROPFIND", "https://www.example.com/", "<html><body>Welcome</body></html>", HttpStatusCode.OK);

        var error = await Fails(new CalDavClient(new HttpClient(server)).DiscoverAsync(Account("https://www.example.com")));

        Assert.Equal(CalDavError.NoCalendars, error.Error);
        Assert.Equal(2, server.Calls.Count);
    }

    [Fact]
    public async Task An_account_with_only_a_task_list_has_no_calendars()
    {
        const string onlyTasks =
            """<d:multistatus xmlns:d="DAV:" xmlns:cal="urn:ietf:params:xml:ns:caldav"><d:response><d:href>/remote.php/dav/calendars/anna/tasks/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/><cal:calendar/></d:resourcetype><d:displayname>Tasks</d:displayname><cal:supported-calendar-component-set><cal:comp name="VTODO"/></cal:supported-calendar-component-set></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response></d:multistatus>""";
        var server = Nextcloud().Answer("PROPFIND", "https://cloud.example.com/remote.php/dav/calendars/anna/", onlyTasks);

        var error = await Fails(new CalDavClient(new HttpClient(server)).DiscoverAsync(Account("https://cloud.example.com")));

        Assert.Equal(CalDavError.NoCalendars, error.Error);
    }

    [Fact]
    public async Task A_server_that_does_not_answer_is_unreachable()
    {
        var refused = new Server { Throw = new HttpRequestException("Connection refused") };
        var slow = new Server { Throw = new TaskCanceledException("timeout") };
        var failing = new Server().Status("PROPFIND", "https://cloud.example.com/.well-known/caldav", HttpStatusCode.ServiceUnavailable);

        foreach (var server in new[] { refused, slow, failing })
        {
            var error = await Fails(new CalDavClient(new HttpClient(server)).DiscoverAsync(Account("https://cloud.example.com")));
            Assert.Equal(CalDavError.Unreachable, error.Error);
        }
    }

    [Fact]
    public async Task The_password_is_not_carried_to_an_unencrypted_address_elsewhere()
    {
        var server = new Server()
            .Redirect("PROPFIND", "https://cloud.example.com/.well-known/caldav", "http://elsewhere.example.net/dav/")
            .Redirect("PROPFIND", "https://cloud.example.com/", "http://elsewhere.example.net/dav/");

        var error = await Fails(new CalDavClient(new HttpClient(server)).DiscoverAsync(Account("https://cloud.example.com")));

        Assert.Equal(CalDavError.NoCalendars, error.Error);
        Assert.DoesNotContain(server.Calls, c => c.Url.StartsWith("http://", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Redirects_in_circles_end()
    {
        var server = new Server()
            .Redirect("PROPFIND", "https://cloud.example.com/dav/", "/dav/");

        await Fails(new CalDavClient(new HttpClient(server)).DiscoverAsync(Account("https://cloud.example.com/dav/")));

        Assert.True(server.Calls.Count < 20);
    }

    [Fact]
    public async Task The_tag_is_asked_of_the_calendar_itself()
    {
        const string calendar = "https://cloud.example.com/remote.php/dav/calendars/anna/personal/";
        var server = new Server().Answer("PROPFIND", calendar, Fixture.Read("ctag.xml"));

        var ctag = await new CalDavClient(new HttpClient(server)).GetCTagAsync(Account("https://cloud.example.com"), calendar);

        Assert.Equal("http://sabre.io/ns/sync/143", ctag);
        Assert.Equal("0", server.Calls.Single().Depth);
    }

    [Fact]
    public async Task Events_are_read_with_a_report_for_the_range()
    {
        const string calendar = "https://cloud.example.com/remote.php/dav/calendars/anna/personal/";
        var server = new Server().Answer("REPORT", calendar, Fixture.Read("report.xml"));

        var resources = await new CalDavClient(new HttpClient(server)).QueryEventsAsync(
            Account("https://cloud.example.com"), calendar, Fixture.Utc(2026, 12, 6, 23), Fixture.Utc(2027, 1, 6, 23));

        Assert.Equal(2, resources.Count);
        var call = server.Calls.Single();
        Assert.Equal("REPORT", call.Method);
        Assert.Equal("1", call.Depth);
        Assert.Equal(Basic, call.Authorization);
        Assert.Contains("""<c:time-range start="20261206T230000Z" end="20270106T230000Z"/>""", call.Body);
    }

    [Fact]
    public async Task A_calendar_that_is_gone_is_a_failure_of_its_own_kind()
    {
        var server = new Server();

        var error = await Fails(new CalDavClient(new HttpClient(server)).QueryEventsAsync(
            Account("https://cloud.example.com"), "https://cloud.example.com/dav/gone/", Fixture.Utc(2026, 12, 7), Fixture.Utc(2026, 12, 8)));

        Assert.Equal(CalDavError.Failed, error.Error);
    }

    [Fact]
    public void An_account_never_prints_its_password()
    {
        var account = Account("https://cloud.example.com");

        Assert.DoesNotContain("app-password", account.ToString());
        Assert.Equal("anna at cloud.example.com", account.Label);
    }
}
