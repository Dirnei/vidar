using Newtonsoft.Json;
using Vidar.Core.Capabilities;

namespace Vidar.Core.Tests.Capabilities;

public sealed class CapabilityDescriptorTests
{
    [Fact]
    public void ValueKind_Members_KeepTheirPersistedPositions()
    {
        Assert.Equal(0, (int)ValueKind.Numeric);
        Assert.Equal(1, (int)ValueKind.Boolean);
        Assert.Equal(2, (int)ValueKind.String);
        Assert.Equal(3, (int)ValueKind.Enum);
        Assert.Equal(4, (int)ValueKind.Composite);
        Assert.Equal(5, (int)ValueKind.Trigger);
    }

    [Fact]
    public void History_IsNotDeclaredByDefault()
    {
        Assert.Null(new CapabilityDescriptor { Key = "k", Label = "K" }.History);
    }

    [Fact]
    public void HistoryDeclaration_Defaults_MeanRecordOnChange()
    {
        var history = new CapabilityHistory();

        Assert.True(history.Record);
        Assert.Null(history.Tolerance);
        Assert.Null(history.MinIntervalSeconds);
        Assert.False(history.KeepForever);
    }

    [Fact]
    public void Upgrade_KeepsTheHistoryDeclaration()
    {
        var declared = new CapabilityHistory { KeepForever = true };
        var upgraded = CapabilityUpgrade.Upgrade(
            new CapabilityDescriptor { Key = "temperature", Label = "T", Unit = UnitType.Celsius, History = declared });

        Assert.NotNull(upgraded.Type);
        Assert.Same(declared, upgraded.History);
    }

    [Theory]
    [InlineData(ValueKind.Numeric)]
    [InlineData(ValueKind.Boolean)]
    [InlineData(ValueKind.String)]
    [InlineData(ValueKind.Enum)]
    [InlineData(ValueKind.Composite)]
    [InlineData(ValueKind.Trigger)]
    public void DeclaredKind_Wins_OverTheUnit(ValueKind declared)
    {
        // OnOff alone would say Boolean; Celsius alone would say Numeric.
        var onOff = new CapabilityDescriptor { Key = "k", Label = "K", Unit = UnitType.OnOff, Kind = declared };
        var celsius = new CapabilityDescriptor { Key = "k", Label = "K", Unit = UnitType.Celsius, Kind = declared };

        Assert.Equal(declared, onOff.ValueKind);
        Assert.Equal(declared, celsius.ValueKind);
    }

    public static IEnumerable<object[]> AllUnits() =>
        Enum.GetValues<UnitType>().Select(u => new object[] { u });

    [Theory]
    [MemberData(nameof(AllUnits))]
    public void UndeclaredKind_FallsBackToTheUnit_ForEveryUnitType(UnitType unit)
    {
        var cap = new CapabilityDescriptor { Key = "k", Label = "K", Unit = unit };

        Assert.Null(cap.Kind);
        Assert.Equal(Units.KindOf(unit), cap.ValueKind);
    }

    [Theory]
    [InlineData(UnitType.Watts, ValueKind.Numeric)]
    [InlineData(UnitType.Number, ValueKind.Numeric)]
    [InlineData(UnitType.Minutes, ValueKind.Numeric)]
    [InlineData(UnitType.OnOff, ValueKind.Boolean)]
    [InlineData(UnitType.YesNo, ValueKind.Boolean)]
    [InlineData(UnitType.Action, ValueKind.Boolean)]
    [InlineData(UnitType.Text, ValueKind.String)]
    [InlineData(UnitType.Url, ValueKind.String)]
    public void Fallback_IsUnchanged(UnitType unit, ValueKind expected)
    {
        Assert.Equal(expected, new CapabilityDescriptor { Key = "k", Label = "K", Unit = unit }.ValueKind);
    }

    // Descriptors cross the cluster through Newtonsoft with type names. A collection type that
    // lives in a worker assembly (what a collection expression can compile to) cannot be loaded
    // by the host, so every type name on the wire must come from Vidar.Core or the BCL.
    [Fact]
    public void Descriptor_WithFieldsValuesAndOptions_RoundTripsWithOnlyCoreAndSystemTypeNames()
    {
        var settings = new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.All };
        var original = new CapabilityDescriptor
        {
            Key = "light", Label = "Light", Unit = UnitType.OnOff, Commandable = true,
            Type = CapabilityTypes.Light, Kind = ValueKind.Composite, Step = 1,
            Values = new List<string> { "a", "b" },
            Options = new List<CapabilityOption> { new(1, "One") },
            Fields = new List<CapabilityField>
            {
                new() { Key = "on", Label = "On", Kind = ValueKind.Boolean, Commandable = true },
                new()
                {
                    Key = "effect", Label = "Effect", Kind = ValueKind.Enum, Commandable = true,
                    Values = new List<string> { "none", "blink" },
                    Options = new List<CapabilityOption> { new(0, "Zero") },
                },
                new() { Key = "brightness", Label = "Brightness", Kind = ValueKind.Numeric, Unit = UnitType.Percent, Min = 0, Max = 100, Step = 5 },
            },
        };

        var json = JsonConvert.SerializeObject(new List<CapabilityDescriptor> { original }, settings);

        var typeNames = System.Text.RegularExpressions.Regex.Matches(json, "\"\\$type\":\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(typeNames);
        // Every assembly-qualified name mentioned anywhere (including generic arguments).
        foreach (var name in typeNames)
        {
            var assemblies = System.Text.RegularExpressions.Regex.Matches(name, @",\s*([A-Za-z0-9_.]+)(?=\]|$)")
                .Select(m => m.Groups[1].Value).ToList();
            Assert.NotEmpty(assemblies);
            Assert.All(assemblies, a => Assert.True(
                a == "Vidar.Core" || a.StartsWith("System", StringComparison.Ordinal),
                $"type name '{name}' references assembly '{a}'"));
            Assert.DoesNotContain("<>", name);
        }

        var back = JsonConvert.DeserializeObject<List<CapabilityDescriptor>>(json, settings)!.Single();
        Assert.Equal(CapabilityTypes.Light, back.Type);
        Assert.Equal(ValueKind.Composite, back.Kind);
        Assert.Equal(1, back.Step);
        Assert.Equal(new[] { "a", "b" }, back.Values);
        Assert.Equal(1, back.Options!.Single().Value);
        Assert.Equal(new[] { "on", "effect", "brightness" }, back.Fields!.Select(f => f.Key));
        Assert.Equal(new[] { "none", "blink" }, back.Fields![1].Values);
        Assert.Equal("Zero", back.Fields![1].Options!.Single().Label);
        Assert.Equal(100, back.Fields![2].Max);
        Assert.Equal(5, back.Fields![2].Step);
    }

    [Fact]
    public void LegacyJson_WithoutTheNewMembers_StillDeserializes()
    {
        const string legacy = """{"Key":"switch","Label":"Switch","Unit":16,"Commandable":true}""";

        var cap = JsonConvert.DeserializeObject<CapabilityDescriptor>(legacy)!;

        Assert.Equal(UnitType.OnOff, cap.Unit);
        Assert.Null(cap.Type);
        Assert.Null(cap.Kind);
        Assert.Null(cap.Fields);
        Assert.Equal(ValueKind.Boolean, cap.ValueKind);
    }
}
