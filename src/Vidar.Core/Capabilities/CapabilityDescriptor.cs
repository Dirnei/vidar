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

    // What the platform records of this capability in the state history. Null = a value is
    // recorded whenever it differs from the last recorded one, and kept for the retention period.
    public CapabilityHistory? History { get; init; }

    public ValueKind ValueKind => Kind ?? Units.KindOf(Unit);
}

// The history declaration of a capability. The defaults are the platform's default rule, so a
// declaration only names what it changes. None of it affects the current state: every reported
// value is still stored as state and sent to browsers.
public sealed class CapabilityHistory
{
    // false = no history entries for this capability.
    public bool Record { get; init; } = true;

    // A numeric value is recorded only when it differs from the last recorded value by at least
    // this much. No effect on a value that is not a number.
    public double? Tolerance { get; init; }

    // At most one entry per this many seconds. A change inside the interval is held back and the
    // latest one is recorded when the interval ends, with the time it was reported.
    public int? MinIntervalSeconds { get; init; }

    // true = entries of this capability are never removed because of their age.
    public bool KeepForever { get; init; }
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
