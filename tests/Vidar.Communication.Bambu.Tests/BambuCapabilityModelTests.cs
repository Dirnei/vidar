using Vidar.Communication.Bambu;
using Vidar.Core.Capabilities;
using Xunit;
using Vidar.Core.Wire;

namespace Vidar.Communication.Bambu.Tests;

public class BambuCapabilityModelTests
{
    private const string Report = """
    { "print": {
        "gcode_state": "RUNNING", "mc_percent": 42, "mc_remaining_time": 88,
        "nozzle_temper": 220.0, "nozzle_target_temper": 220.0, "bed_temper": 60.0, "bed_target_temper": 60.0,
        "cooling_fan_speed": "15", "spd_lvl": 2,
        "lights_report": [ { "node": "chamber_light", "mode": "on" } ],
        "hms": [],
        "ams": { "tray_now": "0", "ams": [ { "tray": [ { "tray_type": "PLA", "tray_color": "FF0000FF", "remain": 75 } ] } ] }
    } }
    """;

    private static Dictionary<string, CapabilityDescriptor> Caps() =>
        BambuStateMapper.BuildCapabilities(Report).ToDictionary(c => c.Key);

    [Fact]
    public void Class_is_printer() => Assert.Equal(DeviceClasses.Printer, BambuStateMapper.DeviceClass);

    [Fact]
    public void Every_capability_declares_a_generic_type_and_its_real_kind()
    {
        var caps = Caps();

        Assert.All(caps.Values, c => Assert.Equal(CapabilityTypes.Generic, c.Type));
        Assert.All(caps.Values, c => Assert.NotNull(c.Kind));

        Assert.Equal(ValueKind.String, caps["state"].Kind);
        Assert.Equal(ValueKind.Numeric, caps["progress"].Kind);
        Assert.Equal(ValueKind.Boolean, caps["has_error"].Kind);
        Assert.Equal(ValueKind.String, caps["ams_tray_0_type"].Kind);
        Assert.Equal(ValueKind.Numeric, caps["ams_tray_0_remain"].Kind);

        // Targets and the fan: numbers with their ranges.
        Assert.Equal(ValueKind.Numeric, caps["nozzle_target"].Kind);
        Assert.Equal(300, caps["nozzle_target"].Max);
        Assert.Equal(ValueKind.Numeric, caps["bed_target"].Kind);
        Assert.Equal(ValueKind.Numeric, caps["fan_cooling"].Kind);
        Assert.Equal(ValueKind.Boolean, caps["light_chamber"].Kind);

        // Momentary commands are triggers, not booleans.
        foreach (var key in new[] { "print_pause", "print_resume", "print_stop", "home", "ams_load", "ams_unload", "camera_snapshot" })
            Assert.Equal(ValueKind.Trigger, caps[key].Kind);
    }

    private static Dictionary<string, CapabilityDescriptor> FixtureCaps() =>
        BambuStateMapper.BuildCapabilities(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "x1c-report.json")))
            .ToDictionary(c => c.Key);

    [Fact]
    public void History_declarations_one_capability_of_each_kind()
    {
        var caps = FixtureCaps();

        // No history: fixed or descriptive values.
        Assert.False(caps["nozzle_diameter"].History!.Record);
        Assert.False(caps["ams_tray_0_type"].History!.Record);
        Assert.False(caps["ams_tray_0_color"].History!.Record);

        // Tolerance and interval: temperatures.
        Assert.Equal(2, caps["nozzle_temp"].History!.Tolerance);
        Assert.Equal(30, caps["nozzle_temp"].History!.MinIntervalSeconds);
        Assert.True(caps["nozzle_temp"].History!.Record);
        Assert.Equal(1, caps["chamber_temp"].History!.Tolerance);

        // Interval only: fans (also the commandable one), counters, the signal text.
        Assert.Equal(30, caps["fan_cooling"].History!.MinIntervalSeconds);
        Assert.True(caps["fan_cooling"].Commandable);
        Assert.Null(caps["fan_aux"].History!.Tolerance);
        Assert.Equal(60, caps["layer_current"].History!.MinIntervalSeconds);
        Assert.Equal(300, caps["wifi_signal"].History!.MinIntervalSeconds);

        // Not declared: recorded whenever it changes.
        foreach (var key in new[] { "state", "progress", "job_name", "nozzle_target", "has_error", "light_chamber", "ams_tray_0_remain", "ams_active_tray" })
            Assert.Null(caps[key].History);

        // Nothing is kept forever.
        Assert.All(caps.Values, c => Assert.False(c.History?.KeepForever ?? false));
    }

    [Fact]
    public void Declared_descriptors_survive_the_platform_upgrade_untouched()
    {
        var caps = BambuStateMapper.BuildCapabilities(Report);

        var upgraded = CapabilityUpgrade.UpgradeAll(caps);

        for (var i = 0; i < caps.Count; i++) Assert.Same(caps[i], upgraded[i]);
    }

    // Keys BambuPrinterCard.tsx passes to cmd(...) (through press(...) and directly), listed
    // literally:
    //   press('print_resume' | 'print_pause' | 'print_stop' | 'home', true)
    //   press('light_chamber', bool)
    //   cmd('print_speed_profile', 1..4)
    // A key the card sends that is not a commandable capability is rejected by command
    // validation and breaks the card.
    private static readonly string[] CardCommandKeys =
        ["print_resume", "print_pause", "print_stop", "light_chamber", "home", "print_speed_profile"];

    [Fact]
    public void Every_key_the_card_sends_is_a_commandable_capability()
    {
        var caps = BambuStateMapper.BuildCapabilities(Report);

        foreach (var key in CardCommandKeys)
            Assert.True(Assert.Single(caps, c => c.Key == key).Commandable, $"{key} must be commandable");
    }

    [Fact]
    public void The_values_the_card_sends_pass_validation_and_build_a_command()
    {
        var caps = BambuStateMapper.BuildCapabilities(Report);

        foreach (var key in new[] { "print_resume", "print_pause", "print_stop", "home" })
        {
            var check = CommandValidator.Check(caps, key, true);
            Assert.True(check.Ok, check.Message);
            Assert.NotNull(BambuCommandBuilder.Build(key, CapabilityValue.From(check.Normalized)));
        }

        foreach (var on in new[] { true, false })
        {
            var check = CommandValidator.Check(caps, "light_chamber", on);
            Assert.True(check.Ok, check.Message);
            Assert.Contains(on ? "\"led_mode\":\"on\"" : "\"led_mode\":\"off\"", BambuCommandBuilder.Build("light_chamber", CapabilityValue.From(check.Normalized)));
        }

        for (var level = 1d; level <= 4d; level++)
        {
            var check = CommandValidator.Check(caps, "print_speed_profile", level);
            Assert.True(check.Ok, check.Message);
            Assert.Contains($"\"param\":\"{level:0}\"", BambuCommandBuilder.Build("print_speed_profile", CapabilityValue.From(check.Normalized)));
        }
        Assert.Equal(CommandValidator.OutOfRange, CommandValidator.Check(caps, "print_speed_profile", 5d).Code);
    }
}
