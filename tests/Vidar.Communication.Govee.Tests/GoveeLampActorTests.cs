using System.Collections.Concurrent;
using Akka.Actor;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using Vidar.Core.Messages;
using Vidar.Core.Sharding;
using Vidar.Core.Wire;

namespace Vidar.Communication.Govee.Tests;

// The lamp actor against a fake network and a fake account. Time is the test scheduler's: nothing
// here waits for a real polling interval.
public sealed class GoveeLampActorTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(
        @"akka.scheduler.implementation = ""Akka.TestKit.TestScheduler, Akka.TestKit""");

    private const string Host = "192.168.1.70";
    private const string Key = "test-key";
    private static readonly Guid DeviceId = Guid.NewGuid();

    // Keeps everything sent to it, so a test can look at the whole history in any order.
    private sealed class Recorder : ReceiveActor
    {
        public Recorder(ConcurrentQueue<object> messages) => ReceiveAny(messages.Enqueue);
    }

    private readonly ConcurrentQueue<object> _twin = new();
    private readonly ConcurrentQueue<object> _parent = new();
    private readonly FakeLan _lan = new();
    private readonly FakeCloud _cloud = new();
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
    private readonly GoveeRequestBudget _budget;
    private readonly FakeLan.LampState _lamp;
    private readonly IActorRef _twinActor;

    public GoveeLampActorTests() : base(TestConfig)
    {
        _budget = new GoveeRequestBudget(_clock);
        _lamp = _lan.Add(Host, Recorded.H60B0);
        _twinActor = Sys.ActorOf(Props.Create(() => new Recorder(_twin)));
        ActorRegistry.For(Sys).Register<DeviceTwinRegion>(_twinActor);
    }

    private TestScheduler Time => (TestScheduler)Sys.Scheduler;

    // Relays what the lamp tells its parent (the bridge) and passes everything else to the lamp.
    private sealed class Parent : ReceiveActor
    {
        public Parent(Props lamp, ConcurrentQueue<object> fromLamp)
        {
            var child = Context.ActorOf(lamp, "lamp");
            ReceiveAny(m =>
            {
                if (Sender.Equals(child)) fromLamp.Enqueue(m);
                else child.Forward(m);
            });
        }
    }

    private static GoveeAccountDevice Account() =>
        GoveeAccountDevice.From(Recorded.Device(Recorded.H60B0), Recorded.ForestAndSunrise());

    private IActorRef Start(string? host, string? key = null, GoveeAccountDevice? account = null, string sku = "H60B0")
    {
        var props = GoveeLampActor.Props(new GoveeLampConfig(Recorded.H60B0, DeviceId, "Uplighter", sku), _lan, _cloud, _budget);
        var actor = Sys.ActorOf(Props.Create(() => new Parent(props, _parent)));
        actor.Tell(new GoveeLampActor.Configure(host, key, account));
        Settle(actor);
        return actor;
    }

    // Everything sent so far has been handled: by the parent, by the lamp (the fakes answer at
    // once, so their answers are in its mailbox by then) and by the twin's recorder.
    private void Settle(IActorRef actor)
    {
        for (var i = 0; i < 3; i++)
        {
            foreach (var target in new[] { Sys.ActorSelection(actor.Path), Sys.ActorSelection(actor.Path / "lamp"), Sys.ActorSelection(_twinActor.Path) })
            {
                target.Tell(new Identify(i), TestActor);
                ExpectMsg<ActorIdentity>();
            }
            Thread.Sleep(10);
        }
    }

    private void Advance(IActorRef actor, TimeSpan by)
    {
        Time.Advance(by);
        Settle(actor);
    }

    private void Command(IActorRef actor, string key, CapabilityValue value)
    {
        actor.Tell(new DeviceCommand(DeviceId, "govee", Recorded.H60B0, key, value));
        Settle(actor);
    }

    private static CapabilityValue Light(bool? on = null, int? brightness = null)
    {
        var fields = new Dictionary<string, CapabilityValue>();
        if (on is { } o) fields["on"] = o;
        if (brightness is { } b) fields["brightness"] = b;
        return CapabilityValue.Object(fields);
    }

    private List<CapabilityValue> States(string key) =>
        _twin.OfType<DeviceStateUpdate>().Where(m => m.CapabilityKey == key).Select(m => m.Value).ToList();

    private CapabilityValue? State(string key) => States(key).LastOrDefault();

    private (bool? On, int? Brightness) LightState()
    {
        var light = State("light");
        if (light is null) return (null, null);
        return (light.TryGetField("on", out var on) && on.TryGetBoolean(out var o) ? o : null,
            light.TryGetField("brightness", out var b) ? b.AsInt32() : null);
    }

    private bool? Healthy => _twin.LastOrDefault(m => m is DeviceHealthy or DeviceUnhealthy) switch
    {
        DeviceHealthy => true,
        DeviceUnhealthy => false,
        _ => null,
    };

    private string? UnhealthyReason => _twin.OfType<DeviceUnhealthy>().LastOrDefault()?.Reason;

    private List<string> SentLocally => _lan.Sent.Select(s => s.Message).ToList();

    private List<GoveeCloudCommand> SentToAccount => _cloud.Controls.Select(c => c.Command).ToList();

    // ── State follows the lamp ──────────────────────────────────────────────

    [Fact]
    public void A_local_lamp_reports_what_it_answers_and_asks_nothing_of_govee()
    {
        Start(Host);

        Assert.Equal((true, 21), LightState());
        Assert.Equal(CapabilityValue.Text("#ffb236"), State("light_color"));
        Assert.Equal(CapabilityValue.None, State("light_color_temp"));
        Assert.True(Healthy);
        Assert.Equal(0, _cloud.Requests);
        Assert.All(_twin.OfType<DeviceStateUpdate>(), m => Assert.Equal(DeviceId, m.DeviceId));
    }

    [Fact]
    public void A_colour_temperature_is_reported_instead_of_a_colour()
    {
        _lamp.Status = new GoveeLanStatus(true, 50, 0, 0, 0, 4000);

        Start(Host);

        Assert.Equal(CapabilityValue.Number(4000), State("light_color_temp"));
        Assert.Equal(CapabilityValue.None, State("light_color"));
    }

    [Fact]
    public void Going_back_to_a_colour_clears_the_colour_temperature()
    {
        _lamp.Status = new GoveeLanStatus(true, 50, 0, 0, 0, 4000);
        var actor = Start(Host);
        _lamp.Status = new GoveeLanStatus(true, 50, 255, 178, 54, 0);

        Advance(actor, GoveeLampActor.LocalPollInterval);

        Assert.Equal(CapabilityValue.Text("#ffb236"), State("light_color"));
        Assert.Equal(CapabilityValue.None, State("light_color_temp"));
    }

    [Fact]
    public void A_change_made_elsewhere_shows_up_at_the_next_poll()
    {
        var actor = Start(Host);
        _lamp.Status = _lamp.Status with { Brightness = 80 };

        Advance(actor, GoveeLampActor.LocalPollInterval - TimeSpan.FromSeconds(1));
        Assert.Equal((true, 21), LightState());

        Advance(actor, TimeSpan.FromSeconds(1));
        Assert.Equal((true, 80), LightState());
    }

    [Fact]
    public void An_unchanged_state_is_reported_once()
    {
        var actor = Start(Host);

        Advance(actor, GoveeLampActor.LocalPollInterval);
        Advance(actor, GoveeLampActor.LocalPollInterval);

        Assert.Equal(3, _lan.StatusQuestions);
        Assert.Single(States("light"));
        Assert.Single(States("light_color"));
    }

    [Fact]
    public void A_lamp_that_stops_answering_is_unreachable_after_three_polls_and_returns()
    {
        var actor = Start(Host);
        Assert.True(Healthy);
        _lamp.Silent = true;

        Advance(actor, GoveeLampActor.LocalPollInterval);
        Advance(actor, GoveeLampActor.LocalPollInterval);
        Assert.True(Healthy);

        Advance(actor, GoveeLampActor.LocalPollInterval);
        Assert.False(Healthy);
        Assert.Contains(Host, UnhealthyReason);

        // Unreachable lamps are asked less often.
        var asked = _lan.StatusQuestions;
        Advance(actor, GoveeLampActor.LocalPollInterval);
        Assert.Equal(asked, _lan.StatusQuestions);

        _lamp.Silent = false;
        Advance(actor, GoveeLampActor.UnreachablePollInterval - GoveeLampActor.LocalPollInterval);
        Assert.Equal(asked + 1, _lan.StatusQuestions);
        Assert.True(Healthy);

        // And every 10 s again once it is back.
        Advance(actor, GoveeLampActor.LocalPollInterval);
        Assert.Equal(asked + 2, _lan.StatusQuestions);
    }

    // ── Basic control prefers the local route ───────────────────────────────

    [Fact]
    public void Dimming_a_local_lamp_goes_to_the_lamp_and_is_confirmed_400_ms_later()
    {
        var actor = Start(Host, Key, Account());
        var requestsBefore = _cloud.Requests;
        var asked = _lan.StatusQuestions;

        Command(actor, "light", Light(brightness: 40));

        Assert.Equal(new[] { (Host, GoveeLanMessages.Brightness(40)) }, _lan.Sent);
        Assert.Equal(asked, _lan.StatusQuestions);

        Advance(actor, GoveeLampActor.ConfirmDelay - TimeSpan.FromMilliseconds(1));
        Assert.Equal(asked, _lan.StatusQuestions);
        Advance(actor, TimeSpan.FromMilliseconds(1));

        Assert.Equal(asked + 1, _lan.StatusQuestions);
        Assert.Equal((true, 40), LightState());
        // Nothing was asked of Govee's servers for it.
        Assert.Equal(requestsBefore, _cloud.Requests);
        Assert.Empty(SentToAccount);
    }

    [Fact]
    public void Switching_off_and_on_goes_to_the_lamp()
    {
        var actor = Start(Host);

        Command(actor, "light", Light(on: false));
        Advance(actor, GoveeLampActor.ConfirmDelay);
        Assert.Equal((false, 21), LightState());

        Command(actor, "light", Light(on: true));
        Advance(actor, GoveeLampActor.ConfirmDelay);
        Assert.Equal((true, 21), LightState());

        Assert.Equal(new[] { GoveeLanMessages.Turn(false), GoveeLanMessages.Turn(true) }, SentLocally);
    }

    [Fact]
    public void A_brightness_switches_a_lamp_on_that_is_off()
    {
        _lamp.Status = _lamp.Status with { On = false };
        var actor = Start(Host);

        Command(actor, "light", Light(brightness: 60));
        Advance(actor, GoveeLampActor.ConfirmDelay);

        Assert.Equal(new[] { GoveeLanMessages.Turn(true), GoveeLanMessages.Brightness(60) }, SentLocally);
        Assert.Equal((true, 60), LightState());
    }

    [Fact]
    public void Off_wins_over_a_brightness_in_the_same_command()
    {
        var actor = Start(Host);

        Command(actor, "light", Light(on: false, brightness: 60));

        Assert.Equal(new[] { GoveeLanMessages.Turn(false) }, SentLocally);
    }

    [Fact]
    public void A_colour_goes_to_the_lamp_as_colorwc()
    {
        var actor = Start(Host);

        Command(actor, "light_color", "#0a14ff");
        Advance(actor, GoveeLampActor.ConfirmDelay);

        Assert.Equal(new[] { GoveeLanMessages.Color(10, 20, 255) }, SentLocally);
        Assert.Equal(CapabilityValue.Text("#0a14ff"), State("light_color"));
    }

    [Fact]
    public void A_colour_temperature_goes_to_the_lamp_within_the_declared_range()
    {
        var actor = Start(Host, Key, Account());

        Command(actor, "light_color_temp", 9000);
        Advance(actor, GoveeLampActor.ConfirmDelay);

        // The H60B0 declares 2700..6500.
        Assert.Equal(new[] { GoveeLanMessages.ColorTemperature(6500) }, SentLocally);
        Assert.Equal(CapabilityValue.Number(6500), State("light_color_temp"));
        Assert.Empty(SentToAccount);
    }

    [Fact]
    public void Without_internet_a_local_lamp_still_switches_dims_and_changes_colour()
    {
        _cloud.Failure = new GoveeCloudException(GoveeCloudError.Failed, "no connection");
        var actor = Start(Host, Key, Account());

        Command(actor, "light", Light(on: false));
        Advance(actor, GoveeLampActor.ConfirmDelay);
        Command(actor, "light", Light(on: true, brightness: 70));
        Advance(actor, GoveeLampActor.ConfirmDelay);
        Command(actor, "light_color", "#00ff00");
        Advance(actor, GoveeLampActor.ConfirmDelay);

        Assert.Equal((true, 70), LightState());
        Assert.Equal(CapabilityValue.Text("#00ff00"), State("light_color"));
        Assert.True(Healthy);
        Assert.Empty(SentToAccount);
    }

    // ── Confirming poll and the retry through the account ───────────────────

    [Fact]
    public void A_command_the_lamp_does_not_answer_is_retried_once_through_the_account()
    {
        var actor = Start(Host, Key, Account());
        _lamp.Silent = true;

        Command(actor, "light", Light(brightness: 40));
        Advance(actor, GoveeLampActor.ConfirmDelay);
        // One unanswered confirming poll is not enough.
        Assert.Empty(SentToAccount);
        Assert.True(Healthy);

        Advance(actor, GoveeLampActor.ConfirmDelay);

        Assert.Equal(new[] { GoveeCloudCommand.Brightness(40) }, SentToAccount);
        Assert.False(Healthy);

        // Once: later polls do not send it again.
        Advance(actor, GoveeLampActor.UnreachablePollInterval);
        Assert.Single(SentToAccount);
    }

    [Fact]
    public void Without_a_key_an_unanswered_command_is_not_retried()
    {
        var actor = Start(Host);
        _lamp.Silent = true;

        Command(actor, "light", Light(on: false));
        Advance(actor, GoveeLampActor.ConfirmDelay);
        Advance(actor, GoveeLampActor.ConfirmDelay);

        Assert.False(Healthy);
        Assert.Equal(0, _cloud.Requests);
    }

    [Fact]
    public void A_command_the_lamp_ignores_gets_a_second_look_and_then_goes_through_the_account()
    {
        var actor = Start(Host, Key, Account());
        _lamp.IgnoresCommands = true;

        Command(actor, "light_color", "#0a14ff");
        Advance(actor, GoveeLampActor.ConfirmDelay);
        Assert.Empty(SentToAccount);

        Advance(actor, GoveeLampActor.ConfirmRecheckDelay);

        Assert.Equal(new[] { GoveeCloudCommand.Color(10, 20, 255) }, SentToAccount);
        // The lamp answers, so it stays reachable.
        Assert.True(Healthy);
    }

    [Fact]
    public void A_lamp_that_shows_the_change_at_the_second_look_is_not_retried()
    {
        var actor = Start(Host, Key, Account());
        _lamp.IgnoresCommands = true;

        Command(actor, "light", Light(brightness: 40));
        Advance(actor, GoveeLampActor.ConfirmDelay);
        // The lamp was only slow.
        _lamp.Status = _lamp.Status with { Brightness = 40 };
        Advance(actor, GoveeLampActor.ConfirmRecheckDelay);

        Assert.Empty(SentToAccount);
        Assert.Equal((true, 40), LightState());
    }

    [Fact]
    public void Only_the_newest_value_of_a_kind_is_retried()
    {
        var actor = Start(Host, Key, Account());
        _lamp.Silent = true;

        Command(actor, "light", Light(brightness: 40));
        Command(actor, "light", Light(brightness: 55));
        Advance(actor, GoveeLampActor.ConfirmDelay);
        Advance(actor, GoveeLampActor.ConfirmDelay);

        Assert.Equal(new[] { GoveeCloudCommand.Brightness(55) }, SentToAccount);
    }

    // ── A lamp without an address ───────────────────────────────────────────

    [Fact]
    public void A_lamp_without_an_address_is_switched_through_the_account()
    {
        var actor = Start(null, Key, Account());

        Command(actor, "light", Light(on: false));
        Command(actor, "light", Light(brightness: 40));
        Command(actor, "light_color", "#0a14ff");
        Command(actor, "light_color_temp", 4000);

        Assert.Equal(new[]
        {
            GoveeCloudCommand.Power(false),
            GoveeCloudCommand.Brightness(40),
            GoveeCloudCommand.Color(10, 20, 255),
            GoveeCloudCommand.ColorTemperature(4000),
        }, SentToAccount);
        Assert.All(_cloud.Controls, c => Assert.Equal(Recorded.H60B0, c.Device));
        Assert.Equal(Key, _cloud.LastKey);
        Assert.Empty(_lan.Sent);
        Assert.Equal(0, _lan.StatusQuestions);
    }

    [Fact]
    public void A_lamp_without_an_address_takes_its_whole_state_from_the_account_every_minute()
    {
        _cloud.SetState(Recorded.H60B0, FakeCloud.State(on: true, brightness: 21, rgb: 16757302, kelvin: 0,
            toggles: new Dictionary<string, bool> { ["rippleLightToggle"] = true }));
        var actor = Start(null, Key, Account());

        Assert.Equal(1, _cloud.StateRequests);
        Assert.Equal((true, 21), LightState());
        Assert.Equal(CapabilityValue.Text("#ffb236"), State("light_color"));
        Assert.Equal(CapabilityValue.Boolean(true), State("ripple_light"));
        Assert.True(Healthy);

        _cloud.SetState(Recorded.H60B0, FakeCloud.State(on: false, brightness: 80, rgb: 0, kelvin: 3000));
        Advance(actor, GoveeLampActor.CloudFullPollInterval);

        Assert.Equal(2, _cloud.StateRequests);
        Assert.Equal((false, 80), LightState());
        Assert.Equal(CapabilityValue.Number(3000), State("light_color_temp"));
    }

    [Fact]
    public void A_lamp_without_an_address_is_as_reachable_as_the_account_says()
    {
        _cloud.SetState(Recorded.H60B0, FakeCloud.State(online: false));
        var actor = Start(null, Key, Account());
        Assert.False(Healthy);
        Assert.Contains("offline", UnhealthyReason);

        _cloud.SetState(Recorded.H60B0, FakeCloud.State(online: true));
        Advance(actor, GoveeLampActor.CloudFullPollInterval);

        Assert.True(Healthy);
    }

    // The host takes every value as a sign of life, so the offline report has to come after
    // whatever the account still remembers of the lamp.
    [Fact]
    public void An_offline_lamp_stays_unhealthy_after_the_values_the_account_remembers()
    {
        _cloud.SetState(Recorded.H60B0, FakeCloud.State(online: false, brightness: 99, kelvin: 2624));
        var actor = Start(null, Key, Account());
        Assert.Equal((true, 99), LightState());
        Assert.IsType<DeviceUnhealthy>(_twin.Last());

        _cloud.SetState(Recorded.H60B0, FakeCloud.State(online: false, brightness: 50, kelvin: 2624));
        Advance(actor, GoveeLampActor.CloudFullPollInterval);

        Assert.Equal((true, 50), LightState());
        Assert.IsType<DeviceUnhealthy>(_twin.Last());
    }

    [Fact]
    public void A_command_the_account_refuses_shows_as_the_reason_the_lamp_is_unhealthy()
    {
        var actor = Start(null, Key, Account());
        Assert.True(Healthy);
        _cloud.Failure = new GoveeCloudException(GoveeCloudError.Failed, "Device is offline");

        Command(actor, "light", Light(on: false));

        Assert.False(Healthy);
        Assert.Contains("Device is offline", UnhealthyReason);
    }

    [Fact]
    public void The_state_is_read_again_three_seconds_after_an_account_command()
    {
        var actor = Start(null, Key, Account());
        _cloud.OnControl = (state, _) => state with { On = false };
        var read = _cloud.StateRequests;

        Command(actor, "light", Light(on: false));
        // Not assumed: nothing is reported before the account was asked.
        Assert.Equal((true, 21), LightState());
        Advance(actor, GoveeLampActor.CloudRereadDelay - TimeSpan.FromMilliseconds(1));
        Assert.Equal(read, _cloud.StateRequests);

        Advance(actor, TimeSpan.FromMilliseconds(1));

        Assert.Equal(read + 1, _cloud.StateRequests);
        Assert.Equal((false, 21), LightState());
    }

    [Fact]
    public void A_command_without_any_route_fails_with_the_reason()
    {
        var actor = Start(null);
        Assert.False(Healthy);

        Command(actor, "light", Light(on: true));

        Assert.Contains("no address and no API key", UnhealthyReason);
        Assert.Empty(_lan.Sent);
        Assert.Equal(0, _cloud.Requests);
    }

    [Fact]
    public void A_lamp_that_gets_an_address_later_is_controlled_locally_from_then_on()
    {
        var actor = Start(null, Key, Account());
        Command(actor, "light", Light(brightness: 30));
        Assert.Single(SentToAccount);

        actor.Tell(new GoveeLampActor.Configure(Host, Key, Account()));
        Settle(actor);
        Command(actor, "light", Light(brightness: 40));

        Assert.Single(SentToAccount);
        Assert.Equal(new[] { GoveeLanMessages.Brightness(40) }, SentLocally);
    }

    [Fact]
    public void A_new_address_is_used_at_once()
    {
        var actor = Start(Host);
        _lan.Move(Host, "192.168.1.99");

        actor.Tell(new GoveeLampActor.Configure("192.168.1.99", null, null));
        Settle(actor);
        Command(actor, "light", Light(on: false));

        Assert.Equal(new[] { ("192.168.1.99", GoveeLanMessages.Turn(false)) }, _lan.Sent);
        Assert.True(Healthy);
    }

    // ── Separately switchable lights ────────────────────────────────────────

    [Fact]
    public void The_separate_lights_of_a_local_lamp_are_read_from_the_account_every_ten_minutes()
    {
        _cloud.SetState(Recorded.H60B0, FakeCloud.State(on: false, brightness: 99, toggles: new Dictionary<string, bool>
        {
            ["rippleLightToggle"] = true, ["sideLightToggle"] = true, ["bottomLightToggle"] = false,
        }));
        var actor = Start(Host, Key, Account());

        Assert.Equal(1, _cloud.StateRequests);
        Assert.Equal(CapabilityValue.Boolean(true), State("ripple_light"));
        Assert.Equal(CapabilityValue.Boolean(true), State("side_light"));
        Assert.Equal(CapabilityValue.Boolean(false), State("bottom_light"));
        // Everything else is what the lamp itself answered, not what the account says.
        Assert.Equal((true, 21), LightState());

        Advance(actor, GoveeLampActor.CloudTogglePollInterval - TimeSpan.FromSeconds(1));
        Assert.Equal(1, _cloud.StateRequests);
        Advance(actor, TimeSpan.FromSeconds(1));
        Assert.Equal(2, _cloud.StateRequests);
    }

    [Fact]
    public void A_local_lamp_without_separate_lights_never_asks_the_account_for_its_state()
    {
        var declaration = Recorded.Device(Recorded.H60B0);
        var plain = GoveeAccountDevice.From(declaration with
        {
            Capabilities = declaration.Capabilities.Where(c => c.Type != GoveeCloudCommand.ToggleType).ToList(),
        }, []);

        var actor = Start(Host, Key, plain);
        Advance(actor, GoveeLampActor.CloudTogglePollInterval);

        Assert.Equal(0, _cloud.Requests);
    }

    [Fact]
    public void Switching_on_a_third_light_shows_the_light_the_lamp_turned_off()
    {
        // The H60B0 allows two of its three lights at once: switching the bottom light on turned
        // the ripple light off.
        _cloud.SetState(Recorded.H60B0, FakeCloud.State(toggles: new Dictionary<string, bool>
        {
            ["rippleLightToggle"] = true, ["sideLightToggle"] = true, ["bottomLightToggle"] = false,
        }));
        _cloud.OnControl = (state, command) => command.Instance == "bottomLightToggle" && command.ValueJson == "1"
            ? state with
            {
                Toggles = new Dictionary<string, bool>
                {
                    ["rippleLightToggle"] = false, ["sideLightToggle"] = true, ["bottomLightToggle"] = true,
                },
            }
            : state;
        var actor = Start(Host, Key, Account());

        Command(actor, "bottom_light", true);

        Assert.Equal(new[] { GoveeCloudCommand.Toggle("bottomLightToggle", true) }, SentToAccount);
        Assert.Empty(_lan.Sent);
        // Not assumed before the lamp's state was read back.
        Assert.Equal(CapabilityValue.Boolean(false), State("bottom_light"));

        Advance(actor, GoveeLampActor.CloudRereadDelay);

        Assert.Equal(CapabilityValue.Boolean(true), State("bottom_light"));
        Assert.Equal(CapabilityValue.Boolean(false), State("ripple_light"));
        Assert.Equal(CapabilityValue.Boolean(true), State("side_light"));
    }

    [Fact]
    public void A_separate_light_cannot_be_switched_without_a_key()
    {
        var actor = Start(Host);

        Command(actor, "bottom_light", true);

        Assert.Equal(0, _cloud.Requests);
        Assert.Empty(_lan.Sent);
    }

    // ── Scenes and snapshots ────────────────────────────────────────────────

    [Fact]
    public void A_scene_is_activated_through_the_account_with_its_value()
    {
        var actor = Start(Host, Key, Account());

        Command(actor, "scene", "Forest");

        var command = Assert.Single(SentToAccount);
        Assert.Equal("devices.capabilities.dynamic_scene", command.Type);
        Assert.Equal("lightScene", command.Instance);
        Assert.Equal("""{"paramId":27868,"id":17706}""", command.ValueJson.Replace(" ", "").Replace("\n", "").Replace("\r", ""));
        Assert.Equal(CapabilityValue.Text("Forest"), State("scene"));
    }

    [Fact]
    public void An_unknown_scene_is_not_sent()
    {
        var actor = Start(Host, Key, Account());

        Command(actor, "scene", "Nowhere");

        Assert.Empty(SentToAccount);
        Assert.Empty(States("scene"));
    }

    [Fact]
    public void A_snapshot_is_activated_and_replaces_the_scene_shown_as_active()
    {
        var declaration = Recorded.Device(Recorded.H60B0);
        var account = GoveeAccountDevice.From(declaration with
        {
            Capabilities = declaration.Capabilities
                .Select(c => c.Instance == "snapshot" ? c with { Options = [new GoveeCloudOption("Evening", "3781")] } : c)
                .ToList(),
        }, Recorded.ForestAndSunrise());
        var actor = Start(Host, Key, account);

        Command(actor, "scene", "Forest");
        Command(actor, "snapshot", "Evening");

        Assert.Equal(GoveeCloudCommand.Snapshot("3781"), SentToAccount[^1]);
        Assert.Equal(CapabilityValue.Text("Evening"), State("snapshot"));
        Assert.Equal(CapabilityValue.None, State("scene"));
    }

    [Fact]
    public void Setting_a_colour_clears_the_scene_shown_as_active()
    {
        var actor = Start(Host, Key, Account());
        Command(actor, "scene", "Forest");

        Command(actor, "light_color", "#0a14ff");

        Assert.Equal(CapabilityValue.None, State("scene"));
    }

    [Fact]
    public void A_colour_changed_elsewhere_clears_the_scene_shown_as_active()
    {
        var actor = Start(Host, Key, Account());
        Command(actor, "scene", "Forest");

        Advance(actor, GoveeLampActor.LocalPollInterval);
        Assert.Equal(CapabilityValue.Text("Forest"), State("scene"));

        _lamp.Status = _lamp.Status with { R = 1, G = 2, B = 3 };
        Advance(actor, GoveeLampActor.LocalPollInterval);

        Assert.Equal(CapabilityValue.None, State("scene"));
    }

    // ── Request limit and account problems ──────────────────────────────────

    [Fact]
    public void Every_request_to_govee_is_counted()
    {
        var actor = Start(null, Key, Account());
        Assert.Equal(1, _budget.Count);

        Command(actor, "light", Light(on: false));
        Advance(actor, GoveeLampActor.CloudRereadDelay);

        Assert.Equal(_cloud.Requests, _budget.Count);
        Assert.Equal(3, _budget.Count);
    }

    [Fact]
    public void Near_the_limit_background_requests_stop_and_a_command_is_still_sent()
    {
        for (var i = 0; i < GoveeRequestBudget.BackgroundStopAt; i++) _budget.CountCommand();
        var actor = Start(null, Key, Account());

        Advance(actor, GoveeLampActor.CloudFullPollInterval);
        Advance(actor, GoveeLampActor.CloudFullPollInterval);
        Assert.Equal(0, _cloud.StateRequests);

        Command(actor, "light", Light(on: false));
        Assert.Equal(new[] { GoveeCloudCommand.Power(false) }, SentToAccount);

        // The next day background requests are made again.
        _clock.Advance(TimeSpan.FromDays(1));
        Advance(actor, GoveeLampActor.CloudFullPollInterval);
        Assert.True(_cloud.StateRequests > 0);
    }

    [Fact]
    public void Too_many_requests_stops_background_requests()
    {
        _cloud.Failure = new GoveeCloudException(GoveeCloudError.LimitReached, "limit");
        var actor = Start(null, Key, Account());
        Assert.True(_budget.BackgroundStopped);

        var asked = _cloud.StateRequests;
        Advance(actor, GoveeLampActor.CloudFullPollInterval);

        Assert.Equal(asked, _cloud.StateRequests);
    }

    [Fact]
    public void A_rejected_key_is_reported_to_the_bridge()
    {
        _cloud.Failure = new GoveeCloudException(GoveeCloudError.KeyRejected, "rejected");

        Start(null, Key, Account());

        Assert.Contains(_parent, m => m is GoveeLampActor.KeyRejected);
    }
}
