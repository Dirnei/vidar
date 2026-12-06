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

namespace Vidar.Communication.Govee.Tests;

// The bridge with a fake network and a fake account: onboarding by address, by account and by
// search, which route a lamp ends up with, and what the application card says.
public sealed class GoveeBridgeActorTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://GoveeBridgeActorTests@127.0.0.1:2571""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    private const string Key = "test-key";
    private const string LampIp = "192.168.1.70";
    private static readonly TimeSpan Never = TimeSpan.FromHours(1);

    private static readonly GoveeBridgeTimings Timings = new(
        AnnounceDelay: Never, AccountRefresh: Never, SweepInterval: Never,
        SweepStartDelay: TimeSpan.FromMilliseconds(50), BudgetCheck: TimeSpan.FromMilliseconds(100),
        ScanTimeout: TimeSpan.FromMilliseconds(100));

    private readonly FakeLan _lan = new();
    private readonly FakeCloud _cloud = new();
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
    private readonly TestProbe _registry;
    private readonly TestProbe _twin;
    private readonly TestProbe _discovered;
    private readonly TestProbe _status;

    public GoveeBridgeActorTests() : base(TestConfig, "GoveeBridgeActorTests")
    {
        _registry = CreateTestProbe();
        _twin = CreateTestProbe();
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(_registry);
        registry.Register<DeviceTwinRegion>(_twin);
        _discovered = Subscribe("device-discovered");
        _status = Subscribe("application-status");
    }

    private TestProbe Subscribe(string topic)
    {
        var probe = CreateTestProbe();
        DistributedPubSub.Get(Sys).Mediator.Tell(new Subscribe(topic, probe), probe);
        probe.ExpectMsg<SubscribeAck>();
        return probe;
    }

    private IActorRef Bridge(Dictionary<string, string>? settings = null,
        List<RegisterDeviceForPolling>? lamps = null, GoveeBridgeTimings? timings = null)
    {
        var bridge = Sys.ActorOf(GoveeBridgeActor.Props(_lan, _cloud, _clock, timings ?? Timings));
        bridge.Tell(new PluginRegistered("govee", true, settings ?? new Dictionary<string, string>(),
            lamps ?? new List<RegisterDeviceForPolling>()));
        return bridge;
    }

    private static RegisterDeviceForPolling Accepted(string id, Guid? deviceId = null, string model = "H60B0",
        string? host = null)
    {
        var settings = new Dictionary<string, string> { ["name"] = "My lamp", ["model"] = model };
        if (host is not null) settings["host"] = host;
        return new RegisterDeviceForPolling(deviceId ?? Guid.NewGuid(), "govee", id, new(), settings);
    }

    private static Dictionary<string, string> Settings(string? key = null, string? ranges = null,
        string? addresses = null, string? requests = null)
    {
        var settings = new Dictionary<string, string>();
        if (key is not null) settings["apiKey"] = key;
        if (ranges is not null) settings["scanRanges"] = ranges;
        if (addresses is not null) settings["addresses"] = addresses;
        if (requests is not null) settings["cloudRequests"] = requests;
        return settings;
    }

    private void UseRecordedAccount()
    {
        _cloud.Devices = Recorded.Devices();
        _cloud.Scenes[Recorded.H60B0] = Recorded.ForestAndSunrise();
    }

    private PluginActionResult Run(IActorRef bridge, string action, string? host = null)
    {
        var values = new Dictionary<string, string>();
        if (host is not null) values["host"] = host;
        bridge.Tell(new InvokePluginAction(action, values), TestActor);
        return ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
    }

    private DeviceDiscovered ExpectDiscovered(string nativeId, Func<DeviceDiscovered, bool>? where = null) =>
        _discovered.FishForMessage<DeviceDiscovered>(d => d.NativeId == nativeId && (where?.Invoke(d) ?? true),
            TimeSpan.FromSeconds(5));

    private ApplicationStatusUpdate ExpectStatus(Func<ApplicationStatusUpdate, bool> where) =>
        _status.FishForMessage<ApplicationStatusUpdate>(s => where(s), TimeSpan.FromSeconds(5));

    private Dictionary<string, string> ExpectSaved(string key) =>
        _registry.FishForMessage<UpdatePluginSettings>(u => u.Set.ContainsKey(key), TimeSpan.FromSeconds(5)).Set;

    private static CapabilityValue Off => CapabilityValue.Object(new Dictionary<string, CapabilityValue> { ["on"] = false });

    private static DeviceCommand SwitchOff(string id) => new(Guid.NewGuid(), "govee", id, "light", Off);

    private void AwaitSentLocally(string host, string message) =>
        AwaitAssert(() => Assert.Contains((host, message), _lan.Sent), TimeSpan.FromSeconds(5));

    private static string[] Keys(DeviceDiscovered d) => d.Capabilities.Select(c => c.Key).ToArray();

    private static readonly string[] LocalOnlyKeys = ["light", "light_color", "light_color_temp"];

    // ── Manifest ────────────────────────────────────────────────────────────

    [Fact]
    public void Manifest_declares_the_key_as_a_secret_and_the_scan_ranges()
    {
        var manifest = GoveeBridgeActor.ManifestDefinition;

        Assert.Equal("Govee", manifest.DisplayName);
        Assert.Equal(new[] { "apiKey", "scanRanges" }, manifest.Settings.Select(f => f.Key));
        Assert.True(manifest.Settings[0].IsSecret);
        Assert.False(manifest.Settings[0].Required);
        Assert.False(manifest.Settings[1].IsSecret);
        // The plugin's own bookkeeping is not offered as a field.
        Assert.DoesNotContain(manifest.Settings, f => f.Key is "addresses" or "cloudRequests");
    }

    [Fact]
    public void Manifest_declares_add_by_address_and_refresh()
    {
        var actions = GoveeBridgeActor.ManifestDefinition.Actions;

        Assert.Equal(new[] { "add-device", "refresh-devices" }, actions.Select(a => a.Id));
        Assert.Equal("Add lamp by address", actions[0].Label);
        Assert.Equal(PluginActionKind.AddDevice, actions[0].Kind);
        var host = Assert.Single(actions[0].Inputs);
        Assert.Equal("host", host.Key);
        Assert.True(host.Required);
        Assert.Contains("LAN Control", actions[0].Description);

        Assert.Equal("Refresh devices", actions[1].Label);
        Assert.Equal(PluginActionKind.General, actions[1].Kind);
        Assert.Empty(actions[1].Inputs);
    }

    [Fact]
    public void Manifest_declares_the_address_as_a_device_setting()
    {
        var host = Assert.Single(GoveeBridgeActor.ManifestDefinition.DeviceSettings!);

        Assert.Equal("host", host.Key);
        Assert.Equal(PluginFieldType.Text, host.Type);
        Assert.False(host.IsSecret);
    }

    [Fact]
    public void Manifest_lists_are_plain_lists_because_they_cross_the_cluster()
    {
        var manifest = GoveeBridgeActor.ManifestDefinition;

        Assert.IsType<List<PluginField>>(manifest.Settings);
        Assert.IsType<List<PluginAction>>(manifest.Actions);
        Assert.IsType<List<PluginField>>(manifest.DeviceSettings);
        Assert.All(manifest.Actions, a => Assert.IsType<List<PluginField>>(a.Inputs));
    }

    [Fact]
    public void Registers_as_govee_with_its_manifest()
    {
        Bridge();

        var register = _registry.FishForMessage<RegisterPlugin>(_ => true);
        Assert.Equal("govee", register.PluginId);
        Assert.Same(GoveeBridgeActor.ManifestDefinition, register.Manifest);
    }

    // ── A lamp can be added by its address ──────────────────────────────────

    [Fact]
    public void A_lamp_that_answers_is_discovered_with_its_id_and_model_without_an_account()
    {
        _lan.Add(LampIp, Recorded.H60B0);
        var bridge = Bridge();

        var result = Run(bridge, "add-device", LampIp);

        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.Contains("Govee H60B0", result.Message);
        var device = ExpectDiscovered(Recorded.H60B0);
        Assert.Equal("govee", device.CommunicationType);
        Assert.Equal("H60B0", device.Metadata["model"]);
        Assert.Equal("Govee H60B0", device.Metadata["name"]);
        Assert.Equal("1.06.24", device.Metadata["firmware"]);
        Assert.Equal(DeviceClasses.Light, device.DeviceClass);
        // On/off, brightness, colour and colour temperature; no separate lights without a key.
        Assert.Equal(LocalOnlyKeys, Keys(device));
        Assert.IsType<List<CapabilityDescriptor>>(device.Capabilities);
        Assert.Equal(0, _cloud.Requests);

        // The address is kept in the plugin's own settings.
        var saved = ExpectSaved("addresses");
        Assert.Equal(LampIp, GoveeBridgeActor.ParseAddresses(saved["addresses"])[Recorded.H60B0]);
    }

    [Fact]
    public void A_lamp_added_by_address_can_be_switched_once_accepted()
    {
        _lan.Add(LampIp, Recorded.H60B0);
        var bridge = Bridge();
        Run(bridge, "add-device", LampIp);

        // What the host sends when the user accepts the discovered device.
        bridge.Tell(Accepted(Recorded.H60B0));
        bridge.Tell(SwitchOff(Recorded.H60B0));

        AwaitSentLocally(LampIp, GoveeLanMessages.Turn(false));
        Assert.Equal(0, _cloud.Requests);
        ExpectStatus(s => s.Detail == "1 lamp, 1 local, no account" && s.Status == "running" && s.DeviceCount == 1);
    }

    [Fact]
    public void When_nothing_answers_no_device_is_added_and_the_user_is_told_why()
    {
        var bridge = Bridge();

        var result = Run(bridge, "add-device", "192.168.1.200");

        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Contains("192.168.1.200", result.Message);
        Assert.Contains("LAN Control", result.Message);
        Assert.Contains("Govee app", result.Message);
        _discovered.ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    [Fact]
    public void An_address_is_required()
    {
        var bridge = Bridge();

        Assert.Equal(PluginActionOutcome.Error, Run(bridge, "add-device", "  ").Outcome);
    }

    [Fact]
    public void A_known_lamp_gets_the_new_address_and_no_second_device()
    {
        var deviceId = Guid.NewGuid();
        _lan.Add("192.168.1.99", Recorded.H60B0);
        var bridge = Bridge(Settings(addresses: $$"""{"{{Recorded.H60B0}}":"{{LampIp}}"}"""),
            new List<RegisterDeviceForPolling> { Accepted(Recorded.H60B0, deviceId) });
        // The accepted lamp is announced under its own device id.
        Assert.Equal(deviceId, ExpectDiscovered(Recorded.H60B0).DeviceId);

        var result = Run(bridge, "add-device", "192.168.1.99");

        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.Contains("already a device", result.Message);
        Assert.Contains("192.168.1.99", result.Message);
        _discovered.ExpectNoMsg(TimeSpan.FromMilliseconds(300));

        bridge.Tell(SwitchOff(Recorded.H60B0));
        AwaitSentLocally("192.168.1.99", GoveeLanMessages.Turn(false));
        Assert.Equal("192.168.1.99", GoveeBridgeActor.ParseAddresses(ExpectSaved("addresses")["addresses"])[Recorded.H60B0]);
    }

    [Fact]
    public void A_known_lamp_with_its_own_address_setting_keeps_it_and_the_user_is_told()
    {
        _lan.Add("192.168.1.99", Recorded.H60B0);
        _lan.Add("192.168.1.50", "AA:other");
        var bridge = Bridge(lamps: new List<RegisterDeviceForPolling> { Accepted(Recorded.H60B0, host: "192.168.1.50") });

        var result = Run(bridge, "add-device", "192.168.1.99");

        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.Contains("192.168.1.50", result.Message);
        Assert.Contains("device page", result.Message);
    }

    [Fact]
    public void With_a_key_a_lamp_added_by_address_gets_the_accounts_name_and_functions()
    {
        UseRecordedAccount();
        _lan.Add(LampIp, Recorded.H60B0);
        var bridge = Bridge(Settings(Key));
        ExpectDiscovered(Recorded.H6076);

        var result = Run(bridge, "add-device", LampIp);

        Assert.Contains("Uplighter Floor Lamp", result.Message);
        var device = ExpectDiscovered(Recorded.H60B0, d => d.Metadata.ContainsKey("firmware"));
        Assert.Equal("Uplighter Floor Lamp", device.Metadata["name"]);
        Assert.Contains("ripple_light", Keys(device));
    }

    [Fact]
    public void A_lamp_accepted_before_the_key_gets_its_account_functions_when_the_key_arrives()
    {
        UseRecordedAccount();
        var deviceId = Guid.NewGuid();
        _lan.Add(LampIp, Recorded.H60B0);
        var accepted = Accepted(Recorded.H60B0, deviceId);
        var bridge = Bridge(Settings(addresses: $$"""{"{{Recorded.H60B0}}":"{{LampIp}}"}"""),
            new List<RegisterDeviceForPolling> { accepted });
        Assert.Equal(LocalOnlyKeys, Keys(ExpectDiscovered(Recorded.H60B0)));

        bridge.Tell(new IntegrationConfigChanged("govee", true, Settings(Key)));

        // Same device, same stored settings, now with the lights and scenes of the account.
        var full = ExpectDiscovered(Recorded.H60B0, d => d.Capabilities.Count > 3);
        Assert.Equal(deviceId, full.DeviceId);
        Assert.Equal(accepted.Settings, full.Metadata);
        Assert.Equal(
            new[] { "light", "light_color", "light_color_temp", "ripple_light", "side_light", "bottom_light", "scene" },
            Keys(full));
        Assert.Equal(new[] { "Forest", "Sunrise" }, full.Capabilities.Single(c => c.Key == "scene").Values);
    }

    [Fact]
    public void Announcements_are_repeated_after_a_start_because_the_first_may_reach_nobody()
    {
        _lan.Add(LampIp, Recorded.H60B0);
        var deviceId = Guid.NewGuid();
        Bridge(Settings(addresses: $$"""{"{{Recorded.H60B0}}":"{{LampIp}}"}"""),
            new List<RegisterDeviceForPolling> { Accepted(Recorded.H60B0, deviceId) },
            Timings with { AnnounceDelay = TimeSpan.FromMilliseconds(150) });

        // Once at the start and three repeats, then no more.
        for (var i = 0; i < 4; i++)
            Assert.Equal(deviceId, _discovered.ExpectMsg<DeviceDiscovered>(TimeSpan.FromSeconds(3)).DeviceId);
        _discovered.ExpectNoMsg(TimeSpan.FromMilliseconds(500));
    }

    // ── Account devices are offered for onboarding ──────────────────────────

    [Fact]
    public void A_valid_key_offers_the_accounts_lights_with_their_names()
    {
        UseRecordedAccount();
        _cloud.Devices.Add(new GoveeCloudDevice("H5179", "AA:thermo", "Thermometer", "devices.types.thermometer", []));

        Bridge(Settings(Key));

        var seen = new Dictionary<string, DeviceDiscovered>();
        while (seen.Count < 3)
        {
            var d = _discovered.ExpectMsg<DeviceDiscovered>(TimeSpan.FromSeconds(5));
            seen[d.NativeId] = d;
        }
        Assert.Equal("Glump", seen[Recorded.H6199].Metadata["name"]);
        Assert.Equal("Uplighter Floor Lamp", seen[Recorded.H60B0].Metadata["name"]);
        Assert.Equal("Floor Lamp Basic", seen[Recorded.H6076].Metadata["name"]);
        Assert.Equal("H6076", seen[Recorded.H6076].Metadata["model"]);
        Assert.All(seen.Values, d => Assert.Equal(DeviceClasses.Light, d.DeviceClass));
        Assert.Contains("gradient", Keys(seen[Recorded.H6199]));
        Assert.Contains("scene", Keys(seen[Recorded.H60B0]));
        // What is not a light is not offered.
        _discovered.ExpectNoMsg(TimeSpan.FromMilliseconds(300));
        Assert.Equal(Key, _cloud.LastKey);

        ExpectStatus(s => s.Detail == "0 lamps, 0 local, account connected (3 lights)" && s.Status == "running");
    }

    [Fact]
    public void A_rejected_key_shows_as_an_error_and_local_lamps_keep_working()
    {
        _cloud.Failure = new GoveeCloudException(GoveeCloudError.KeyRejected, "Govee rejected the API key");
        _lan.Add(LampIp, Recorded.H60B0);

        var bridge = Bridge(Settings(Key, addresses: $$"""{"{{Recorded.H60B0}}":"{{LampIp}}"}"""),
            new List<RegisterDeviceForPolling> { Accepted(Recorded.H60B0) });

        var status = ExpectStatus(s => s.Status == "error");
        Assert.Contains("rejected the API key", status.ErrorMessage);
        Assert.Equal("1 lamp, 1 local, API key rejected", status.Detail);
        Assert.DoesNotContain(Key, status.ErrorMessage);

        bridge.Tell(SwitchOff(Recorded.H60B0));
        AwaitSentLocally(LampIp, GoveeLanMessages.Turn(false));
        // The refused key is not used for the lamps either.
        Assert.Equal(0, _cloud.StateRequests);
    }

    [Fact]
    public void A_corrected_key_clears_the_error()
    {
        _cloud.Failure = new GoveeCloudException(GoveeCloudError.KeyRejected, "Govee rejected the API key");
        var bridge = Bridge(Settings(Key));
        ExpectStatus(s => s.Status == "error");

        _cloud.Failure = null;
        UseRecordedAccount();
        bridge.Tell(new IntegrationConfigChanged("govee", true, Settings("better-key")));

        ExpectStatus(s => s.Status == "running" && s.Detail!.Contains("account connected (3 lights)"));
        Assert.Equal("better-key", _cloud.LastKey);
    }

    [Fact]
    public void An_unreachable_account_shows_as_degraded()
    {
        _cloud.Failure = new GoveeCloudException(GoveeCloudError.Failed, "Govee's servers could not be reached");

        Bridge(Settings(Key));

        var status = ExpectStatus(s => s.Status == "degraded");
        Assert.Contains("could not be reached", status.ErrorMessage);
        Assert.Equal("0 lamps, 0 local, account unavailable", status.Detail);
    }

    [Fact]
    public void Refresh_reads_the_account_again_and_a_new_snapshot_appears()
    {
        UseRecordedAccount();
        var deviceId = Guid.NewGuid();
        var bridge = Bridge(Settings(Key), new List<RegisterDeviceForPolling> { Accepted(Recorded.H60B0, deviceId) });
        var before = ExpectDiscovered(Recorded.H60B0, d => d.DeviceId == deviceId);
        Assert.DoesNotContain("snapshot", Keys(before));

        // A snapshot was saved in the Govee app.
        _cloud.Devices = Recorded.Devices().Select(d => d.Device != Recorded.H60B0 ? d : d with
        {
            Capabilities = d.Capabilities
                .Select(c => c.Instance == "snapshot" ? c with { Options = [new GoveeCloudOption("Evening", "3781")] } : c)
                .ToList(),
        }).ToList();
        var result = Run(bridge, "refresh-devices");

        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.Contains("3 lights", result.Message);
        Assert.Contains(result.Details!, line => line.Contains("Uplighter Floor Lamp"));
        Assert.IsType<List<string>>(result.Details);
        var after = ExpectDiscovered(Recorded.H60B0, d => d.Capabilities.Any(c => c.Key == "snapshot"));
        Assert.Equal(deviceId, after.DeviceId);
        Assert.Equal(new[] { "Evening" }, after.Capabilities.Single(c => c.Key == "snapshot").Values);
    }

    [Fact]
    public void Refresh_without_a_key_says_so()
    {
        var bridge = Bridge();

        var result = Run(bridge, "refresh-devices");

        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Contains("API key", result.Message);
    }

    [Fact]
    public void An_unknown_action_is_an_error()
    {
        var bridge = Bridge();

        Assert.Equal(PluginActionOutcome.Error, Run(bridge, "nope").Outcome);
    }

    [Fact]
    public void A_removed_key_takes_the_account_functions_away_again()
    {
        UseRecordedAccount();
        var deviceId = Guid.NewGuid();
        var bridge = Bridge(Settings(Key), new List<RegisterDeviceForPolling> { Accepted(Recorded.H60B0, deviceId) });
        ExpectDiscovered(Recorded.H60B0, d => d.DeviceId == deviceId && d.Capabilities.Count > 3);

        bridge.Tell(new IntegrationConfigChanged("govee", true, Settings()));

        var local = ExpectDiscovered(Recorded.H60B0, d => d.DeviceId == deviceId && d.Capabilities.Count == 3);
        Assert.Equal(LocalOnlyKeys, Keys(local));
    }

    // ── Lamps are found on the network ──────────────────────────────────────

    [Fact]
    public void An_account_lamp_found_on_a_range_is_controlled_locally_from_then_on()
    {
        UseRecordedAccount();
        _lan.Add("192.168.1.2", Recorded.H60B0);

        var bridge = Bridge(Settings(Key, ranges: "192.168.1.0/29"),
            new List<RegisterDeviceForPolling> { Accepted(Recorded.H60B0) });

        var saved = ExpectSaved("addresses");
        Assert.Equal("192.168.1.2", GoveeBridgeActor.ParseAddresses(saved["addresses"])[Recorded.H60B0]);
        bridge.Tell(SwitchOff(Recorded.H60B0));
        AwaitSentLocally("192.168.1.2", GoveeLanMessages.Turn(false));
        Assert.Empty(_cloud.Controls);
        ExpectStatus(s => s.Detail == "1 lamp, 1 local, account connected (3 lights)");
    }

    [Fact]
    public void Without_an_address_an_account_lamp_is_switched_through_the_account()
    {
        UseRecordedAccount();
        var bridge = Bridge(Settings(Key), new List<RegisterDeviceForPolling> { Accepted(Recorded.H60B0) });
        ExpectStatus(s => s.Detail == "1 lamp, 0 local, account connected (3 lights)");

        bridge.Tell(SwitchOff(Recorded.H60B0));

        AwaitAssert(() => Assert.Contains((Recorded.H60B0, GoveeCloudCommand.Power(false)), _cloud.Controls),
            TimeSpan.FromSeconds(5));
        Assert.Empty(_lan.Sent);
    }

    [Fact]
    public void A_lamp_that_answers_from_a_new_address_is_followed()
    {
        var deviceId = Guid.NewGuid();
        _lan.Add("192.168.1.2", Recorded.H60B0);
        var bridge = Bridge(Settings(ranges: "192.168.1.0/29"),
            new List<RegisterDeviceForPolling> { Accepted(Recorded.H60B0, deviceId) },
            Timings with { SweepInterval = TimeSpan.FromMilliseconds(200) });
        ExpectSaved("addresses");

        _lan.Move("192.168.1.2", "192.168.1.5");

        var saved = _registry.FishForMessage<UpdatePluginSettings>(
            u => u.Set.TryGetValue("addresses", out var json) && json.Contains("192.168.1.5"), TimeSpan.FromSeconds(5));
        Assert.Equal("govee", saved.PluginId);
        bridge.Tell(SwitchOff(Recorded.H60B0));
        AwaitSentLocally("192.168.1.5", GoveeLanMessages.Turn(false));
        // Still the one device: it was never announced under another id.
        Assert.All(_discovered.ReceiveWhile(TimeSpan.FromMilliseconds(300), m => m as DeviceDiscovered),
            d => Assert.Equal(deviceId, d!.DeviceId));
    }

    [Fact]
    public void An_unknown_lamp_found_on_a_range_is_offered()
    {
        _lan.Add("192.168.1.3", "AA:new:lamp", "H6076");

        Bridge(Settings(ranges: "192.168.1.0/29"));

        var device = ExpectDiscovered("AA:new:lamp");
        Assert.Equal("Govee H6076", device.Metadata["name"]);
        Assert.Equal("H6076", device.Metadata["model"]);
        Assert.Equal(LocalOnlyKeys, Keys(device));
    }

    [Fact]
    public void A_found_lamp_is_not_offered_again_at_every_search()
    {
        _lan.Add("192.168.1.3", "AA:new:lamp");

        Bridge(Settings(ranges: "192.168.1.0/29"), timings: Timings with { SweepInterval = TimeSpan.FromMilliseconds(100) });

        ExpectDiscovered("AA:new:lamp");
        AwaitAssert(() => Assert.True(_lan.Sweeps >= 3), TimeSpan.FromSeconds(5));
        _discovered.ExpectNoMsg(TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public void Without_a_range_nothing_is_searched()
    {
        _lan.Add(LampIp, Recorded.H60B0);
        _lan.Add("192.168.1.3", "AA:other");
        var bridge = Bridge();
        Run(bridge, "add-device", LampIp);
        bridge.Tell(Accepted(Recorded.H60B0));

        bridge.Tell(SwitchOff(Recorded.H60B0));

        // Only the lamp added by address is controlled locally.
        AwaitSentLocally(LampIp, GoveeLanMessages.Turn(false));
        ExpectNoMsg(TimeSpan.FromMilliseconds(300));
        Assert.Equal(0, _lan.Sweeps);
    }

    [Fact]
    public void A_stored_address_is_used_again_after_a_restart()
    {
        _lan.Add(LampIp, Recorded.H60B0);

        var bridge = Bridge(Settings(addresses: $$"""{"{{Recorded.H60B0}}":"{{LampIp}}"}"""),
            new List<RegisterDeviceForPolling> { Accepted(Recorded.H60B0) });
        bridge.Tell(SwitchOff(Recorded.H60B0));

        AwaitSentLocally(LampIp, GoveeLanMessages.Turn(false));
        Assert.Equal(0, _lan.Sweeps);
    }

    [Fact]
    public void A_devices_own_address_setting_wins_over_the_learned_one()
    {
        _lan.Add("192.168.1.50", Recorded.H60B0);

        var bridge = Bridge(Settings(addresses: $$"""{"{{Recorded.H60B0}}":"{{LampIp}}"}"""),
            new List<RegisterDeviceForPolling> { Accepted(Recorded.H60B0, host: "192.168.1.50") });
        bridge.Tell(SwitchOff(Recorded.H60B0));

        AwaitSentLocally("192.168.1.50", GoveeLanMessages.Turn(false));
    }

    [Fact]
    public void A_changed_device_setting_moves_the_lamp_without_a_second_device()
    {
        var deviceId = Guid.NewGuid();
        _lan.Add("192.168.1.50", Recorded.H60B0);
        var bridge = Bridge(Settings(addresses: $$"""{"{{Recorded.H60B0}}":"{{LampIp}}"}"""),
            new List<RegisterDeviceForPolling> { Accepted(Recorded.H60B0, deviceId) });

        // What the host sends after the user changed the setting on the device page.
        bridge.Tell(Accepted(Recorded.H60B0, deviceId, host: "192.168.1.50"));
        bridge.Tell(SwitchOff(Recorded.H60B0));

        AwaitSentLocally("192.168.1.50", GoveeLanMessages.Turn(false));
        ExpectStatus(s => s.Detail == "1 lamp, 1 local, no account");
    }

    [Fact]
    public void A_range_that_cannot_be_used_is_named_on_the_card()
    {
        Bridge(Settings(ranges: "192.168.1.0/29, 10.0.0.0/8"));

        var status = ExpectStatus(s => s.Status == "degraded");
        Assert.Contains("10.0.0.0/8", status.ErrorMessage);
        Assert.Contains("too large", status.ErrorMessage);
        // The usable range is still searched.
        AwaitAssert(() => Assert.True(_lan.Sweeps >= 1), TimeSpan.FromSeconds(5));
    }

    // ── Status and error states ─────────────────────────────────────────────

    [Fact]
    public void Without_lamps_and_key_the_card_says_so()
    {
        Bridge();

        var status = ExpectStatus(s => s.Detail is not null);
        Assert.Equal("0 lamps, 0 local, no account", status.Detail);
        Assert.Equal("running", status.Status);
        Assert.Null(status.ErrorMessage);
    }

    [Fact]
    public void A_socket_that_could_not_be_opened_is_reported_and_lamps_work_through_the_account()
    {
        UseRecordedAccount();
        _lan.BindError = "UDP port 4002 could not be opened (AddressAlreadyInUse)";
        _lan.Add(LampIp, Recorded.H60B0);

        var bridge = Bridge(Settings(Key, ranges: "192.168.1.0/29", addresses: $$"""{"{{Recorded.H60B0}}":"{{LampIp}}"}"""),
            new List<RegisterDeviceForPolling> { Accepted(Recorded.H60B0) });

        var status = ExpectStatus(s => s.Status == "degraded" && s.Detail!.Contains("account connected"));
        Assert.Contains("UDP port 4002 could not be opened", status.ErrorMessage);
        Assert.Contains("through the account only", status.ErrorMessage);
        Assert.Equal("1 lamp, 0 local, account connected (3 lights)", status.Detail);

        bridge.Tell(SwitchOff(Recorded.H60B0));
        AwaitAssert(() => Assert.Contains((Recorded.H60B0, GoveeCloudCommand.Power(false)), _cloud.Controls),
            TimeSpan.FromSeconds(5));
        Assert.Empty(_lan.Sent);
        Assert.Equal(0, _lan.Sweeps);

        var result = Run(bridge, "add-device", LampIp);
        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Contains("could not be opened", result.Message);
    }

    [Fact]
    public void Near_the_request_limit_the_card_says_so_and_commands_are_still_sent()
    {
        UseRecordedAccount();
        var today = GoveeRequestBudget.Format(new DateOnly(2026, 12, 6), GoveeRequestBudget.BackgroundStopAt - 4);

        // Reading the account at the start (the list and three scene lists) uses up the rest.
        var bridge = Bridge(Settings(Key, requests: today),
            new List<RegisterDeviceForPolling> { Accepted(Recorded.H60B0) });

        var status = ExpectStatus(s => s.Status == "degraded");
        Assert.Contains("daily request limit", status.ErrorMessage);
        Assert.Contains("paused until midnight UTC", status.ErrorMessage);
        Assert.Contains("commands are still sent", status.ErrorMessage);

        // Background requests have stopped: the lamp's state is not polled ...
        var asked = _cloud.StateRequests;
        ExpectNoMsg(TimeSpan.FromMilliseconds(300));
        Assert.Equal(asked, _cloud.StateRequests);
        // ... but a user command goes out.
        bridge.Tell(SwitchOff(Recorded.H60B0));
        AwaitAssert(() => Assert.Contains((Recorded.H60B0, GoveeCloudCommand.Power(false)), _cloud.Controls),
            TimeSpan.FromSeconds(5));

        // The next day the card is clear again.
        _clock.Advance(TimeSpan.FromDays(1));
        ExpectStatus(s => s.Status == "running");
    }

    [Fact]
    public void Too_many_requests_counts_as_limit_reached_whatever_the_count()
    {
        _cloud.Failure = new GoveeCloudException(GoveeCloudError.LimitReached, "The Govee account's request limit is reached");

        Bridge(Settings(Key));

        var status = ExpectStatus(s => s.Status == "degraded");
        Assert.Contains("daily request limit", status.ErrorMessage);
    }

    [Fact]
    public void The_request_count_is_stored_in_steps_and_on_a_new_day()
    {
        UseRecordedAccount();
        var bridge = Bridge(Settings(Key, requests: "2026-12-06:100"));
        ExpectStatus(s => s.Detail!.Contains("account connected"));

        // The start read the list and three scene lists: 104, not worth storing yet.
        _registry.ExpectMsg<RegisterPlugin>();
        _registry.ExpectNoMsg(TimeSpan.FromMilliseconds(300));

        // Each refresh is four more requests.
        for (var i = 0; i < 12; i++) Assert.Equal(PluginActionOutcome.Ok, Run(bridge, "refresh-devices").Outcome);

        var stored = ExpectSaved("cloudRequests")["cloudRequests"];
        Assert.True(GoveeRequestBudget.TryParse(stored, out var day, out var count));
        Assert.Equal(new DateOnly(2026, 12, 6), day);
        Assert.InRange(count, 100 + GoveeRequestBudget.SaveEvery, 152);

        _clock.Advance(TimeSpan.FromDays(1));
        Run(bridge, "refresh-devices");

        var next = _registry.FishForMessage<UpdatePluginSettings>(
            u => u.Set.TryGetValue("cloudRequests", out var v) && v.StartsWith("2026-12-07:"), TimeSpan.FromSeconds(5));
        Assert.Equal("2026-12-07:4", next.Set["cloudRequests"]);
    }

    [Fact]
    public void The_key_is_never_part_of_a_status_or_an_answer()
    {
        UseRecordedAccount();
        var bridge = Bridge(Settings(Key));

        var status = ExpectStatus(s => s.Detail!.Contains("account connected"));
        var result = Run(bridge, "refresh-devices");

        Assert.DoesNotContain(Key, status.Detail);
        Assert.DoesNotContain(Key, result.Message);
        Assert.All(result.Details!, line => Assert.DoesNotContain(Key, line));
    }
}
