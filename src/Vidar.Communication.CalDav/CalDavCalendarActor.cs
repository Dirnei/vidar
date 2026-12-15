using Akka.Actor;
using Akka.Event;
using Akka.Hosting;
using Vidar.Core.Messages;
using Vidar.Core.Sharding;
using Vidar.Core.Wire;

namespace Vidar.Communication.CalDav;

/// <summary>What never changes about a calendar while its actor lives.</summary>
public sealed record CalDavCalendarConfig(string Url, Guid DeviceId, string Name);

// One actor per accepted calendar. It keeps the occurrences of a window (today and the 31 days
// after it) in memory, reads them again every few minutes, and derives the device's four values
// from them. "An event is running" has to flip on the minute, so the values are also derived on a
// timer set to the next moment they can change, without asking the server.
//
// While the server does not answer, the window read last stays: the values keep following the
// clock and the events resource keeps answering from it.
//
// Events can also be added, changed and removed through the events resource. A write is followed
// by a read of the window before it is answered, so whoever asked sees it at once.
//
// All I/O runs off the actor thread and comes back as a message (PipeTo).
public sealed class CalDavCalendarActor : ReceiveActor, IWithTimers
{
    public ITimerScheduler Timers { get; set; } = null!;

    /// <summary>How many days after today the window holds.</summary>
    public const int WindowDays = 31;

    // The derive timer is only a hint for when to look at the clock again: never a busy loop when
    // it fires a moment early, never a wait so long that a missed change stays unnoticed.
    private static readonly TimeSpan MinDeriveDelay = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan MaxDeriveDelay = TimeSpan.FromHours(1);

    /// <summary>Bridge → calendar: the account to read with; null while there is none.</summary>
    public sealed record Configure(CalDavAccount? Account);

    /// <summary>Bridge → calendar: the server answers again, read now.</summary>
    public sealed class Resume
    {
        public static readonly Resume Instance = new();
    }

    /// <summary>Calendar → bridge: the calendar was read.</summary>
    public sealed record CalendarRead(string Url);

    /// <summary>Calendar → bridge: the calendar could not be read.</summary>
    public sealed record CalendarFailed(string Url, CalDavError Error, string Message);

    private sealed class PollTick { public static readonly PollTick Instance = new(); }
    private sealed class DeriveTick { public static readonly DeriveTick Instance = new(); }
    private sealed record Polled(CalDavAccount Account, string? CTag, CalendarExpansion? Expansion,
        DateTimeOffset From, DateTimeOffset To);
    private sealed record PollFailed(CalDavAccount Account, CalDavException Error);
    // The answer to a write, and the window as it is after it (null when nothing was written).
    private sealed record Written(CalDavAccount Account, IActorRef ReplyTo, DeviceResourceResult Result,
        string? CTag, CalendarExpansion? Expansion, DateTimeOffset From, DateTimeOffset To);

    private readonly ILoggingAdapter _log = Context.GetLogger();
    private readonly CalDavCalendarConfig _cfg;
    private readonly ICalDavClient _client;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _pollInterval;
    private readonly IActorRef? _shardProxy;

    private CalDavAccount? _account;
    private bool _polling;
    // Credentials the server refused are not offered again every few minutes (servers answer
    // repeated failures by locking the address out); the bridge says when to go on.
    private bool _paused;

    private IReadOnlyList<CalendarOccurrence> _window = Array.Empty<CalendarOccurrence>();
    private DateTimeOffset _windowFrom;
    private DateTimeOffset _windowTo;
    private bool _loaded;
    private string? _ctag;

    private readonly Dictionary<string, CapabilityValue> _reported = new();
    private bool? _reachable;
    private string? _unreachableReason;
    private bool _valueSinceHealth;

    public static Props Props(CalDavCalendarConfig cfg, ICalDavClient client, TimeProvider clock, TimeSpan pollInterval) =>
        Akka.Actor.Props.Create(() => new CalDavCalendarActor(cfg, client, clock, pollInterval));

    public CalDavCalendarActor(CalDavCalendarConfig cfg, ICalDavClient client, TimeProvider clock, TimeSpan pollInterval)
    {
        _cfg = cfg;
        _client = client;
        _clock = clock;
        _pollInterval = pollInterval;
        ActorRegistry.For(Context.System).TryGet<DeviceTwinRegion>(out _shardProxy);

        Receive<Configure>(OnConfigure);
        Receive<Resume>(_ =>
        {
            _paused = false;
            Poll();
        });
        Receive<PollTick>(_ =>
        {
            if (!_paused) Poll();
        });
        Receive<Polled>(OnPolled);
        Receive<PollFailed>(OnPollFailed);
        Receive<Written>(OnWritten);
        Receive<DeriveTick>(_ => DeriveValues());
        Receive<DeviceResourceRequest>(OnResource);
    }

    // ── Reading ─────────────────────────────────────────────────────────────

    private void OnConfigure(Configure m)
    {
        if (m.Account == _account) return;
        _account = m.Account;
        _paused = false;
        // An answer still on its way belongs to the account before and will be dropped.
        _polling = false;
        // Another account may know the calendar under another tag.
        _ctag = null;
        Timers.Cancel("poll");
        if (_account is null) return;
        Poll();
        Timers.StartPeriodicTimer("poll", PollTick.Instance, _pollInterval, _pollInterval);
    }

    private void Poll()
    {
        if (_account is not { } account || _polling) return;
        _polling = true;

        var local = _clock.LocalTimeZone;
        var from = CalendarValuesDerivation.Today(_clock.GetUtcNow(), local).Start;
        var to = from.AddDays(WindowDays);
        // The tag only says "nothing changed in the calendar": a window that has moved on to
        // another day has to be read whatever the tag says.
        var known = _loaded && from == _windowFrom ? _ctag : null;

        ReadAsync(_client, account, _cfg.Url, known, from, to, local).PipeTo(Self,
            success: read => new Polled(account, read.CTag, read.Expansion, from, to),
            failure: ex => new PollFailed(account, AsCalDavError(ex)));
    }

    // Runs off the actor thread and touches nothing of the actor. A null expansion means the
    // tag is the known one and nothing was read.
    private static async Task<(string? CTag, CalendarExpansion? Expansion)> ReadAsync(ICalDavClient client,
        CalDavAccount account, string url, string? knownCTag, DateTimeOffset from, DateTimeOffset to, TimeZoneInfo local)
    {
        var ctag = await client.GetCTagAsync(account, url);
        if (ctag is not null && ctag == knownCTag) return (ctag, null);
        var resources = await client.QueryEventsAsync(account, url, from, to);
        return (ctag, CalendarExpander.Expand(resources, from, to, local));
    }

    private void OnPolled(Polled m)
    {
        if (m.Account != _account) return;
        _polling = false;
        if (m.Expansion is { } expansion)
        {
            _window = expansion.Occurrences;
            _windowFrom = m.From;
            _windowTo = m.To;
            _loaded = true;
            _ctag = m.CTag;
            if (expansion.Unreadable > 0)
                _log.Warning("Calendar {Name}: {Count} entries could not be read and are left out",
                    _cfg.Name, expansion.Unreadable);
        }
        ReportHealth(true, null);
        DeriveValues();
        Context.Parent.Tell(new CalendarRead(_cfg.Url));
    }

    private void OnPollFailed(PollFailed m)
    {
        if (m.Account != _account) return;
        _polling = false;
        _paused = m.Error.Error == CalDavError.Rejected;
        _log.Warning("Calendar {Name} could not be read: {Reason}", _cfg.Name, m.Error.Message);
        ReportHealth(false, m.Error.Message);
        Context.Parent.Tell(new CalendarFailed(_cfg.Url, m.Error.Error, m.Error.Message));
    }

    private static CalDavException AsCalDavError(Exception ex)
    {
        var inner = ex is AggregateException { InnerException: { } first } ? first : ex;
        return inner as CalDavException ?? new CalDavException(CalDavError.Failed, inner.Message);
    }

    // ── Values ──────────────────────────────────────────────────────────────

    private void DeriveValues()
    {
        if (!_loaded) return;
        var now = _clock.GetUtcNow();
        var local = _clock.LocalTimeZone;
        var values = CalendarValuesDerivation.Derive(_window, now, local);
        Report(CalendarValuesDerivation.EventActiveKey, values.EventActive);
        Report(CalendarValuesDerivation.NextEventKey, values.NextEvent);
        Report(CalendarValuesDerivation.NextStartKey, values.NextStart);
        Report(CalendarValuesDerivation.EventsTodayKey, values.EventsToday);
        // The host takes any value as a sign of life; a calendar still read from memory is not.
        if (_reachable == false) ReportHealth(false, _unreachableReason);

        var wait = CalendarValuesDerivation.NextChange(_window, now, local) - now;
        Timers.StartSingleTimer("derive", DeriveTick.Instance,
            wait < MinDeriveDelay ? MinDeriveDelay : wait > MaxDeriveDelay ? MaxDeriveDelay : wait);
    }

    private void Report(string key, CapabilityValue value)
    {
        if (_reported.TryGetValue(key, out var last) && last == value) return;
        _reported[key] = value;
        _valueSinceHealth = true;
        _shardProxy?.Tell(new DeviceStateUpdate(_cfg.DeviceId, key, value));
    }

    // Edge-triggered, except that the host clears a device's unhealth on every value it gets: an
    // unreachable calendar is reported again after one.
    private void ReportHealth(bool reachable, string? reason)
    {
        if (_reachable == reachable && (reachable || !_valueSinceHealth)) return;
        _reachable = reachable;
        _unreachableReason = reason;
        _valueSinceHealth = false;
        _shardProxy?.Tell(reachable
            ? new DeviceHealthy(_cfg.DeviceId)
            : new DeviceUnhealthy(_cfg.DeviceId, reason ?? "unreachable"));
    }

    // ── Events resource ─────────────────────────────────────────────────────

    // events/<from>/<to>   GET     the events that touch the range
    // events               POST    add an event
    // events/<id>          POST    change an event; DELETE removes it (<id> as base64url)
    private void OnResource(DeviceResourceRequest request)
    {
        var segments = request.Path.Trim('/').Split('/');
        if (segments[0] != CalendarEventsResource.Name)
        {
            Sender.Tell(DeviceResourceResult.Error(404, "A calendar has no such resource"));
            return;
        }
        var method = request.Method.ToUpperInvariant();
        if (method == "GET") ReadEvents(request);
        else if (method == "POST" && segments.Length == 1) Write(request, null);
        else if (method is "POST" or "DELETE" && segments.Length == 2)
        {
            if (CalendarEventsResource.UidOfSegment(segments[1]) is { } uid) Write(request, uid);
            else Sender.Tell(DeviceResourceResult.Error(400, "That is no event of this calendar"));
        }
        else Sender.Tell(DeviceResourceResult.Error(405, "Events are read by range, added to events, and changed or removed by id"));
    }

    private void Write(DeviceResourceRequest request, string? uid)
    {
        if (_account is not { } account)
        {
            Sender.Tell(DeviceResourceResult.Error(503, "Not signed in to the CalDAV account"));
            return;
        }
        var delete = request.Method.Equals("DELETE", StringComparison.OrdinalIgnoreCase);
        CalendarEventInput? input = null;
        if (!delete)
        {
            input = CalendarEventInput.Parse(request.Body, out var error);
            if (input is null)
            {
                Sender.Tell(DeviceResourceResult.Error(400, error));
                return;
            }
        }

        var local = _clock.LocalTimeZone;
        var now = _clock.GetUtcNow();
        var from = CalendarValuesDerivation.Today(now, local).Start;
        var to = from.AddDays(WindowDays);
        var replyTo = Sender;
        WriteAsync(_client, account, _cfg.Url, uid, input, now, from, to, local).PipeTo(Self,
            success: done => new Written(account, replyTo, done.Result, done.CTag, done.Expansion, from, to),
            failure: ex => new Written(account, replyTo, AsResult(AsCalDavError(ex)), null, null, from, to));
    }

    // Runs off the actor thread and touches nothing of the actor.
    private static async Task<(DeviceResourceResult Result, string? CTag, CalendarExpansion? Expansion)> WriteAsync(
        ICalDavClient client, CalDavAccount account, string calendarUrl, string? uid, CalendarEventInput? input,
        DateTimeOffset now, DateTimeOffset from, DateTimeOffset to, TimeZoneInfo local)
    {
        DeviceResourceResult result;
        if (uid is null)
        {
            var newUid = CalendarEventWriter.NewUid();
            var address = (calendarUrl.EndsWith('/') ? calendarUrl : calendarUrl + "/") + Uri.EscapeDataString(newUid) + ".ics";
            await client.PutEventAsync(account, address, CalendarEventWriter.Create(newUid, input!, now), null, isNew: true);
            result = DeviceResourceResult.Json("{}", 201);
        }
        else
        {
            if (await client.FindEventAsync(account, calendarUrl, uid) is not { } resource)
                return (DeviceResourceResult.Error(404, "This event is not in the calendar any more"), null, null);
            if (input is null)
            {
                // Removing an event that repeats removes every repetition: they are one entry.
                await client.DeleteEventAsync(account, resource.Url, resource.ETag);
            }
            else
            {
                if (CalendarEventWriter.IsRecurring(resource.Data))
                    return (DeviceResourceResult.Error(409, "An event that repeats is changed in the calendar app"), null, null);
                await client.PutEventAsync(account, resource.Url, CalendarEventWriter.Update(resource.Data, input, now),
                    resource.ETag, isNew: false);
            }
            result = DeviceResourceResult.Json("{}");
        }

        var ctag = await client.GetCTagAsync(account, calendarUrl);
        var resources = await client.QueryEventsAsync(account, calendarUrl, from, to);
        return (result, ctag, CalendarExpander.Expand(resources, from, to, local));
    }

    private static DeviceResourceResult AsResult(CalDavException error) => error.Error switch
    {
        CalDavError.Conflict => DeviceResourceResult.Error(409, "The event was changed elsewhere in the meantime. Reload and try again."),
        _ when error.Status == 403 => DeviceResourceResult.Error(403, error.Message),
        _ => DeviceResourceResult.Error(502, error.Message),
    };

    private void OnWritten(Written m)
    {
        if (m.Account == _account && m.Expansion is { } expansion)
        {
            _window = expansion.Occurrences;
            _windowFrom = m.From;
            _windowTo = m.To;
            _loaded = true;
            _ctag = m.CTag;
            ReportHealth(true, null);
            DeriveValues();
        }
        m.ReplyTo.Tell(m.Result);
    }

    private void ReadEvents(DeviceResourceRequest request)
    {
        var range = CalendarEventsResource.ParseRange(request.Path);
        if (!range.IsValid)
        {
            Sender.Tell(DeviceResourceResult.Error(range.Status, range.Error!));
            return;
        }

        if (_loaded && range.From >= _windowFrom && range.To <= _windowTo)
        {
            Sender.Tell(DeviceResourceResult.Json(
                CalendarEventsResource.ToJson(_window.Where(o => o.Overlaps(range.From, range.To)))));
            return;
        }
        if (_account is not { } account)
        {
            Sender.Tell(DeviceResourceResult.Error(503, "Not signed in to the CalDAV account"));
            return;
        }

        // Outside the window (or before the first read): asked of the server for this request
        // alone, and not kept.
        ReadRangeAsync(_client, account, _cfg.Url, range.From, range.To, _clock.LocalTimeZone).PipeTo(Sender,
            success: json => DeviceResourceResult.Json(json),
            failure: ex => DeviceResourceResult.Error(502, AsCalDavError(ex).Message));
    }

    private static async Task<string> ReadRangeAsync(ICalDavClient client, CalDavAccount account, string url,
        DateTimeOffset from, DateTimeOffset to, TimeZoneInfo local)
    {
        var resources = await client.QueryEventsAsync(account, url, from, to);
        return CalendarEventsResource.ToJson(CalendarExpander.Expand(resources, from, to, local).Occurrences);
    }
}
