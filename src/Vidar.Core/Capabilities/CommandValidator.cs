using System.Globalization;

namespace Vidar.Core.Capabilities;

/// <summary>
/// Outcome of checking a command. When <see cref="Ok"/>, <see cref="Normalized"/> is the value to
/// forward; otherwise <see cref="Code"/> is a machine-readable reason and <see cref="Message"/> a
/// human-readable one naming the capability (and field / allowed values where applicable).
/// </summary>
public sealed record CommandCheck(bool Ok, string? Code, string? Message, object? Normalized);

// Checks a command against the capability it targets. Pure, so the host can run it before
// anything reaches a plugin and tests can cover it without a cluster.
public static class CommandValidator
{
    public const string UnknownCapability = "unknown_capability";
    public const string NotCommandable = "not_commandable";
    public const string WrongType = "wrong_type";
    public const string OutOfRange = "out_of_range";
    public const string NotAnOption = "not_an_option";
    public const string UnknownField = "unknown_field";
    public const string FieldNotCommandable = "field_not_commandable";
    public const string EmptyComposite = "empty_composite";

    public static CommandCheck Check(IReadOnlyList<CapabilityDescriptor> caps, string key, object? value)
    {
        var declared = caps.FirstOrDefault(c => c.Key == key);
        if (declared is null)
            return Fail(UnknownCapability, $"This device has no capability '{key}'.");
        if (!declared.Commandable)
            return Fail(NotCommandable, $"{declared.Label} is not commandable.");

        // Stored descriptors are upgraded already; this only guards a descriptor that slipped
        // through without a declared shape (an Action unit must still validate as a trigger).
        var cap = CapabilityUpgrade.Upgrade(declared);

        switch (cap.ValueKind)
        {
            case ValueKind.Trigger:
                // A trigger takes any or no value; the plugin always sees `true`.
                return Pass(true);

            case ValueKind.Composite:
                return CheckComposite(cap, value);

            default:
                var error = CheckScalar(cap.Label, cap.ValueKind, cap.Min, cap.Max, cap.Values, cap.Options, value);
                return error ?? Pass(value);
        }
    }

    private static CommandCheck CheckComposite(CapabilityDescriptor cap, object? value)
    {
        if (value is not IEnumerable<KeyValuePair<string, object>> input)
            return Fail(WrongType, $"{cap.Label} expects an object of fields, e.g. {{\"{ExampleField(cap)}\": …}}.");

        var normalized = new Dictionary<string, object>();
        foreach (var (fieldKey, fieldValue) in input)
        {
            var field = cap.Fields?.FirstOrDefault(f => f.Key == fieldKey);
            if (field is null)
                return Fail(UnknownField, $"{cap.Label} has no field '{fieldKey}'.");
            if (!field.Commandable)
                return Fail(FieldNotCommandable, $"{cap.Label}: {field.Label} is not commandable.");

            var error = CheckScalar($"{cap.Label}: {field.Label}", field.Kind, field.Min, field.Max,
                field.Values, field.Options, fieldValue);
            if (error is not null) return error;
            normalized[fieldKey] = fieldValue;
        }

        if (normalized.Count == 0)
            return Fail(EmptyComposite, $"{cap.Label} expects at least one field.");
        return Pass(normalized);
    }

    private static string ExampleField(CapabilityDescriptor cap) =>
        cap.Fields?.FirstOrDefault(f => f.Commandable)?.Key ?? "field";

    // Returns null when the value fits, the failed check otherwise.
    private static CommandCheck? CheckScalar(string label, ValueKind kind, double? min, double? max,
        IReadOnlyList<string>? values, IReadOnlyList<CapabilityOption>? options, object? value)
    {
        switch (kind)
        {
            case ValueKind.Boolean:
                return value is bool ? null : Fail(WrongType, $"{label} expects a boolean (true or false).");

            case ValueKind.Numeric:
                if (!TryNumber(value, out var n))
                    return Fail(WrongType, $"{label} expects a number.");
                if (options is { Count: > 0 })
                {
                    return options.Any(o => o.Value == n)
                        ? null
                        : Fail(NotAnOption, $"{label} must be one of: " +
                            string.Join(", ", options.Select(o => $"{Num(o.Value)} ({o.Label})")) + ".");
                }
                if ((min is { } lo && n < lo) || (max is { } hi && n > hi))
                    return Fail(OutOfRange, $"{label} must be {RangeText(min, max)}.");
                return null;

            case ValueKind.String:
                return value is string ? null : Fail(WrongType, $"{label} expects text.");

            case ValueKind.Enum:
                if (value is not string s)
                    return Fail(WrongType, $"{label} expects one of its text values.");
                if (values is { Count: > 0 } && !values.Contains(s))
                    return Fail(NotAnOption, $"{label} must be one of: {string.Join(", ", values)}.");
                return null;

            default:
                // Fields never nest and never trigger; anything else is a malformed descriptor.
                return Fail(WrongType, $"{label} cannot be commanded.");
        }
    }

    private static bool TryNumber(object? value, out double number)
    {
        switch (value)
        {
            case long l: number = l; return true;
            case double d: number = d; return !double.IsNaN(d);
            case int i: number = i; return true;
            case float f: number = f; return !float.IsNaN(f);
            case decimal m: number = (double)m; return true;
            case short sh: number = sh; return true;
            case byte b: number = b; return true;
            default: number = 0; return false;
        }
    }

    private static string RangeText(double? min, double? max) =>
        min is not null && max is not null ? $"between {Num(min.Value)} and {Num(max.Value)}"
        : min is not null ? $"at least {Num(min.Value)}"
        : $"at most {Num(max!.Value)}";

    private static string Num(double v) => v.ToString("G", CultureInfo.InvariantCulture);

    private static CommandCheck Pass(object? normalized) => new(true, null, null, normalized);
    private static CommandCheck Fail(string code, string message) => new(false, code, message, null);
}
