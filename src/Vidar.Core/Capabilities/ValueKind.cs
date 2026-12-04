namespace Vidar.Core.Capabilities;

// Members are persisted (as integers) and serialized: only ever append, never reorder.
public enum ValueKind
{
    Numeric,
    Boolean,
    String,
    // A text value restricted to the descriptor's Values.
    Enum,
    // An object keyed by the descriptor's Fields.
    Composite,
    // A momentary command with no stored state.
    Trigger,
}
