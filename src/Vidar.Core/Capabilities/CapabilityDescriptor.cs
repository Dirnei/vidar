namespace Vidar.Core.Capabilities;

// A selectable choice for an enumerated capability (e.g. a fan's mode: 1=Straight, 2=Natural).
// The Value is the raw value sent as the command / reported as state; Label is for display.
public sealed record CapabilityOption(double Value, string Label);

public sealed class CapabilityDescriptor
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    public UnitType Unit { get; init; }
    public bool Commandable { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }

    // When set, the capability is an enumerated choice: the UI renders a labeled picker over
    // these options instead of a slider/free input. The value still follows Unit (e.g. Number).
    public IReadOnlyList<CapabilityOption>? Options { get; init; }

    // Semantic type (see CapabilityTypes): what the capability means, independent of its key.
    // Null = not declared; CapabilityUpgrade fills it from the key and unit.
    public string? Type { get; init; }

    // Declared value shape. Null = not declared; ValueKind then falls back to the unit.
    public ValueKind? Kind { get; init; }

    public double? Step { get; init; }

    // Allowed text values when Kind == Enum.
    // NOTE: assign `new List<T> { ... }` (never a collection expression) to Values, Fields and
    // Options: descriptors cross the cluster through Newtonsoft with type names, and a
    // compiler-generated collection type from a worker assembly cannot be loaded by the host
    // (see the comment in LoxoneControlMapper).
    public List<string>? Values { get; init; }

    // Fields of the value object when Kind == Composite.
    public List<CapabilityField>? Fields { get; init; }

    public ValueKind ValueKind => Kind ?? Units.KindOf(Unit);
}

// One field of a composite capability. Fields never nest: Kind is Boolean, Numeric, String or Enum.
public sealed class CapabilityField
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    public ValueKind Kind { get; init; }
    public UnitType Unit { get; init; }
    public bool Commandable { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Step { get; init; }
    public List<string>? Values { get; init; }
    public List<CapabilityOption>? Options { get; init; }
}
