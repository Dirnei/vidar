using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Akka.Actor;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using Vidar.Core.Messages;
using Vidar.Core.Sharding;
using Vidar.Core.Wire;

namespace Vidar.Communication.CalDav.Tests;

/// <summary>Stands in for the device twins: keeps everything it is told, in order.</summary>
public sealed class Recorder : ReceiveActor
{
    public Recorder(ConcurrentQueue<object> received) => ReceiveAny(received.Enqueue);
}

// One calendar with a fake account: what it reads and when, the values it reports, and the events
// resource. The worker's zone is Vienna; the fixtures lie in the week of Monday 7 December 2026.
public sealed class CalDavCalendarActorTests : TestKit
{
    private const string Url = "https://cloud.example.com/remote.php/dav/calendars/anna/personal/";
    private static readonly TimeSpan Never = TimeSpan.FromHours(1);
    private static readonly TimeSpan Often = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    // Tuesday 8 December, 10:30 in Vienna: the dentist's appointment (10:00 to 11:00) is running.
    private static readonly DateTimeOffset DuringDentist = Fixture.Utc(2026, 12, 8, 9, 30);
    private static readonly DateTimeOffset WindowFrom = Fixture.Utc(2026, 12, 7, 23);

    private static readonly CalDavAccount Account = new(new Uri("https://cloud.example.com/"), "anna", "app-password");

    private readonly FakeCalDav _server = new();
    private readonly ConcurrentQueue<object> _twin = new();
    private readonly Guid _deviceId = Guid.NewGuid();
    private readonly TestProbe _bridge;

    public CalDavCalendarActorTests()
    {
        ActorRegistry.For(Sys).Register<DeviceTwinRegion>(Sys.ActorOf(Props.Create(() => new Recorder(_twin))));
        _bridge = CreateTestProbe();
        _server.Set(Url, "tag-1", Fixture.Event("single.ics"), Fixture.Event("weekly.ics"), Fixture.Event("allday-series.ics"));
    }

    private IActorRef Calendar(TimeProvider clock, TimeSpan? pollInterval = null, bool configure = true)
    {
        var calendar = _bridge.ChildActorOf(CalDavCalendarActor.Props(
            new CalDavCalendarConfig(Url, _deviceId, "Personal"), _server, clock, pollInterval ?? Never));
        if (configure) calendar.Tell(new CalDavCalendarActor.Configure(Account));
        return calendar;
    }

    private IActorRef LoadedCalendar(TimeProvider clock, TimeSpan? pollInterval = null)
    {
        var calendar = Calendar(clock, pollInterval);
        _bridge.ExpectMsg<CalDavCalendarActor.CalendarRead>(Wait);
        return calendar;
    }

    // The value reported last for a capability, or null while there is none.
    private CapabilityValue? Value(string key) =>
        _twin.OfType<DeviceStateUpdate>().LastOrDefault(u => u.CapabilityKey == key)?.Value;

    private void AwaitValue(string key, CapabilityValue expected) =>
        AwaitAssert(() => Assert.Equal(expected, Value(key)), Wait);

    private object? LastHealth() => _twin.LastOrDefault(m => m is DeviceHealthy or DeviceUnhealthy);

    private DeviceResourceResult Events(IActorRef calendar, string path, string method = "GET")
    {
        calendar.Tell(new DeviceResourceRequest(Url, method, path), TestActor);
        return ExpectMsg<DeviceResourceResult>(Wait);
    }

    private static List<string> Titles(DeviceResourceResult result)
    {
        Assert.Equal(200, result.Status);
        Assert.Equal("application/json", result.ContentType);
        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(result.Body!));
        return doc.RootElement.EnumerateArray().Select(e => e.GetProperty("title").GetString()!).ToList();
    }

    // ── Values ──────────────────────────────────────────────────────────────

    [Fact]
    public void The_four_values_are_reported_after_the_first_read()
    {
        LoadedCalendar(new FakeClock(DuringDentist));

        AwaitValue("event_active", true);
        AwaitValue("next_event", "Team sync");
        AwaitValue("next_start", "2026-12-14T08:00:00Z");
        // The dentist and the all-day "Bins out".
        AwaitValue("events_today", 2);
        Assert.All(_twin.OfType<DeviceStateUpdate>(), u => Assert.Equal(_deviceId, u.DeviceId));
        Assert.IsType<DeviceHealthy>(LastHealth());
    }

    [Fact]
    public void The_window_is_today_and_the_31_days_after_it()
    {
        LoadedCalendar(new FakeClock(DuringDentist));

        Assert.Equal((WindowFrom, WindowFrom.AddDays(31)), Assert.Single(_server.Queries));
    }

    [Fact]
    public void Nothing_ahead_reports_empty_next_values()
    {
        _server.Set(Url, "tag-1");

        LoadedCalendar(new FakeClock(DuringDentist));

        AwaitValue("event_active", false);
        AwaitValue("next_event", "");
        AwaitValue("next_start", "");
        AwaitValue("events_today", 0);
    }

    [Fact]
    public void Running_flips_when_the_event_starts_without_asking_the_server()
    {
        // The dentist's appointment starts at 09:00 UTC; the calendar is only read once.
        LoadedCalendar(new RunningClock(Fixture.Utc(2026, 12, 8, 9) - TimeSpan.FromMilliseconds(800)));

        AwaitValue("event_active", false);
        AwaitValue("next_event", "Dentist");

        AwaitValue("event_active", true);
        AwaitValue("next_event", "Team sync");
        Assert.Single(_server.Queries);
        Assert.Equal(1, _server.CTagRequests);
    }

    // ── Reading ─────────────────────────────────────────────────────────────

    [Fact]
    public void An_unchanged_tag_skips_the_report()
    {
        LoadedCalendar(new FakeClock(DuringDentist), Often);

        AwaitAssert(() => Assert.True(_server.CTagRequests >= 4), Wait);
        Assert.Single(_server.Queries);
    }

    [Fact]
    public void A_changed_tag_reads_the_calendar_again()
    {
        LoadedCalendar(new FakeClock(DuringDentist), Often);
        AwaitValue("events_today", 2);

        _server.Set(Url, "tag-2", Fixture.Event("weekly.ics"));

        AwaitValue("events_today", 0);
        AwaitValue("event_active", false);
        Assert.Equal(2, _server.Queries.Count);
    }

    [Fact]
    public void A_server_without_tags_is_read_every_time()
    {
        _server.Set(Url, null, Fixture.Event("single.ics"));

        LoadedCalendar(new FakeClock(DuringDentist), Often);

        AwaitAssert(() => Assert.True(_server.Queries.Count >= 3), Wait);
    }

    [Fact]
    public void A_new_day_reads_the_calendar_again_whatever_the_tag_says()
    {
        var clock = new FakeClock(DuringDentist);
        LoadedCalendar(clock, Often);
        AwaitValue("events_today", 2);

        clock.Now = DuringDentist.AddDays(1);

        AwaitAssert(() => Assert.Equal(2, _server.Queries.Count), Wait);
        Assert.Equal(WindowFrom.AddDays(1), _server.Queries[1].From);
        AwaitValue("events_today", 0);
    }

    // ── Events resource ─────────────────────────────────────────────────────

    [Fact]
    public void Events_inside_the_window_are_served_from_memory()
    {
        var calendar = LoadedCalendar(new FakeClock(DuringDentist));

        // The three local days from today.
        var result = Events(calendar, "events/2026-12-07T23:00:00.000Z/2026-12-10T23:00:00.000Z");

        Assert.Equal(new[] { "Bins out", "Dentist" }, Titles(result));
        Assert.Single(_server.Queries);
    }

    [Fact]
    public void A_weekly_event_is_listed_once_in_seven_days()
    {
        var calendar = LoadedCalendar(new FakeClock(DuringDentist));

        var titles = Titles(Events(calendar, "events/2026-12-13T23:00:00Z/2026-12-20T23:00:00Z"));

        Assert.Single(titles, t => t == "Team sync");
    }

    [Fact]
    public void Events_outside_the_window_are_read_from_the_server_for_that_request()
    {
        var calendar = LoadedCalendar(new FakeClock(DuringDentist));

        var result = Events(calendar, "events/2026-11-01T23:00:00Z/2026-11-08T23:00:00Z");

        // The first occurrence of the weekly event (Monday 2 November).
        Assert.Equal(new[] { "Team sync" }, Titles(result));
        Assert.Equal(2, _server.Queries.Count);
        Assert.Equal((Fixture.Utc(2026, 11, 1, 23), Fixture.Utc(2026, 11, 8, 23)), _server.Queries[1]);
        // The window is still today's.
        Assert.Equal(new[] { "Bins out", "Dentist" },
            Titles(Events(calendar, "events/2026-12-07T23:00:00Z/2026-12-08T23:00:00Z")));
        Assert.Equal(2, _server.Queries.Count);
    }

    [Fact]
    public void A_range_of_more_than_31_days_is_refused()
    {
        var calendar = LoadedCalendar(new FakeClock(DuringDentist));

        var result = Events(calendar, "events/2026-12-07T23:00:00Z/2027-01-08T23:00:00Z");

        Assert.Equal(400, result.Status);
        Assert.Contains("31 days", result.Message);
        Assert.Single(_server.Queries);
    }

    [Fact]
    public void Other_requests_are_refused_with_the_fitting_status()
    {
        var calendar = LoadedCalendar(new FakeClock(DuringDentist));

        Assert.Equal(400, Events(calendar, "events/only-two").Status);
        Assert.Equal(400, Events(calendar, "events/soon/later").Status);
        Assert.Equal(404, Events(calendar, "tasks").Status);
        Assert.Equal(405, Events(calendar, "events/2026-12-07T23:00:00Z/2026-12-08T23:00:00Z", "POST").Status);
    }

    [Fact]
    public void Without_an_account_events_are_unavailable()
    {
        var calendar = Calendar(new FakeClock(DuringDentist), configure: false);

        Assert.Equal(503, Events(calendar, "events/2026-12-07T23:00:00Z/2026-12-08T23:00:00Z").Status);
    }

    // ── Server problems ─────────────────────────────────────────────────────

    [Fact]
    public void An_unreachable_server_marks_the_calendar_and_keeps_what_was_read()
    {
        var calendar = LoadedCalendar(new FakeClock(DuringDentist), Often);
        AwaitValue("events_today", 2);

        _server.Failure = new CalDavException(CalDavError.Unreachable, "cloud.example.com could not be reached");

        var failed = _bridge.FishForMessage<CalDavCalendarActor.CalendarFailed>(_ => true, Wait);
        Assert.Equal(CalDavError.Unreachable, failed.Error);
        AwaitAssert(() => Assert.IsType<DeviceUnhealthy>(LastHealth()), Wait);
        Assert.Contains("could not be reached", ((DeviceUnhealthy)LastHealth()!).Reason);

        // Still answering from the window; outside it there is nobody to ask.
        Assert.Equal(new[] { "Bins out", "Dentist" },
            Titles(Events(calendar, "events/2026-12-07T23:00:00Z/2026-12-08T23:00:00Z")));
        Assert.Equal(502, Events(calendar, "events/2026-11-01T23:00:00Z/2026-11-08T23:00:00Z").Status);

        _server.Failure = null;

        _bridge.FishForMessage<CalDavCalendarActor.CalendarRead>(_ => true, Wait);
        AwaitAssert(() => Assert.IsType<DeviceHealthy>(LastHealth()), Wait);
    }

    [Fact]
    public void A_value_from_memory_does_not_make_an_unreachable_calendar_look_reachable()
    {
        // The dentist's appointment starts in a moment; by then the server is gone.
        LoadedCalendar(new RunningClock(Fixture.Utc(2026, 12, 8, 9) - TimeSpan.FromMilliseconds(1200)), Often);
        _server.Failure = new CalDavException(CalDavError.Unreachable, "cloud.example.com could not be reached");
        AwaitAssert(() => Assert.IsType<DeviceUnhealthy>(LastHealth()), Wait);

        AwaitValue("event_active", true);

        // The host takes a value as a sign of life, so the calendar says once more that it is not.
        AwaitAssert(() =>
        {
            var all = _twin.ToList();
            var flipped = all.FindLastIndex(m => m is DeviceStateUpdate { CapabilityKey: "event_active" });
            Assert.Contains(all.Skip(flipped), m => m is DeviceUnhealthy);
            Assert.DoesNotContain(all.Skip(flipped), m => m is DeviceHealthy);
        }, Wait);
    }

    [Fact]
    public void Rejected_credentials_are_not_offered_again_until_the_bridge_says_so()
    {
        var calendar = LoadedCalendar(new FakeClock(DuringDentist), Often);

        _server.Password = "changed-on-the-server";

        var failed = _bridge.FishForMessage<CalDavCalendarActor.CalendarFailed>(_ => true, Wait);
        Assert.Equal(CalDavError.Rejected, failed.Error);
        var asked = _server.CTagRequests;
        ExpectNoMsg(TimeSpan.FromMilliseconds(500));
        Assert.Equal(asked, _server.CTagRequests);

        _server.Password = Account.Password;
        calendar.Tell(CalDavCalendarActor.Resume.Instance);

        _bridge.FishForMessage<CalDavCalendarActor.CalendarRead>(_ => true, Wait);
        AwaitAssert(() => Assert.IsType<DeviceHealthy>(LastHealth()), Wait);
    }

    [Fact]
    public void A_new_account_reads_the_calendar_again()
    {
        var calendar = LoadedCalendar(new FakeClock(DuringDentist));
        _server.Password = "new-app-password";

        calendar.Tell(new CalDavCalendarActor.Configure(Account with { Password = "new-app-password" }));

        _bridge.ExpectMsg<CalDavCalendarActor.CalendarRead>(Wait);
        Assert.Equal(2, _server.Queries.Count);
    }

    // ── Writing ─────────────────────────────────────────────────────────────

    private static string Segment(string id) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(id)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private DeviceResourceResult Send(IActorRef calendar, string method, string path, string? json = null)
    {
        calendar.Tell(new DeviceResourceRequest(Url, method, path,
            json is null ? null : System.Text.Encoding.UTF8.GetBytes(json), "application/json"), TestActor);
        return ExpectMsg<DeviceResourceResult>(Wait);
    }

    private string Json(DeviceResourceResult result) => System.Text.Encoding.UTF8.GetString(result.Body!);

    [Fact]
    public void An_added_event_is_stored_and_shows_in_the_next_read()
    {
        var calendar = LoadedCalendar(new FakeClock(DuringDentist));

        var added = Send(calendar, "POST", "events",
            """{"title":"Dinner","start":"2026-12-09T18:00:00Z","end":"2026-12-09T20:00:00Z","location":"Home"}""");

        Assert.Equal(201, added.Status);
        Assert.Contains(_server.ResourcesOf(Url), r => r.Contains("SUMMARY:Dinner") && r.Contains("LOCATION:Home"));
        // Answered from the window, which was read again before the answer.
        var listed = Json(Events(calendar, "events/2026-12-09T00:00:00Z/2026-12-10T00:00:00Z"));
        Assert.Contains("\"title\":\"Dinner\"", listed);
    }

    [Fact]
    public void An_added_event_today_moves_the_values()
    {
        var calendar = LoadedCalendar(new FakeClock(DuringDentist));
        AwaitAssert(() => Assert.NotNull(Value("events_today")), Wait);
        var before = Convert.ToInt32(Value("events_today")!.ToObject());

        Send(calendar, "POST", "events", """{"title":"Call","start":"2026-12-08T15:00:00Z","end":"2026-12-08T15:30:00Z"}""");

        AwaitValue("events_today", before + 1);
    }

    [Fact]
    public void A_changed_event_keeps_its_identity()
    {
        var calendar = LoadedCalendar(new FakeClock(DuringDentist));

        var changed = Send(calendar, "POST", "events/" + Segment("dentist-1#2026-12-08T09:00:00Z"),
            """{"title":"Dentist (moved)","start":"2026-12-08T13:00:00Z","end":"2026-12-08T14:00:00Z"}""");

        Assert.Equal(200, changed.Status);
        var stored = Assert.Single(_server.ResourcesOf(Url), r => r.Contains("UID:dentist-1"));
        Assert.Contains("SUMMARY:Dentist (moved)", stored);
        Assert.Contains("DTSTART:20261208T130000Z", stored);
        Assert.Contains("\"id\":\"dentist-1#2026-12-08T13:00:00Z\"",
            Json(Events(calendar, "events/2026-12-08T00:00:00Z/2026-12-09T00:00:00Z")));
    }

    [Fact]
    public void A_removed_event_is_gone()
    {
        var calendar = LoadedCalendar(new FakeClock(DuringDentist));

        var removed = Send(calendar, "DELETE", "events/" + Segment("dentist-1#2026-12-08T09:00:00Z"));

        Assert.Equal(200, removed.Status);
        Assert.DoesNotContain(_server.ResourcesOf(Url), r => r.Contains("UID:dentist-1"));
        AwaitValue("event_active", false);
    }

    [Fact]
    public void A_repeating_event_cannot_be_changed_here_but_can_be_removed()
    {
        var calendar = LoadedCalendar(new FakeClock(DuringDentist));
        const string uid = "weekly-1";
        var weekly = _server.ResourcesOf(Url).Single(r => r.Contains("UID:" + uid));

        var changed = Send(calendar, "POST", "events/" + Segment(uid + "#2026-12-09T08:00:00Z"),
            """{"title":"x","start":"2026-12-09T08:00:00Z","end":"2026-12-09T09:00:00Z"}""");
        Assert.Equal(409, changed.Status);
        Assert.Contains("repeats", changed.Message);
        Assert.Contains(weekly, _server.ResourcesOf(Url));

        Assert.Equal(200, Send(calendar, "DELETE", "events/" + Segment(uid + "#2026-12-09T08:00:00Z")).Status);
        Assert.DoesNotContain(weekly, _server.ResourcesOf(Url));
    }

    [Fact]
    public void Writes_that_cannot_be_done_say_why()
    {
        var calendar = LoadedCalendar(new FakeClock(DuringDentist));

        Assert.Equal(400, Send(calendar, "POST", "events", """{"start":"2026-12-09T18:00:00Z","end":"2026-12-09T20:00:00Z"}""").Status);
        Assert.Equal(404, Send(calendar, "DELETE", "events/" + Segment("nobody#2026-12-08T09:00:00Z")).Status);
        Assert.Equal(400, Send(calendar, "DELETE", "events/%%%").Status);

        _server.WriteFailure = new CalDavException(CalDavError.Conflict, "changed") { Status = 412 };
        var conflict = Send(calendar, "POST", "events/" + Segment("dentist-1#2026-12-08T09:00:00Z"),
            """{"title":"x","start":"2026-12-08T13:00:00Z","end":"2026-12-08T14:00:00Z"}""");
        Assert.Equal(409, conflict.Status);
        Assert.Contains("changed elsewhere", conflict.Message);

        _server.WriteFailure = new CalDavException(CalDavError.Failed, "The server does not allow changes to this calendar") { Status = 403 };
        Assert.Equal(403, Send(calendar, "POST", "events", """{"title":"x","start":"2026-12-09T18:00:00Z","end":"2026-12-09T20:00:00Z"}""").Status);
    }

    [Fact]
    public void Without_an_account_nothing_can_be_written()
    {
        var calendar = Calendar(new FakeClock(DuringDentist), configure: false);

        Assert.Equal(503, Send(calendar, "POST", "events", """{"title":"x","start":"2026-12-09T18:00:00Z","end":"2026-12-09T20:00:00Z"}""").Status);
    }
}
