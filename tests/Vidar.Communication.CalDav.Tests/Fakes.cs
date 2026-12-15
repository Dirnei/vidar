using System.Collections.Concurrent;
namespace Vidar.Communication.CalDav.Tests;

public static class Fixture
{
    public static string Read(string name) => File.ReadAllText(Path.Combine("Fixtures", name));

    public static string Event(string name) => Read(Path.Combine("events", name));

    /// <summary>The worker's zone in the tests: UTC+1 in December, with a summer time.</summary>
    public static readonly TimeZoneInfo Vienna = TimeZoneInfo.FindSystemTimeZoneById("Europe/Vienna");

    public static DateTimeOffset Utc(int year, int month, int day, int hour = 0, int minute = 0) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);
}

/// <summary>A clock that stands still until it is moved, in Vienna.</summary>
public sealed class FakeClock(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;
    private readonly object _lock = new();

    public DateTimeOffset Now
    {
        get { lock (_lock) return _now; }
        set { lock (_lock) _now = value; }
    }

    public override DateTimeOffset GetUtcNow() => Now;
    public override TimeZoneInfo LocalTimeZone => Fixture.Vienna;
}

/// <summary>A clock that runs at the real pace from a chosen moment, in Vienna.</summary>
public sealed class RunningClock(DateTimeOffset start) : TimeProvider
{
    private readonly global::System.Diagnostics.Stopwatch _elapsed = global::System.Diagnostics.Stopwatch.StartNew();

    public override DateTimeOffset GetUtcNow() => start + _elapsed.Elapsed;
    public override TimeZoneInfo LocalTimeZone => Fixture.Vienna;
}

// A CalDAV account: its calendars, each calendar's tag and resources, and what was asked of it.
public sealed class FakeCalDav : ICalDavClient
{
    private readonly object _lock = new();
    private readonly Dictionary<string, string?> _ctags = new();
    private readonly Dictionary<string, List<string>> _resources = new();
    private readonly List<(DateTimeOffset From, DateTimeOffset To)> _queries = new();
    private List<CalDavCalendar> _calendars = new();
    private CalDavException? _failure;
    private int _discoveries;
    private int _ctagRequests;

    /// <summary>The password every account accepts, unless <see cref="Passwords"/> names its own.</summary>
    public string Password { get; set; } = "app-password";

    /// <summary>By user name: a password of its own.</summary>
    public ConcurrentDictionary<string, string> Passwords { get; } = new();

    /// <summary>By user name: calendars of its own, in place of <see cref="Calendars"/>.</summary>
    public ConcurrentDictionary<string, List<CalDavCalendar>> CalendarsOf { get; } = new();

    /// <summary>By calendar address: the user whose credentials last read it.</summary>
    public ConcurrentDictionary<string, string> ReadBy { get; } = new();

    public List<CalDavCalendar> Calendars
    {
        get { lock (_lock) return _calendars.ToList(); }
        set { lock (_lock) _calendars = value.ToList(); }
    }

    /// <summary>When set, every request fails with it.</summary>
    public CalDavException? Failure
    {
        get { lock (_lock) return _failure; }
        set { lock (_lock) _failure = value; }
    }

    public int Discoveries { get { lock (_lock) return _discoveries; } }
    public int CTagRequests { get { lock (_lock) return _ctagRequests; } }
    public IReadOnlyList<(DateTimeOffset From, DateTimeOffset To)> Queries { get { lock (_lock) return _queries.ToList(); } }

    public void Set(string url, string? ctag, params string[] resources)
    {
        lock (_lock)
        {
            _ctags[url] = ctag;
            _resources[url] = resources.ToList();
        }
    }

    private void Check(CalDavAccount account)
    {
        if (_failure is not null) throw _failure;
        if (account.Password != Passwords.GetValueOrDefault(account.User, Password)) throw new CalDavException(CalDavError.Rejected, "the server rejected the sign-in");
    }

    private static Task<T> Run<T>(Func<T> answer)
    {
        try { return Task.FromResult(answer()); }
        catch (Exception ex) { return Task.FromException<T>(ex); }
    }

    public Task<IReadOnlyList<CalDavCalendar>> DiscoverAsync(CalDavAccount account, CancellationToken ct = default) =>
        Run<IReadOnlyList<CalDavCalendar>>(() =>
        {
            lock (_lock)
            {
                _discoveries++;
                Check(account);
                var calendars = CalendarsOf.GetValueOrDefault(account.User, _calendars);
                return calendars.Count > 0
                    ? calendars.ToList()
                    : throw new CalDavException(CalDavError.NoCalendars, "No calendars were found at that address");
            }
        });

    public Task<string?> GetCTagAsync(CalDavAccount account, string calendarUrl, CancellationToken ct = default) =>
        Run(() =>
        {
            lock (_lock)
            {
                _ctagRequests++;
                Check(account);
                ReadBy[calendarUrl] = account.User;
                return _ctags.GetValueOrDefault(calendarUrl);
            }
        });

    public Task<IReadOnlyList<string>> QueryEventsAsync(CalDavAccount account, string calendarUrl,
        DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default) =>
        Run<IReadOnlyList<string>>(() =>
        {
            lock (_lock)
            {
                Check(account);
                _queries.Add((from, to));
                return _resources.TryGetValue(calendarUrl, out var resources) ? resources.ToList() : new List<string>();
            }
        });

    /// <summary>When set, every write fails with it.</summary>
    public CalDavException? WriteFailure { get; set; }

    /// <summary>The resources of a calendar as they are now.</summary>
    public IReadOnlyList<string> ResourcesOf(string calendarUrl)
    {
        lock (_lock) return _resources.TryGetValue(calendarUrl, out var list) ? list.ToList() : new List<string>();
    }

    private static string CalendarOf(string resourceUrl) => resourceUrl[..(resourceUrl.LastIndexOf('/') + 1)];

    private static string UidOf(string resourceUrl) =>
        Uri.UnescapeDataString(resourceUrl[(resourceUrl.LastIndexOf('/') + 1)..]).Replace(".ics", "");

    private static bool Has(string ics, string uid) => ics.Replace("\r\n ", "").Contains($"UID:{uid}");

    public Task<CalDavResource?> FindEventAsync(CalDavAccount account, string calendarUrl, string uid, CancellationToken ct = default) =>
        Run(() =>
        {
            lock (_lock)
            {
                Check(account);
                var ics = _resources.GetValueOrDefault(calendarUrl)?.FirstOrDefault(r => Has(r, uid));
                return ics is null ? null : new CalDavResource(calendarUrl + Uri.EscapeDataString(uid) + ".ics", "\"v1\"", ics);
            }
        });

    public Task PutEventAsync(CalDavAccount account, string resourceUrl, string data, string? etag, bool isNew,
        CancellationToken ct = default) =>
        Run(() =>
        {
            lock (_lock)
            {
                Check(account);
                if (WriteFailure is not null) throw WriteFailure;
                var calendar = CalendarOf(resourceUrl);
                var uid = UidOf(resourceUrl);
                var list = _resources.TryGetValue(calendar, out var known) ? known : _resources[calendar] = new List<string>();
                var at = list.FindIndex(r => Has(r, uid));
                if (isNew && at >= 0) throw new CalDavException(CalDavError.Conflict, "exists") { Status = 412 };
                if (at >= 0) list[at] = data; else list.Add(data);
                _ctags[calendar] = Guid.NewGuid().ToString("N");
                return true;
            }
        });

    public Task DeleteEventAsync(CalDavAccount account, string resourceUrl, string? etag, CancellationToken ct = default) =>
        Run(() =>
        {
            lock (_lock)
            {
                Check(account);
                if (WriteFailure is not null) throw WriteFailure;
                var calendar = CalendarOf(resourceUrl);
                _resources.GetValueOrDefault(calendar)?.RemoveAll(r => Has(r, UidOf(resourceUrl)));
                _ctags[calendar] = Guid.NewGuid().ToString("N");
                return true;
            }
        });
}
