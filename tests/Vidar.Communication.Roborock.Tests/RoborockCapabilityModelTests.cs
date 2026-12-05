using System.Text.Json;
using Vidar.Communication.Roborock;
using Vidar.Core.Capabilities;
using Xunit;
using Vidar.Core.Wire;

public class RoborockCapabilityModelTests
{
    private static IReadOnlyList<CapabilityDescriptor> Caps() =>
        RoborockModelRegistry.Capabilities("roborock.vacuum.a187");

    [Fact]
    public void Class_is_vacuum()
    {
        Assert.Equal(DeviceClasses.Vacuum, RoborockModelRegistry.DeviceClass);
        Assert.Equal(DeviceClasses.Vacuum, DeviceClassInference.Infer(Caps()));
    }

    [Fact]
    public void Types_follow_the_namespaced_keys()
    {
        Assert.All(Caps(), c => Assert.Equal(c.Key, c.Type));
        Assert.All(Caps(), c => Assert.StartsWith("vacuum.", c.Type));
    }

    [Fact]
    public void Kinds_are_declared_correctly()
    {
        var caps = Caps().ToDictionary(c => c.Key);

        Assert.Equal(ValueKind.String, caps["vacuum.state"].Kind);
        Assert.Equal(ValueKind.Numeric, caps["vacuum.battery"].Kind);
        Assert.Equal(ValueKind.Boolean, caps["vacuum.wasteWaterFull"].Kind);
        Assert.Equal(ValueKind.Numeric, caps["vacuum.fanPower"].Kind);
        Assert.Equal(ValueKind.String, caps["vacuum.cleanSegments"].Kind);
        Assert.Equal(ValueKind.Numeric, caps["vacuum.runScene"].Kind);
        // "Return to dock" and friends: momentary, no stored state.
        foreach (var key in new[] { "vacuum.start", "vacuum.stop", "vacuum.pause", "vacuum.dock", "vacuum.locate", "vacuum.resume" })
            Assert.Equal(ValueKind.Trigger, caps[key].Kind);
    }

    // Keys VacuumCard.tsx passes to cmd(...), listed literally:
    //   cmd('vacuum.cleanSegments', "16,17")      - selected room ids, comma separated
    //   cmd('vacuum.resume' | 'vacuum.start' | 'vacuum.pause' | 'vacuum.stop' | 'vacuum.dock' | 'vacuum.locate', true)
    //   cmd('vacuum.fanPower', number)            - the suction slider, bounded by the capability's min/max
    //   cmd('vacuum.runScene', sceneId)
    // A key the card sends that is not a commandable capability is rejected by command
    // validation and breaks the card.
    private static readonly string[] CardCommandKeys =
    [
        "vacuum.cleanSegments", "vacuum.resume", "vacuum.start", "vacuum.pause", "vacuum.stop",
        "vacuum.dock", "vacuum.locate", "vacuum.fanPower", "vacuum.runScene",
    ];

    [Fact]
    public void Every_key_the_card_sends_is_a_commandable_capability()
    {
        foreach (var key in CardCommandKeys)
            Assert.True(Assert.Single(Caps(), c => c.Key == key).Commandable, $"{key} must be commandable");
    }

    [Fact]
    public void The_values_the_card_sends_pass_validation_and_build_a_command()
    {
        var caps = Caps();

        (string Key, object Value)[] sent =
        [
            ("vacuum.cleanSegments", "16,17"),
            ("vacuum.start", true), ("vacuum.resume", true), ("vacuum.pause", true), ("vacuum.stop", true),
            ("vacuum.dock", true), ("vacuum.locate", true),
            ("vacuum.fanPower", 101d), ("vacuum.fanPower", 106d),
            ("vacuum.runScene", 4455667d),
        ];

        foreach (var (key, value) in sent)
        {
            var check = CommandValidator.Check(caps, key, value);
            Assert.True(check.Ok, $"{key}: {check.Message}");

            var payload = RoborockCommandBuilder.Build(key, CapabilityValue.From(check.Normalized));
            Assert.NotNull(payload);
            using var doc = JsonDocument.Parse(payload!);
            Assert.Equal(key, doc.RootElement.GetProperty("capability").GetString());
        }

        Assert.Equal(CommandValidator.OutOfRange, CommandValidator.Check(caps, "vacuum.fanPower", 110d).Code);
        Assert.Equal(CommandValidator.NotCommandable, CommandValidator.Check(caps, "vacuum.state", "cleaning").Code);
    }
}
