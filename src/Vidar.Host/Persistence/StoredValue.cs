using Vidar.Core.Wire;

namespace Vidar.Host.Persistence;

/// <summary>
/// The boundary between a <see cref="CapabilityValue"/> and what the state and history documents
/// hold. Documents keep plain values: <c>bool</c>, <c>string</c>, a number, a document of fields,
/// an array, or null.
///
/// On the wire every number is a double. A capability whose state is stored as a 32- or 64-bit
/// integer today (because its plugin reported an <c>int</c> / <c>long</c>) keeps that type for
/// whole numbers, so documents written before and after the wire contract look the same. A
/// capability with no stored value yet is stored as a double.
/// </summary>
public static class StoredValue
{
    // Largest magnitude a double holds exactly as an integer (2^53).
    private const double MaxExactInteger = 9007199254740992d;

    /// <summary>The value to store for <paramref name="value"/>, given what is stored today.</summary>
    public static object? For(CapabilityValue value, object? previous = null) =>
        KeepNumericType(value.ToObject(), previous);

    private static object? KeepNumericType(object? incoming, object? previous)
    {
        switch (incoming)
        {
            case double number when IsWhole(number):
                if (previous is int && number is >= int.MinValue and <= int.MaxValue) return (int)number;
                if (previous is long && Math.Abs(number) <= MaxExactInteger) return (long)number;
                return incoming;

            // A stored object of fields comes back from MongoDB as a Dictionary (or, when it was
            // written without a type discriminator, as an ExpandoObject); both enumerate as pairs.
            case Dictionary<string, object> fields when previous is IEnumerable<KeyValuePair<string, object>> stored:
                var before = stored.ToDictionary(kv => kv.Key, kv => (object?)kv.Value);
                foreach (var key in fields.Keys.ToList())
                    if (before.TryGetValue(key, out var old))
                        fields[key] = KeepNumericType(fields[key], old)!;
                return fields;

            default:
                return incoming;
        }
    }

    private static bool IsWhole(double number) => double.IsFinite(number) && Math.Floor(number) == number;
}
