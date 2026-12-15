using Vidar.Core.Capabilities;

namespace Vidar.Host.History;

public enum HistoryAction
{
    /// <summary>Add a history entry for the value now.</summary>
    Record,
    /// <summary>No entry for this value.</summary>
    Skip,
    /// <summary>The value is held back; ask <see cref="HistoryPolicy.Release"/> at <see cref="HistoryDecision.Until"/>.</summary>
    Hold,
}

public readonly record struct HistoryDecision(HistoryAction Action, DateTime Until = default)
{
    public static readonly HistoryDecision Record = new(HistoryAction.Record);
    public static readonly HistoryDecision Skip = new(HistoryAction.Skip);
    public static HistoryDecision Hold(DateTime until) => new(HistoryAction.Hold, until);
}

/// <summary>
/// Decides which reported values of one device become history entries. Per capability it knows
/// the value last recorded, when that was, and at most one value held back by a minimum interval.
/// No I/O and no clock of its own: the device twin asks it for every update and passes the time.
/// </summary>
public sealed class HistoryPolicy
{
    // Absorbs the rounding of a subtraction (20.6 - 20.0 is a hair above 0.6, 0.3 - 0.1 a hair
    // below 0.2), so a movement of exactly the tolerance counts.
    private const double ToleranceSlack = 1e-9;

    private sealed class Tracked
    {
        public object? Value;
        public DateTime At;
        public (object? Value, DateTime ReportedAt)? Held;
    }

    private readonly Dictionary<string, Tracked> _capabilities = new(StringComparer.Ordinal);

    /// <summary>
    /// Sets the value a capability starts from without recording it: the persisted current state
    /// when a twin starts. A report of the same value then adds no entry, and a different one is
    /// recorded at once, whatever minimum interval is declared.
    /// </summary>
    public void Seed(string key, object? value) =>
        _capabilities[key] = new Tracked { Value = value, At = DateTime.MinValue };

    public HistoryDecision Decide(string key, CapabilityDescriptor? descriptor, object? value, DateTime now)
    {
        var history = descriptor?.History;
        if (history is { Record: false })
        {
            // Nothing is tracked for an excluded capability; should the declaration be dropped
            // later, the next value counts as the first.
            _capabilities.Remove(key);
            return HistoryDecision.Skip;
        }

        if (!_capabilities.TryGetValue(key, out var tracked))
        {
            _capabilities[key] = new Tracked { Value = value, At = now };
            return HistoryDecision.Record;
        }

        if (!Differs(value, tracked.Value, history))
        {
            // Back at the recorded value: whatever was held in between is not worth an entry.
            tracked.Held = null;
            return HistoryDecision.Skip;
        }

        if (history?.MinIntervalSeconds is > 0 and var seconds)
        {
            var until = tracked.At == DateTime.MinValue ? DateTime.MinValue : tracked.At.AddSeconds(seconds);
            if (now < until)
            {
                tracked.Held = (value, now);
                return HistoryDecision.Hold(until);
            }
        }

        tracked.Value = value;
        tracked.At = now;
        tracked.Held = null;
        return HistoryDecision.Record;
    }

    /// <summary>
    /// Called when the interval of a held value ends. Returns the latest held value with the time
    /// it was reported when it is to be recorded now, or null when nothing is held any more or the
    /// held value equals the last recorded one.
    /// </summary>
    public (object? Value, DateTime ReportedAt)? Release(string key, CapabilityDescriptor? descriptor, DateTime now)
    {
        if (!_capabilities.TryGetValue(key, out var tracked) || tracked.Held is not { } held) return null;
        tracked.Held = null;
        var history = descriptor?.History;
        if (history is { Record: false } || !Differs(held.Value, tracked.Value, history)) return null;

        tracked.Value = held.Value;
        // The next interval counts from the moment the entry is written, not from the report time.
        tracked.At = now;
        return held;
    }

    private static bool Differs(object? value, object? recorded, CapabilityHistory? history)
    {
        if (history?.Tolerance is > 0 and var tolerance
            && StoredValues.TryNumber(value, out var a) && StoredValues.TryNumber(recorded, out var b))
            return Math.Abs(a - b) + ToleranceSlack >= tolerance;
        return !StoredValues.AreEqual(value, recorded);
    }
}
