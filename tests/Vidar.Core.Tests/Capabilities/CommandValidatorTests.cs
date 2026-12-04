using Vidar.Core.Capabilities;

namespace Vidar.Core.Tests.Capabilities;

public sealed class CommandValidatorTests
{
    private static readonly List<CapabilityDescriptor> Caps = CapabilityUpgrade.UpgradeAll(new List<CapabilityDescriptor>
    {
        new() { Key = "switch", Label = "Switch", Unit = UnitType.OnOff, Commandable = true },
        new() { Key = "temperature", Label = "Temperature", Unit = UnitType.Celsius },
        new() { Key = "cover", Label = "Cover", Unit = UnitType.Percent, Commandable = true, Min = 0, Max = 100 },
        new() { Key = "free", Label = "Free Number", Unit = UnitType.Number, Commandable = true },
        new()
        {
            Key = "mode", Label = "Mode", Unit = UnitType.Number, Commandable = true,
            Options = new List<CapabilityOption> { new(1, "Straight"), new(2, "Natural"), new(3, "Sleep") },
        },
        new() { Key = "zone", Label = "Zone", Unit = UnitType.Text, Commandable = true },
        new()
        {
            Key = "preset", Label = "Preset", Unit = UnitType.Text, Commandable = true,
            Kind = ValueKind.Enum, Values = new List<string> { "eco", "comfort", "off" },
        },
        new() { Key = "dock", Label = "Return to dock", Unit = UnitType.Action, Commandable = true },
        new()
        {
            Key = "light", Label = "Light", Unit = UnitType.OnOff, Commandable = true, Kind = ValueKind.Composite,
            Fields = new List<CapabilityField>
            {
                new() { Key = "on", Label = "On", Kind = ValueKind.Boolean, Commandable = true },
                new() { Key = "brightness", Label = "Brightness", Kind = ValueKind.Numeric, Unit = UnitType.Percent, Commandable = true, Min = 0, Max = 100 },
                new() { Key = "effect", Label = "Effect", Kind = ValueKind.Enum, Commandable = true, Values = new List<string> { "none", "blink" } },
                new() { Key = "color_mode", Label = "Color Mode", Kind = ValueKind.String },
            },
        },
    });

    private static CommandCheck Check(string key, object? value) => CommandValidator.Check(Caps, key, value);

    private static void AssertRejected(CommandCheck check, string code)
    {
        Assert.False(check.Ok);
        Assert.Equal(code, check.Code);
        Assert.False(string.IsNullOrWhiteSpace(check.Message));
        Assert.Null(check.Normalized);
    }

    private static void AssertAccepted(CommandCheck check, object? normalized)
    {
        Assert.True(check.Ok, check.Message);
        Assert.Null(check.Code);
        Assert.Null(check.Message);
        Assert.Equal(normalized, check.Normalized);
    }

    // --- unknown_capability ---

    [Fact] public void KnownCapability_Passes() => AssertAccepted(Check("switch", true), true);

    [Fact]
    public void UnknownCapability_IsRejected_NamingTheKey()
    {
        var check = Check("nope", true);
        AssertRejected(check, CommandValidator.UnknownCapability);
        Assert.Contains("nope", check.Message);
    }

    // --- not_commandable ---

    [Fact]
    public void ReadOnlyCapability_IsRejected()
    {
        var check = Check("temperature", 21.5);
        AssertRejected(check, CommandValidator.NotCommandable);
        Assert.Contains("Temperature", check.Message);
        Assert.Contains("not commandable", check.Message);
    }

    // --- wrong_type ---

    [Fact]
    public void TextToABoolean_IsRejected_SayingABooleanIsExpected()
    {
        var check = Check("switch", "on");
        AssertRejected(check, CommandValidator.WrongType);
        Assert.Contains("boolean", check.Message);
    }

    [Fact] public void NumberToABoolean_IsRejected() => AssertRejected(Check("switch", 1L), CommandValidator.WrongType);

    [Fact] public void NullToABoolean_IsRejected() => AssertRejected(Check("switch", null), CommandValidator.WrongType);

    [Fact] public void TextToANumber_IsRejected() => AssertRejected(Check("cover", "40"), CommandValidator.WrongType);

    [Fact] public void BooleanToANumber_IsRejected() => AssertRejected(Check("cover", true), CommandValidator.WrongType);

    [Fact] public void NumberToText_IsRejected() => AssertRejected(Check("zone", 3L), CommandValidator.WrongType);

    [Fact] public void Text_Passes() => AssertAccepted(Check("zone", "kitchen"), "kitchen");

    // --- numbers: long and double, range ---

    [Fact] public void Long_IsAcceptedForANumber_AndStaysLong() => AssertAccepted(Check("cover", 40L), 40L);

    [Fact] public void Double_IsAcceptedForANumber_AndStaysDouble() => AssertAccepted(Check("cover", 40.5), 40.5);

    [Fact] public void Int_IsAcceptedForANumber() => AssertAccepted(Check("cover", 40), 40);

    [Fact] public void RangeBounds_AreInclusive()
    {
        AssertAccepted(Check("cover", 0L), 0L);
        AssertAccepted(Check("cover", 100L), 100L);
    }

    [Fact] public void NumberWithoutRange_AcceptsAnything() => AssertAccepted(Check("free", 123456L), 123456L);

    [Theory]
    [InlineData(150L)]
    [InlineData(-1L)]
    public void OutOfRange_IsRejected_StatingTheRange(long value)
    {
        var check = Check("cover", value);
        AssertRejected(check, CommandValidator.OutOfRange);
        Assert.Contains("Cover", check.Message);
        Assert.Contains("between 0 and 100", check.Message);
    }

    [Fact] public void OutOfRangeDouble_IsRejected() => AssertRejected(Check("cover", 100.5), CommandValidator.OutOfRange);

    // --- not_an_option: numeric choices and enum values ---

    [Fact] public void NumericChoice_Passes_AsLong() => AssertAccepted(Check("mode", 2L), 2L);

    [Fact] public void NumericChoice_Passes_AsDouble() => AssertAccepted(Check("mode", 2.0), 2.0);

    [Fact]
    public void NumberThatIsNotAChoice_IsRejected_ListingTheChoices()
    {
        var check = Check("mode", 7L);
        AssertRejected(check, CommandValidator.NotAnOption);
        Assert.Contains("1 (Straight)", check.Message);
        Assert.Contains("3 (Sleep)", check.Message);
    }

    [Fact] public void EnumValue_Passes() => AssertAccepted(Check("preset", "eco"), "eco");

    [Fact]
    public void UnknownEnumValue_IsRejected_ListingTheValues()
    {
        var check = Check("preset", "turbo");
        AssertRejected(check, CommandValidator.NotAnOption);
        Assert.Contains("eco, comfort, off", check.Message);
    }

    [Fact] public void NumberToAnEnum_IsRejected() => AssertRejected(Check("preset", 1L), CommandValidator.WrongType);

    // --- trigger ---

    [Fact] public void Trigger_WithoutAValue_Passes_AndForwardsTrue() => AssertAccepted(Check("dock", null), true);

    [Fact] public void Trigger_WithAValue_Passes_AndForwardsTrue() => AssertAccepted(Check("dock", "anything"), true);

    [Fact]
    public void ActionUnit_WithoutADeclaredKind_StillValidatesAsATrigger()
    {
        var raw = new List<CapabilityDescriptor>
        {
            new() { Key = "dock", Label = "Dock", Unit = UnitType.Action, Commandable = true },
        };
        AssertAccepted(CommandValidator.Check(raw, "dock", null), true);
    }

    // --- composite ---

    private static Dictionary<string, object> Obj(params (string Key, object Value)[] fields) =>
        fields.ToDictionary(f => f.Key, f => f.Value);

    [Fact]
    public void Composite_WithOneField_Passes_AndForwardsAFlatDictionary()
    {
        var check = Check("light", Obj(("brightness", 40L)));

        Assert.True(check.Ok, check.Message);
        var normalized = Assert.IsType<Dictionary<string, object>>(check.Normalized);
        Assert.Equal(40L, Assert.Single(normalized).Value);
        Assert.Equal("brightness", normalized.Keys.Single());
    }

    [Fact]
    public void Composite_WithSeveralFields_Passes()
    {
        var check = Check("light", Obj(("on", true), ("brightness", 55.0), ("effect", "blink")));

        Assert.True(check.Ok, check.Message);
        var normalized = Assert.IsType<Dictionary<string, object>>(check.Normalized);
        Assert.Equal(3, normalized.Count);
        Assert.Equal(true, normalized["on"]);
        Assert.Equal(55.0, normalized["brightness"]);
        Assert.Equal("blink", normalized["effect"]);
    }

    [Fact]
    public void Composite_UnknownField_IsRejected_NamingTheField()
    {
        var check = Check("light", Obj(("color_temp", 300L)));
        AssertRejected(check, CommandValidator.UnknownField);
        Assert.Contains("color_temp", check.Message);
    }

    [Fact]
    public void Composite_NonCommandableField_IsRejected()
    {
        var check = Check("light", Obj(("color_mode", "xy")));
        AssertRejected(check, CommandValidator.FieldNotCommandable);
        Assert.Contains("Color Mode", check.Message);
    }

    [Fact] public void Composite_CommandableField_Passes() => Assert.True(Check("light", Obj(("on", false))).Ok);

    [Fact]
    public void Composite_EmptyObject_IsRejected() =>
        AssertRejected(Check("light", new Dictionary<string, object>()), CommandValidator.EmptyComposite);

    [Theory]
    [InlineData(true)]
    [InlineData(40L)]
    [InlineData("{\"on\":true}")]
    public void Composite_BareScalar_IsRejected_SayingAnObjectIsExpected(object value)
    {
        var check = Check("light", value);
        AssertRejected(check, CommandValidator.WrongType);
        Assert.Contains("object of fields", check.Message);
    }

    [Fact] public void Composite_Null_IsRejected() => AssertRejected(Check("light", null), CommandValidator.WrongType);

    [Fact]
    public void Composite_FieldOfTheWrongType_IsRejected() =>
        AssertRejected(Check("light", Obj(("on", "yes"))), CommandValidator.WrongType);

    [Fact]
    public void Composite_FieldOutOfRange_IsRejected_NamingCapabilityAndField()
    {
        var check = Check("light", Obj(("brightness", 150L)));
        AssertRejected(check, CommandValidator.OutOfRange);
        Assert.Contains("Light", check.Message);
        Assert.Contains("Brightness", check.Message);
        Assert.Contains("between 0 and 100", check.Message);
    }

    [Fact]
    public void Composite_FieldNotAnOption_IsRejected() =>
        AssertRejected(Check("light", Obj(("effect", "strobe"))), CommandValidator.NotAnOption);

    [Fact]
    public void Composite_NestedObject_IsRejected() =>
        AssertRejected(Check("light", Obj(("brightness", Obj(("x", 1L))))), CommandValidator.WrongType);

    [Fact]
    public void Composite_OneBadField_RejectsTheWholeCommand()
    {
        var check = Check("light", Obj(("on", true), ("brightness", 400L)));
        AssertRejected(check, CommandValidator.OutOfRange);
    }

    [Fact]
    public void LegacyLight_WithoutDeclaredFields_AcceptsOnAndBrightness_Only()
    {
        var legacy = new List<CapabilityDescriptor>
        {
            new() { Key = "light", Label = "Light", Unit = UnitType.OnOff, Commandable = true },
        };

        Assert.True(CommandValidator.Check(legacy, "light", Obj(("on", true))).Ok);
        Assert.True(CommandValidator.Check(legacy, "light", Obj(("brightness", 40L))).Ok);
        AssertRejected(CommandValidator.Check(legacy, "light", Obj(("color_temp", 300L))), CommandValidator.UnknownField);
        AssertRejected(CommandValidator.Check(legacy, "light", true), CommandValidator.WrongType);
    }
}
