using System.Collections.Concurrent;
using System.Text;
using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;
using Vidar.Core.Wire;

namespace Vidar.Communication.CalDav.Tests;

// The bridge with a fake account: signing in, which calendars are offered, what an accepted
// calendar does, and what the application card says while the server has a problem.
public sealed class CalDavBridgeActorTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://CalDavBridgeActorTests@127.0.0.1:2572""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    private const string Server = "https://cloud.example.com/";
    private const string Personal = Server + "remote.php/dav/calendars/anna/personal/";
    private const string Family = Server + "remote.php/dav/calendars/anna/family/";
    private const string Shifts = Server + "remote.php/dav/calendars/anna/shifts/";
    private const string Password = "app-password";

    private static readonly TimeSpan Never = TimeSpan.FromHours(1);
    private static readonly TimeSpan Often = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private static readonly CalDavBridgeTimings Quiet = new(
        AnnounceDelay: Never, DiscoveryInterval: Never, RetryInterval: Never, PollInterval: Never);

    private readonly FakeCalDav _server = new();
    private readonly FakeClock _clock = new(Fixture.Utc(2026, 12, 8, 9, 30));
    private readonly ConcurrentQueue<object> _twin = new();
    private readonly TestProbe _registry;
    private readonly TestProbe _discovered;
    private readonly TestProbe _status;

    public CalDavBridgeActorTests() : base(TestConfig, "CalDavBridgeActorTests")
    {
        _registry = CreateTestProbe();
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(_registry);
        registry.Register<DeviceTwinRegion>(Sys.ActorOf(Props.Create(() => new Recorder(_twin))));
        _discovered = Subscribe("device-discovered");
        _status = Subscribe("application-status");

        _server.Calendars = new List<CalDavCalendar>
        {
            new(Personal, "Personal", "#0082C9", "tag-1"),
            new(Family, "Family", "#E9967A", "tag-1"),
            new(Shifts, "Shifts", null, "tag-1"),
        };
        _server.Set(Personal, "tag-1", Fixture.Event("single.ics"), Fixture.Event("weekly.ics"));
    }

    private TestProbe Subscribe(string topic)
    {
        var probe = CreateTestProbe();
        DistributedPubSub.Get(Sys).Mediator.Tell(new Subscribe(topic, probe), probe);
        probe.ExpectMsg<SubscribeAck>();
        return probe;
    }

    private const string Work = "https://dav.work.example/";
    private const string Projects = Work + "calendars/ben/projects/";

    private static readonly StoredCalDavAccount Anna = new("a1", new CalDavAccount(new Uri(Server), "anna", Password));
    private static readonly StoredCalDavAccount Ben = new("b2", new CalDavAccount(new Uri(Work), "ben", "ben-password"));

    private static Dictionary<string, string> Stored(params StoredCalDavAccount[] accounts) => new()
    {
        ["accounts"] = CalDavAccounts.ToJson(accounts),
    };

    private static Dictionary<string, string> SignedIn(string password = Password) =>
        Stored(Anna with { Account = Anna.Account with { Password = password } });

    private static RegisterDeviceForPolling Accepted(string url, string name = "Personal", string? account = "a1")
    {
        var settings = new Dictionary<string, string> { ["name"] = name, ["color"] = "#0082C9" };
        if (account is not null) settings["account"] = account;
        return new(Guid.NewGuid(), "caldav", url, new(), settings);
    }

    // The second account, on a server of its own with one calendar.
    private void WithBen()
    {
        _server.Passwords["ben"] = "ben-password";
        _server.CalendarsOf["ben"] = new List<CalDavCalendar> { new(Projects, "Projects", "#444444", "tag-1") };
        _server.Set(Projects, "tag-1", Fixture.Event("single.ics"));
    }

    private PluginActionResult Invoke(IActorRef bridge, string action, params (string Key, string Value)[] values)
    {
        bridge.Tell(new InvokePluginAction(action, values.ToDictionary(v => v.Key, v => v.Value)), TestActor);
        return ExpectMsg<PluginActionResult>(Wait);
    }

    private List<StoredCalDavAccount> SavedAccounts() =>
        CalDavAccounts.From(_registry.FishForMessage<UpdatePluginSettings>(_ => true, Wait).Set, "legacy").ToList();

    private PluginManifest AnnouncedManifest(Func<PluginManifest, bool> where) =>
        _registry.FishForMessage<RegisterPlugin>(r => r.ManifestOnly && r.Manifest is not null && where(r.Manifest), Wait).Manifest!;

    private IActorRef Bridge(Dictionary<string, string>? settings = null,
        List<RegisterDeviceForPolling>? calendars = null, CalDavBridgeTimings? timings = null, bool enabled = true)
    {
        var bridge = Sys.ActorOf(CalDavBridgeActor.Props(_server, _clock, timings ?? Quiet));
        bridge.Tell(new PluginRegistered("caldav", enabled, settings ?? new Dictionary<string, string>(),
            calendars ?? new List<RegisterDeviceForPolling>()));
        return bridge;
    }

    private PluginActionResult SignIn(IActorRef bridge, string server = Server, string user = "anna", string password = Password)
    {
        bridge.Tell(new InvokePluginAction("add-account", new Dictionary<string, string>
        {
            ["server"] = server, ["username"] = user, ["password"] = password,
        }), TestActor);
        return ExpectMsg<PluginActionResult>(Wait);
    }

    private DeviceDiscovered ExpectDiscovered(string nativeId) =>
        _discovered.FishForMessage<DeviceDiscovered>(d => d.NativeId == nativeId, Wait);

    private ApplicationStatusUpdate ExpectStatus(Func<ApplicationStatusUpdate, bool> where) =>
        _status.FishForMessage<ApplicationStatusUpdate>(s => where(s), Wait);

    private object? LastHealth() => _twin.LastOrDefault(m => m is DeviceHealthy or DeviceUnhealthy);

    private CapabilityValue? Value(string key) =>
        _twin.OfType<DeviceStateUpdate>().LastOrDefault(u => u.CapabilityKey == key)?.Value;

    // ── Manifest ────────────────────────────────────────────────────────────

    [Fact]
    public void Without_accounts_the_manifest_offers_only_to_add_one()
    {
        var manifest = CalDavBridgeActor.ManifestDefinition;

        Assert.Equal("CalDAV", manifest.DisplayName);
        Assert.NotEmpty(manifest.Description);
        Assert.Empty(manifest.Settings);
        var add = Assert.Single(manifest.Actions);
        Assert.Equal("add-account", add.Id);
        Assert.Equal(PluginActionKind.General, add.Kind);
        Assert.Equal(new[] { "server", "username", "password" }, add.Inputs.Select(f => f.Key));
        Assert.All(add.Inputs, f => Assert.True(f.Required));
        Assert.Equal(new[] { false, false, true }, add.Inputs.Select(f => f.IsSecret));
        Assert.Contains("app password", add.Description);
    }

    [Fact]
    public void Every_stored_account_gets_an_edit_and_a_remove_action()
    {
        var manifest = CalDavBridgeActor.ManifestFor(new[] { Anna, Ben });

        Assert.Equal(new[] { "add-account", "edit-account-a1", "remove-account-a1", "edit-account-b2", "remove-account-b2" },
            manifest.Actions.Select(a => a.Id));
        var edit = manifest.Actions[3];
        // Edit and remove belong to the account's row, which carries the account's name.
        Assert.Equal(new[] { null, "anna at cloud.example.com", "anna at cloud.example.com", "ben at dav.work.example", "ben at dav.work.example" },
            manifest.Actions.Select(a => a.Item));
        Assert.Equal(new[] { "Add account", "Edit", "Remove", "Edit", "Remove" }, manifest.Actions.Select(a => a.Label));
        // The form opens with what is stored, except the password, which may stay empty.
        Assert.Equal(new[] { Work, "ben", null }, edit.Inputs.Select(f => f.DefaultValue));
        Assert.Equal(new[] { true, true, false }, edit.Inputs.Select(f => f.Required));
        Assert.True(edit.Inputs[2].IsSecret);
        Assert.Empty(manifest.Actions[4].Inputs);
        Assert.DoesNotContain("ben-password", System.Text.Json.JsonSerializer.Serialize(manifest));
    }

    // ── Sign-in ─────────────────────────────────────────────────────────────

    [Fact]
    public void A_correct_sign_in_names_the_account_lists_the_calendars_and_stores_the_credentials()
    {
        var bridge = Bridge();

        var result = SignIn(bridge, server: "cloud.example.com");

        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.Contains("anna at cloud.example.com", result.Message);
        Assert.Contains("3 calendars", result.Message);
        Assert.Equal(new[] { "Personal", "Family", "Shifts" }, result.Details);
        Assert.DoesNotContain(Password, result.Message);

        var saved = _registry.FishForMessage<UpdatePluginSettings>(_ => true, Wait);
        Assert.Equal("caldav", saved.PluginId);
        var account = Assert.Single(CalDavAccounts.From(saved.Set, "legacy"));
        Assert.Equal(Anna.Account, account.Account);
        // The keys of the single account of the first version are cleared with it.
        Assert.Equal(new[] { "server", "username", "password" }, saved.Remove);
        Assert.Contains(AnnouncedManifest(m => m.Actions.Count == 3).Actions, a => a.Id == "edit-account-" + account.Id);

        ExpectStatus(s => s.Status == "running" && s.Detail == "Signed in as anna at cloud.example.com · 3 calendars");
    }

    [Fact]
    public void A_sign_in_offers_every_calendar_as_a_calendar_device_with_its_colour()
    {
        var bridge = Bridge();

        SignIn(bridge);

        var personal = ExpectDiscovered(Personal);
        Assert.Equal("caldav", personal.CommunicationType);
        Assert.Equal(DeviceClasses.Calendar, personal.DeviceClass);
        Assert.Equal("Personal", personal.Metadata["name"]);
        Assert.Equal("#0082C9", personal.Metadata["color"]);
        Assert.Equal(new[]
        {
            CapabilityTypes.CalendarEventActive, CapabilityTypes.CalendarNextEvent,
            CapabilityTypes.CalendarNextStart, CapabilityTypes.CalendarEventsToday,
        }, personal.Capabilities.Select(c => c.Type));
        Assert.Equal("#E9967A", ExpectDiscovered(Family).Metadata["color"]);
        // A calendar the server gives no colour has none.
        Assert.False(ExpectDiscovered(Shifts).Metadata.ContainsKey("color"));
    }

    [Fact]
    public void A_wrong_password_fails_and_stores_nothing()
    {
        var bridge = Bridge();

        var result = SignIn(bridge, password: "wrong");

        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Contains("rejected the sign-in", result.Message);
        Assert.DoesNotContain("wrong", result.Message);
        _registry.ExpectMsg<RegisterPlugin>(Wait);
        _registry.ExpectNoMsg(TimeSpan.FromMilliseconds(300));
        _discovered.ExpectNoMsg(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public void An_address_without_calendars_fails_and_says_so()
    {
        _server.Calendars = new List<CalDavCalendar>();
        var bridge = Bridge();

        var result = SignIn(bridge);

        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Equal("No calendars were found at that address.", result.Message);
    }

    [Fact]
    public void A_server_that_does_not_answer_fails_the_sign_in_with_the_reason()
    {
        _server.Failure = new CalDavException(CalDavError.Unreachable, "cloud.example.com could not be reached (Connection refused)");
        var bridge = Bridge();

        var result = SignIn(bridge);

        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Contains("could not be reached", result.Message);
    }

    [Fact]
    public void Missing_or_unsafe_input_is_refused_without_asking_the_server()
    {
        var bridge = Bridge();

        Assert.Contains("required", SignIn(bridge, server: "").Message);
        Assert.Contains("required", SignIn(bridge, user: " ").Message);
        Assert.Contains("required", SignIn(bridge, password: "").Message);
        var plain = SignIn(bridge, server: "http://cloud.example.com");
        Assert.Equal(PluginActionOutcome.Error, plain.Outcome);
        Assert.Contains("https", plain.Message);

        Assert.Equal(0, _server.Discoveries);
    }

    [Fact]
    public void An_unknown_action_is_refused()
    {
        var bridge = Bridge();

        bridge.Tell(new InvokePluginAction("refresh", new Dictionary<string, string>()), TestActor);

        Assert.Equal(PluginActionOutcome.Error, ExpectMsg<PluginActionResult>(Wait).Outcome);
    }

    // ── Discovery ───────────────────────────────────────────────────────────

    [Fact]
    public void Without_an_account_nothing_is_asked_and_the_card_says_so()
    {
        Bridge();

        ExpectStatus(s => s.Status == "running" && s.Detail == "Not signed in" && s.DeviceCount == 0);
        Assert.Equal(0, _server.Discoveries);
    }

    [Fact]
    public void A_stored_account_offers_its_calendars_at_start_except_the_accepted_ones()
    {
        Bridge(SignedIn(), new List<RegisterDeviceForPolling> { Accepted(Personal) });

        ExpectDiscovered(Family);
        ExpectDiscovered(Shifts);
        _discovered.ExpectNoMsg(TimeSpan.FromMilliseconds(300));
        ExpectStatus(s => s.DeviceCount == 1 && s.Detail == "Signed in as anna at cloud.example.com · 3 calendars");
    }

    [Fact]
    public void A_calendar_added_on_the_server_is_offered_without_signing_in_again()
    {
        Bridge(SignedIn(), timings: Quiet with { DiscoveryInterval = Often });
        ExpectDiscovered(Personal);
        ExpectDiscovered(Family);
        ExpectDiscovered(Shifts);
        // Unchanged calendars are not announced again on every look.
        _discovered.ExpectNoMsg(TimeSpan.FromMilliseconds(500));

        const string garden = Server + "remote.php/dav/calendars/anna/garden/";
        _server.Calendars = _server.Calendars.Append(new CalDavCalendar(garden, "Garden", "#3A7D44", "tag-1")).ToList();

        Assert.Equal("Garden", ExpectDiscovered(garden).Metadata["name"]);
    }

    [Fact]
    public void A_renamed_calendar_is_offered_again_under_the_same_id()
    {
        Bridge(SignedIn(), timings: Quiet with { DiscoveryInterval = Often });
        var before = ExpectDiscovered(Family);

        _server.Calendars = _server.Calendars
            .Select(c => c.Url == Family ? c with { Name = "Familie", CTag = "tag-2" } : c).ToList();

        var after = _discovered.FishForMessage<DeviceDiscovered>(d => d.NativeId == Family && d.Metadata["name"] == "Familie", Wait);
        Assert.Equal(before.DeviceId, after.DeviceId);
    }

    [Fact]
    public void Offers_are_repeated_after_the_cluster_has_settled()
    {
        Bridge(SignedIn(), timings: Quiet with { AnnounceDelay = TimeSpan.FromMilliseconds(300) });
        var first = ExpectDiscovered(Family);

        var again = ExpectDiscovered(Family);

        Assert.Equal(first.DeviceId, again.DeviceId);
    }

    [Fact]
    public void A_switched_off_integration_asks_nothing()
    {
        Bridge(SignedIn(), new List<RegisterDeviceForPolling> { Accepted(Personal) }, enabled: false);

        ExpectStatus(s => s.Status == "stopped");
        Assert.Equal(0, _server.Discoveries);
        Assert.Equal(0, _server.CTagRequests);
    }

    // ── Accepted calendars ──────────────────────────────────────────────────

    [Fact]
    public void An_accepted_calendar_is_read_and_reports_its_values()
    {
        var accepted = Accepted(Personal);

        Bridge(SignedIn(), new List<RegisterDeviceForPolling> { accepted });

        // 10:30 in Vienna on Tuesday 8 December: the dentist's appointment is running.
        AwaitAssert(() => Assert.Equal((CapabilityValue)true, Value("event_active")), Wait);
        AwaitAssert(() => Assert.Equal((CapabilityValue)"Team sync", Value("next_event")), Wait);
        AwaitAssert(() => Assert.Equal((CapabilityValue)1, Value("events_today")), Wait);
        Assert.All(_twin.OfType<DeviceStateUpdate>(), u => Assert.Equal(accepted.DeviceId, u.DeviceId));
    }

    [Fact]
    public void A_calendar_accepted_while_running_is_read_at_once()
    {
        var bridge = Bridge(SignedIn());
        ExpectDiscovered(Personal);

        bridge.Tell(Accepted(Personal));

        AwaitAssert(() => Assert.Equal((CapabilityValue)true, Value("event_active")), Wait);
        ExpectStatus(s => s.DeviceCount == 1);
    }

    [Fact]
    public void The_events_resource_is_answered_by_the_calendar()
    {
        var bridge = Bridge(SignedIn(), new List<RegisterDeviceForPolling> { Accepted(Personal) });
        AwaitAssert(() => Assert.NotNull(Value("events_today")), Wait);

        bridge.Tell(new DeviceResourceRequest(Personal, "GET", "events/2026-12-07T23:00:00Z/2026-12-10T23:00:00Z"), TestActor);
        var result = ExpectMsg<DeviceResourceResult>(Wait);

        Assert.Equal(200, result.Status);
        var json = Encoding.UTF8.GetString(result.Body!);
        Assert.Contains("\"id\":\"dentist-1#2026-12-08T09:00:00Z\"", json);
        Assert.Contains("\"start\":\"2026-12-08T09:00:00Z\"", json);
        Assert.Contains("\"location\":\"Hauptplatz 3\"", json);
    }

    [Fact]
    public void A_resource_of_a_calendar_that_is_no_device_is_not_found()
    {
        var bridge = Bridge(SignedIn());

        bridge.Tell(new DeviceResourceRequest(Family, "GET", "events/2026-12-07T23:00:00Z/2026-12-10T23:00:00Z"), TestActor);

        Assert.Equal(404, ExpectMsg<DeviceResourceResult>(Wait).Status);
    }

    // ── Server problems ─────────────────────────────────────────────────────

    private static readonly CalDavBridgeTimings Retrying = Quiet with { RetryInterval = Often, PollInterval = Often };

    [Fact]
    public void A_password_changed_on_the_server_degrades_the_integration_and_asks_to_sign_in_again()
    {
        var bridge = Bridge(SignedIn(), new List<RegisterDeviceForPolling> { Accepted(Personal) }, Retrying);
        AwaitAssert(() => Assert.NotNull(Value("events_today")), Wait);

        _server.Password = "changed-on-the-server";

        var degraded = ExpectStatus(s => s.Status == "degraded");
        Assert.Contains("no longer accepts the sign-in", degraded.ErrorMessage);
        Assert.Contains("Edit the account", degraded.ErrorMessage);
        Assert.Equal(1, degraded.DeviceCount);
        AwaitAssert(() => Assert.IsType<DeviceUnhealthy>(LastHealth()), Wait);

        // What was read last is still served.
        bridge.Tell(new DeviceResourceRequest(Personal, "GET", "events/2026-12-07T23:00:00Z/2026-12-10T23:00:00Z"), TestActor);
        Assert.Equal(200, ExpectMsg<DeviceResourceResult>(Wait).Status);

        // Signing in again with the new password brings everything back.
        var result = SignIn(bridge, password: "changed-on-the-server");
        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        ExpectStatus(s => s.Status == "running");
        AwaitAssert(() => Assert.IsType<DeviceHealthy>(LastHealth()), Wait);
    }

    [Fact]
    public void An_unreachable_server_degrades_the_integration_and_recovers_without_a_restart()
    {
        Bridge(SignedIn(), new List<RegisterDeviceForPolling> { Accepted(Personal) }, Retrying);
        AwaitAssert(() => Assert.Equal((CapabilityValue)1, Value("events_today")), Wait);

        _server.Failure = new CalDavException(CalDavError.Unreachable, "cloud.example.com could not be reached");

        var degraded = ExpectStatus(s => s.Status == "degraded");
        Assert.Contains("cannot be reached", degraded.ErrorMessage);
        AwaitAssert(() => Assert.IsType<DeviceUnhealthy>(LastHealth()), Wait);

        // Back, with a change made meanwhile.
        _server.Set(Personal, "tag-2", Fixture.Event("weekly.ics"));
        _server.Failure = null;

        ExpectStatus(s => s.Status == "running" && s.ErrorMessage is null);
        AwaitAssert(() => Assert.IsType<DeviceHealthy>(LastHealth()), Wait);
        AwaitAssert(() => Assert.Equal((CapabilityValue)0, Value("events_today")), Wait);
    }

    [Fact]
    public void A_server_that_is_down_at_start_is_asked_again_until_it_answers()
    {
        _server.Failure = new CalDavException(CalDavError.Unreachable, "cloud.example.com could not be reached");
        Bridge(SignedIn(), timings: Retrying);
        ExpectStatus(s => s.Status == "degraded");

        _server.Failure = null;

        ExpectDiscovered(Personal);
        ExpectStatus(s => s.Status == "running");
    }

    [Fact]
    public void A_rejected_password_stops_the_calendars_asking_until_the_account_answers_again()
    {
        Bridge(SignedIn(), new List<RegisterDeviceForPolling> { Accepted(Personal) },
            Quiet with { PollInterval = Often });
        AwaitAssert(() => Assert.NotNull(Value("events_today")), Wait);

        _server.Password = "changed-on-the-server";
        ExpectStatus(s => s.Status == "degraded");

        // Neither the calendar nor (with no retry due) the bridge keeps offering the old password.
        var asked = _server.CTagRequests + _server.Discoveries;
        ExpectNoMsg(TimeSpan.FromMilliseconds(600));
        Assert.Equal(asked, _server.CTagRequests + _server.Discoveries);
    }

    // ── Several accounts ────────────────────────────────────────────────────

    [Fact]
    public void A_second_account_is_added_next_to_the_first_and_offers_its_own_calendars()
    {
        WithBen();
        var bridge = Bridge(SignedIn());
        ExpectDiscovered(Personal);

        var result = Invoke(bridge, "add-account", ("server", Work), ("username", "ben"), ("password", "ben-password"));

        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.Equal(new[] { "Projects" }, result.Details);
        var saved = SavedAccounts();
        Assert.Equal(new[] { Anna.Account, Ben.Account }, saved.Select(a => a.Account));
        Assert.NotEqual("a1", saved[1].Id);
        Assert.Equal(saved[1].Id, ExpectDiscovered(Projects).Metadata["account"]);
        ExpectStatus(s => s.Status == "running" && s.Detail == "2 accounts · 4 calendars");
        Assert.Equal(5, AnnouncedManifest(m => m.Actions.Count == 5).Actions.Count);
    }

    [Fact]
    public void Adding_an_account_switches_a_switched_off_integration_on()
    {
        var bridge = Bridge(enabled: false);

        var result = SignIn(bridge);

        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.True(_registry.FishForMessage<UpdatePluginSettings>(_ => true, Wait).Enabled);
        // The host answers with the stored settings, switched on: that is when the calendars are offered.
        bridge.Tell(new IntegrationConfigChanged("caldav", true, SignedIn()));
        ExpectDiscovered(Personal);
        ExpectStatus(s => s.Status == "running");
    }

    [Fact]
    public void Removing_an_account_leaves_the_switch_alone()
    {
        var bridge = Bridge(SignedIn());
        ExpectDiscovered(Personal);

        Invoke(bridge, "remove-account-a1");

        Assert.Null(_registry.FishForMessage<UpdatePluginSettings>(_ => true, Wait).Enabled);
    }

    [Fact]
    public void Stored_accounts_each_offer_their_calendars_under_their_own_id()
    {
        WithBen();

        Bridge(Stored(Anna, Ben));

        Assert.Equal("a1", ExpectDiscovered(Family).Metadata["account"]);
        Assert.Equal("b2", ExpectDiscovered(Projects).Metadata["account"]);
    }

    [Fact]
    public void A_calendar_is_read_with_the_account_it_was_offered_by()
    {
        WithBen();

        Bridge(Stored(Anna, Ben), new List<RegisterDeviceForPolling>
        {
            Accepted(Personal), Accepted(Projects, "Projects", account: "b2"),
        });

        AwaitAssert(() => Assert.Equal("anna", _server.ReadBy.GetValueOrDefault(Personal)), Wait);
        AwaitAssert(() => Assert.Equal("ben", _server.ReadBy.GetValueOrDefault(Projects)), Wait);
    }

    [Fact]
    public void A_calendar_that_names_no_account_is_read_with_the_one_on_its_server()
    {
        WithBen();

        Bridge(Stored(Anna, Ben), new List<RegisterDeviceForPolling> { Accepted(Projects, "Projects", account: null) });

        AwaitAssert(() => Assert.Equal("ben", _server.ReadBy.GetValueOrDefault(Projects)), Wait);
    }

    [Fact]
    public void The_single_account_of_the_first_version_is_still_read()
    {
        Bridge(new Dictionary<string, string> { ["server"] = Server, ["username"] = "anna", ["password"] = Password });

        ExpectDiscovered(Personal);
        ExpectStatus(s => s.Detail == "Signed in as anna at cloud.example.com · 3 calendars");
    }

    [Fact]
    public void Editing_an_account_keeps_the_stored_password_when_none_is_entered()
    {
        WithBen();
        _server.CalendarsOf["benjamin"] = _server.CalendarsOf["ben"];
        _server.Passwords["benjamin"] = "ben-password";
        var bridge = Bridge(Stored(Anna, Ben));
        ExpectDiscovered(Projects);

        var result = Invoke(bridge, "edit-account-b2", ("server", Work), ("username", "benjamin"), ("password", ""));

        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.Contains("benjamin at dav.work.example", result.Message);
        var saved = SavedAccounts();
        Assert.Equal(new[] { "a1", "b2" }, saved.Select(a => a.Id));
        Assert.Equal(new CalDavAccount(new Uri(Work), "benjamin", "ben-password"), saved[1].Account);
        Assert.Contains(AnnouncedManifest(m => m.Actions.Any(a => a.Item == "benjamin at dav.work.example")).Actions,
            a => a.Id == "edit-account-b2");
    }

    [Fact]
    public void An_edit_the_server_rejects_changes_nothing()
    {
        WithBen();
        var bridge = Bridge(Stored(Anna, Ben));
        ExpectDiscovered(Projects);

        var result = Invoke(bridge, "edit-account-b2", ("server", Work), ("username", "ben"), ("password", "typo"));

        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Contains("rejected the sign-in", result.Message);
        var sent = _registry.ReceiveWhile<object>(o => o, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(300));
        Assert.DoesNotContain(sent, m => m is UpdatePluginSettings);
    }

    [Fact]
    public void An_edit_with_a_new_password_brings_a_rejected_account_back()
    {
        WithBen();
        var bridge = Bridge(Stored(Anna, Ben),
            new List<RegisterDeviceForPolling> { Accepted(Projects, "Projects", account: "b2") }, Retrying);
        AwaitAssert(() => Assert.Equal("ben", _server.ReadBy.GetValueOrDefault(Projects)), Wait);

        _server.Passwords["ben"] = "new-password";
        var degraded = ExpectStatus(s => s.Status == "degraded");
        Assert.StartsWith("ben at dav.work.example: ", degraded.ErrorMessage);

        var result = Invoke(bridge, "edit-account-b2", ("server", Work), ("username", "ben"), ("password", "new-password"));

        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        ExpectStatus(s => s.Status == "running");
    }

    [Fact]
    public void Removing_an_account_forgets_it_and_stops_reading_its_calendars()
    {
        WithBen();
        var bridge = Bridge(Stored(Anna, Ben),
            new List<RegisterDeviceForPolling> { Accepted(Projects, "Projects", account: "b2") },
            Quiet with { PollInterval = Often });
        AwaitAssert(() => Assert.Equal("ben", _server.ReadBy.GetValueOrDefault(Projects)), Wait);

        var result = Invoke(bridge, "remove-account-b2");

        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.Contains("1 calendar of it is still a device", result.Message);
        Assert.Equal(new[] { "a1" }, SavedAccounts().Select(a => a.Id));
        Assert.Equal(3, AnnouncedManifest(m => m.Actions.Count == 3).Actions.Count);
        ExpectStatus(s => s.Detail == "Signed in as anna at cloud.example.com · 3 calendars");
        var asked = _server.CTagRequests;
        ExpectNoMsg(TimeSpan.FromMilliseconds(600));
        Assert.Equal(asked, _server.CTagRequests);
    }

    [Fact]
    public void An_action_for_an_account_that_is_gone_is_refused()
    {
        var bridge = Bridge(SignedIn());

        var result = Invoke(bridge, "edit-account-zz", ("server", Server), ("username", "anna"), ("password", Password));

        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Contains("does not exist any more", result.Message);
    }

    [Fact]
    public void An_edit_cannot_turn_an_account_into_a_copy_of_another()
    {
        WithBen();
        var bridge = Bridge(Stored(Anna, Ben));

        var result = Invoke(bridge, "edit-account-b2", ("server", Server), ("username", "anna"), ("password", Password));

        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Contains("another account", result.Message);
    }
}
