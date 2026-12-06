using Vidar.Core.Capabilities;

namespace Vidar.Communication.Govee.Tests;

// Built from the account's recorded device list (Fixtures/devices.json).
public class GoveeCapabilitiesTests
{
    private static GoveeCloudDevice Declaration(string sku) =>
        GoveeCloudClient.ParseDevices(File.ReadAllText("Fixtures/devices.json")).Single(d => d.Sku == sku);

    private static GoveeAccountDevice Account(string sku, params string[] scenes) =>
        GoveeAccountDevice.From(Declaration(sku), scenes.Select(s => new GoveeCloudOption(s, "1")));

    [Fact]
    public void Without_a_declaration_a_lamp_has_the_local_set()
    {
        var caps = GoveeCapabilities.Build(null);

        Assert.Equal(new[] { "light", "light_color", "light_color_temp" }, caps.Select(c => c.Key));
        var temperature = caps[2];
        Assert.Equal(2700, temperature.Min);
        Assert.Equal(6500, temperature.Max);
    }

    [Fact]
    public void The_light_has_the_shape_the_light_card_expects()
    {
        var caps = GoveeCapabilities.LocalOnly();

        var light = caps[0];
        Assert.Equal(CapabilityTypes.Light, light.Type);
        Assert.Equal(ValueKind.Composite, light.Kind);
        Assert.True(light.Commandable);
        Assert.Equal(new[] { "on", "brightness" }, light.Fields!.Select(f => f.Key));
        Assert.All(light.Fields!, f => Assert.True(f.Commandable));
        Assert.Equal(ValueKind.Boolean, light.Fields![0].Kind);
        Assert.Equal(1, light.Fields![1].Min);
        Assert.Equal(100, light.Fields![1].Max);

        var color = caps[1];
        Assert.Equal(CapabilityTypes.LightColor, color.Type);
        Assert.Equal(ValueKind.String, color.Kind);
        Assert.True(color.Commandable);

        var temperature = caps[2];
        Assert.Equal(CapabilityTypes.LightColorTemperature, temperature.Type);
        Assert.Equal(ValueKind.Numeric, temperature.Kind);
        Assert.True(temperature.Commandable);
    }

    [Fact]
    public void Lists_are_plain_lists_because_they_cross_the_cluster()
    {
        var caps = GoveeCapabilities.Build(Account("H60B0", "Forest"));

        Assert.IsType<List<CapabilityDescriptor>>(caps);
        Assert.IsType<List<CapabilityField>>(caps[0].Fields);
        Assert.IsType<List<string>>(caps.Single(c => c.Key == "scene").Values);
    }

    [Fact]
    public void H60B0_has_its_three_lights_and_no_dream_view()
    {
        var caps = GoveeCapabilities.Build(Account("H60B0"));

        Assert.Equal(
            new[] { "light", "light_color", "light_color_temp", "ripple_light", "side_light", "bottom_light" },
            caps.Select(c => c.Key));
        Assert.Equal(new[] { "Ripple Light", "Side Light", "Bottom Light" }, caps.Skip(3).Select(c => c.Label));
        Assert.All(caps.Skip(3), c =>
        {
            Assert.Equal(CapabilityTypes.Switch, c.Type);
            Assert.Equal(ValueKind.Boolean, c.Kind);
            Assert.True(c.Commandable);
        });
        var temperature = caps[2];
        Assert.Equal(2700, temperature.Min);
        Assert.Equal(6500, temperature.Max);
    }

    [Fact]
    public void H6199_has_a_gradient_switch_and_its_own_colour_temperature_range()
    {
        var caps = GoveeCapabilities.Build(Account("H6199"));

        Assert.Equal(new[] { "light", "light_color", "light_color_temp", "gradient" }, caps.Select(c => c.Key));
        Assert.Equal("Gradient", caps[3].Label);
        Assert.Equal(2000, caps[2].Min);
        Assert.Equal(9000, caps[2].Max);
    }

    [Fact]
    public void H6076_has_a_gradient_switch_and_its_own_colour_temperature_range()
    {
        var caps = GoveeCapabilities.Build(Account("H6076"));

        Assert.Equal(new[] { "light", "light_color", "light_color_temp", "gradient" }, caps.Select(c => c.Key));
        Assert.Equal(2200, caps[2].Min);
        Assert.Equal(6500, caps[2].Max);
    }

    [Fact]
    public void Toggles_keep_the_instance_the_account_knows_them_by()
    {
        var toggles = GoveeCapabilities.Toggles(Declaration("H60B0"));

        Assert.Equal(new[]
        {
            new GoveeToggle("ripple_light", "Ripple Light", "rippleLightToggle"),
            new GoveeToggle("side_light", "Side Light", "sideLightToggle"),
            new GoveeToggle("bottom_light", "Bottom Light", "bottomLightToggle"),
        }, toggles);
    }

    [Fact]
    public void Scenes_are_a_choice_by_name()
    {
        var caps = GoveeCapabilities.Build(Account("H60B0", "Forest", "Sunrise", "Forest"));

        var scene = caps.Single(c => c.Key == "scene");
        Assert.Equal(CapabilityTypes.Scene, scene.Type);
        Assert.Equal(ValueKind.Enum, scene.Kind);
        Assert.True(scene.Commandable);
        Assert.Equal(new[] { "Forest", "Sunrise" }, scene.Values);
    }

    [Fact]
    public void A_choice_without_entries_is_not_declared()
    {
        // The recorded account has no snapshot saved, and no scenes were handed in.
        var caps = GoveeCapabilities.Build(Account("H60B0"));

        Assert.DoesNotContain(caps, c => c.Key is "scene" or "snapshot");
    }

    [Fact]
    public void Snapshots_come_from_the_options_of_the_declaration()
    {
        var declaration = Declaration("H60B0");
        var withSnapshots = declaration with
        {
            Capabilities = declaration.Capabilities
                .Select(c => c.Instance == "snapshot"
                    ? c with { Options = [new GoveeCloudOption("Evening", "3781"), new GoveeCloudOption("Movie", "3782")] }
                    : c)
                .ToList(),
        };

        var account = GoveeAccountDevice.From(withSnapshots, []);
        var snapshot = GoveeCapabilities.Build(account).Single(c => c.Key == "snapshot");

        Assert.Equal(new[] { "Evening", "Movie" }, snapshot.Values);
        Assert.Equal(ValueKind.Enum, snapshot.Kind);
        Assert.Equal("3782", account.Snapshots["Movie"]);
    }

    [Theory]
    [InlineData("rippleLightToggle", "ripple_light", "Ripple Light")]
    [InlineData("gradientToggle", "gradient", "Gradient")]
    [InlineData("nightlight", "nightlight", "Nightlight")]
    public void A_toggle_is_named_after_its_instance(string instance, string key, string label)
    {
        Assert.Equal(key, GoveeCapabilities.ToggleKey(instance));
        Assert.Equal(label, GoveeCapabilities.ToggleLabel(instance));
    }

    [Theory]
    [InlineData("#ffb236", 255, 178, 54)]
    [InlineData("FFB236", 255, 178, 54)]
    [InlineData(" #000000 ", 0, 0, 0)]
    public void A_colour_is_read_from_hex(string text, int r, int g, int b)
    {
        Assert.True(GoveeCapabilities.TryParseHex(text, out var pr, out var pg, out var pb));
        Assert.Equal((r, g, b), (pr, pg, pb));
    }

    [Theory]
    [InlineData("")]
    [InlineData("#fff")]
    [InlineData("#gggggg")]
    [InlineData(null)]
    public void What_is_not_a_hex_colour_is_refused(string? text) =>
        Assert.False(GoveeCapabilities.TryParseHex(text, out _, out _, out _));

    [Fact]
    public void A_colour_is_written_as_lower_case_hex() =>
        Assert.Equal("#ffb236", GoveeCapabilities.ToHex(255, 178, 54));
}
