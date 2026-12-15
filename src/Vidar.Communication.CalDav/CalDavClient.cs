using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Vidar.Communication.CalDav;

public interface ICalDavClient
{
    /// <summary>Follows the address to the account's event calendars. Throws a
    /// <see cref="CalDavException"/>; <see cref="CalDavError.NoCalendars"/> when there are none.</summary>
    Task<IReadOnlyList<CalDavCalendar>> DiscoverAsync(CalDavAccount account, CancellationToken ct = default);

    /// <summary>The calendar's change tag, or null when the server has none.</summary>
    Task<string?> GetCTagAsync(CalDavAccount account, string calendarUrl, CancellationToken ct = default);

    /// <summary>The iCalendar text of every event resource that touches [from, to).</summary>
    Task<IReadOnlyList<string>> QueryEventsAsync(CalDavAccount account, string calendarUrl,
        DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);

    /// <summary>The resource that holds the event with this UID, or null when the calendar has none.</summary>
    Task<CalDavResource?> FindEventAsync(CalDavAccount account, string calendarUrl, string uid, CancellationToken ct = default);

    /// <summary>Stores an event resource. A new one must find its address free; a changed one must
    /// still be the version <paramref name="etag"/> names. Otherwise a
    /// <see cref="CalDavError.Conflict"/> says the server holds something else.</summary>
    Task PutEventAsync(CalDavAccount account, string resourceUrl, string data, string? etag, bool isNew,
        CancellationToken ct = default);

    /// <summary>Removes an event resource, if it still is the version <paramref name="etag"/> names.</summary>
    Task DeleteEventAsync(CalDavAccount account, string resourceUrl, string? etag, CancellationToken ct = default);
}

// CalDAV over HttpClient: PROPFIND and REPORT with Basic authentication, or Digest where the
// server asks for it. The HttpClient must not follow redirects itself: it would drop the
// credentials on the way, and iCloud answers the principal on another host than the one asked.
public sealed class CalDavClient(HttpClient http) : ICalDavClient
{
    private const int MaxRedirects = 5;

    // The Digest challenge a server last gave an account, answered up front on later requests.
    private sealed class DigestSession(DigestChallenge challenge)
    {
        private int _count;
        public DigestChallenge Challenge { get; } = challenge;
        public int NextCount() => Interlocked.Increment(ref _count);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DigestSession> _digest = new();
    private static readonly HttpMethod Propfind = new("PROPFIND");
    private static readonly HttpMethod Report = new("REPORT");
    private const string Xml = "application/xml";

    public async Task<IReadOnlyList<CalDavCalendar>> DiscoverAsync(CalDavAccount account, CancellationToken ct = default)
    {
        // An address without a path is a host, not a principal: the well-known address is where
        // such a host says where its CalDAV lives. A path may already be the right place, and the
        // well-known address is the second guess.
        var wellKnown = new Uri(account.Server, "/.well-known/caldav");
        var candidates = account.Server.AbsolutePath.Trim('/').Length == 0
            ? new[] { wellKnown, account.Server }
            : new[] { account.Server, wellKnown };

        Uri? principal = null;
        foreach (var candidate in candidates)
        {
            try
            {
                var (xml, answeredBy) = await SendAsync(account, Propfind, candidate, 0, CalDavXml.PrincipalRequest, ct);
                principal = CalDavXml.ParsePrincipal(xml, answeredBy);
            }
            // "Not here" (404, 405, a web page): the next guess. Refused credentials and a
            // server that does not answer are final.
            catch (CalDavException ex) when (ex.Error == CalDavError.Failed) { }
            if (principal is not null) break;
        }
        if (principal is null) throw NoCalendars();

        var (homeXml, principalUrl) = await SendAsync(account, Propfind, principal, 0, CalDavXml.HomeSetRequest, ct);
        var home = CalDavXml.ParseHomeSet(homeXml, principalUrl) ?? throw NoCalendars();

        var (listXml, homeUrl) = await SendAsync(account, Propfind, home, 1, CalDavXml.CalendarsRequest, ct);
        var calendars = CalDavXml.ParseCalendars(listXml, homeUrl);
        return calendars.Count > 0 ? calendars : throw NoCalendars();
    }

    private static CalDavException NoCalendars() =>
        new(CalDavError.NoCalendars, "No calendars were found at that address");

    public async Task<string?> GetCTagAsync(CalDavAccount account, string calendarUrl, CancellationToken ct = default)
    {
        var (xml, _) = await SendAsync(account, Propfind, new Uri(calendarUrl), 0, CalDavXml.CTagRequest, ct);
        return CalDavXml.ParseCTag(xml);
    }

    public async Task<IReadOnlyList<string>> QueryEventsAsync(CalDavAccount account, string calendarUrl,
        DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
    {
        var (xml, _) = await SendAsync(account, Report, new Uri(calendarUrl), 1, CalDavXml.EventsRequest(from, to), ct);
        return CalDavXml.ParseCalendarData(xml);
    }

    public async Task<CalDavResource?> FindEventAsync(CalDavAccount account, string calendarUrl, string uid,
        CancellationToken ct = default)
    {
        var (xml, answeredBy) = await SendAsync(account, Report, new Uri(calendarUrl), 1, CalDavXml.EventByUidRequest(uid), ct);
        return CalDavXml.ParseResources(xml, answeredBy).FirstOrDefault();
    }

    public Task PutEventAsync(CalDavAccount account, string resourceUrl, string data, string? etag, bool isNew,
        CancellationToken ct = default) =>
        WriteAsync(account, HttpMethod.Put, new Uri(resourceUrl), data, etag, mustBeNew: isNew, ct);

    public Task DeleteEventAsync(CalDavAccount account, string resourceUrl, string? etag, CancellationToken ct = default) =>
        WriteAsync(account, HttpMethod.Delete, new Uri(resourceUrl), null, etag, mustBeNew: false, ct);

    // A write names the version it replaces, so a change made elsewhere meanwhile is not lost.
    private async Task WriteAsync(CalDavAccount account, HttpMethod method, Uri url, string? data, string? etag,
        bool mustBeNew, CancellationToken ct)
    {
        var headers = new Dictionary<string, string>();
        if (mustBeNew) headers["If-None-Match"] = "*";
        else if (etag is not null) headers["If-Match"] = etag;
        try
        {
            await SendAsync(account, method, url, null, data, ct, "text/calendar", headers);
        }
        catch (CalDavException ex) when (ex.Status == 412)
        {
            throw new CalDavException(CalDavError.Conflict, "The event was changed elsewhere in the meantime") { Status = 412 };
        }
        catch (CalDavException ex) when (ex.Status == 403)
        {
            throw new CalDavException(CalDavError.Failed, "The server does not allow changes to this calendar") { Status = 403 };
        }
    }

    // The answer's text and the address that gave it (hrefs in it are relative to that one).
    private async Task<(string Body, Uri AnsweredBy)> SendAsync(CalDavAccount account, HttpMethod method, Uri url,
        int? depth, string? body, CancellationToken ct, string contentType = Xml,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{account.User}:{account.Password}"));
        var hop = 0;
        var challenged = false;
        while (true)
        {
            var sessionKey = $"{url.Authority}\n{account.User}";
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = _digest.TryGetValue(sessionKey, out var session)
                ? new AuthenticationHeaderValue("Digest", session.Challenge.Answer(method.Method, url.PathAndQuery,
                    account.User, account.Password, session.NextCount(), DigestChallenge.NewClientNonce()))
                : new AuthenticationHeaderValue("Basic", credentials);
            if (depth is { } levels) request.Headers.Add("Depth", levels.ToString());
            foreach (var (name, value) in headers ?? new Dictionary<string, string>())
                request.Headers.TryAddWithoutValidation(name, value);
            if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, contentType);

            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(request, ct);
            }
            catch (HttpRequestException ex)
            {
                throw new CalDavException(CalDavError.Unreachable, $"{url.Host} could not be reached ({ex.Message})");
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new CalDavException(CalDavError.Unreachable, $"{url.Host} did not answer in time");
            }

            using (response)
            {
                var status = (int)response.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
                {
                    var target = new Uri(url, location);
                    if (hop++ >= MaxRedirects)
                        throw new CalDavException(CalDavError.Failed, $"{url.Host} redirects in circles");
                    // The password goes along: only to an encrypted address, or to the very
                    // server it was entered for.
                    if (target.Scheme != Uri.UriSchemeHttps && target.Authority != account.Server.Authority)
                        throw new CalDavException(CalDavError.Failed,
                            $"{url.Host} redirects to an unencrypted address ({target.Host})");
                    url = target;
                    continue;
                }
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    // A server that wants Digest says so here, and one that retired its nonce
                    // hands out the next. Either is answered once; a second refusal is final.
                    if (!challenged && DigestChallenge.From(response.Headers.WwwAuthenticate) is { } challenge)
                    {
                        challenged = true;
                        _digest[sessionKey] = new DigestSession(challenge);
                        continue;
                    }
                    _digest.TryRemove(sessionKey, out _);
                    throw new CalDavException(CalDavError.Rejected, $"{url.Host} rejected the sign-in");
                }
                if (status >= 500)
                    throw new CalDavException(CalDavError.Unreachable, $"{url.Host} is failing (HTTP {status})");
                if (!response.IsSuccessStatusCode)
                    throw new CalDavException(CalDavError.Failed, $"{url.Host} answered HTTP {status}") { Status = status };
                return (await response.Content.ReadAsStringAsync(ct), url);
            }
        }
    }
}
