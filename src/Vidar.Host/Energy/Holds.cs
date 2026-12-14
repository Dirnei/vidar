namespace Vidar.Host.Energy;

/// <summary>
/// A flag that follows its condition only after the condition has differed from it for the whole
/// hold: slow to turn on and equally slow to turn off. Starts off.
/// </summary>
public sealed class HeldFlag(TimeSpan hold)
{
    private DateTimeOffset? _differsSince;

    public bool Value { get; private set; }

    public bool Update(bool condition, DateTimeOffset now)
    {
        if (condition == Value)
        {
            _differsSince = null;
            return Value;
        }

        _differsSince ??= now;
        if (now - _differsSince.Value >= hold)
        {
            Value = condition;
            _differsSince = null;
        }
        return Value;
    }
}

/// <summary>
/// One vehicle's advice over time: a kind of advice appears once it has been the candidate for
/// the whole hold without interruption, and is gone the moment it is not. The current it names is
/// the lowest the candidate named during the last hold period, i.e. what the spare power was
/// enough for throughout.
/// </summary>
public sealed class AdviceHold(TimeSpan hold)
{
    private string? _kind;
    private DateTimeOffset _since;
    private readonly List<(DateTimeOffset At, int Amps)> _samples = [];

    public AdviceCandidate? Update(AdviceCandidate? candidate, DateTimeOffset now)
    {
        if (candidate is null)
        {
            _kind = null;
            _samples.Clear();
            return null;
        }

        if (candidate.Kind != _kind)
        {
            _kind = candidate.Kind;
            _since = now;
            _samples.Clear();
        }

        if (candidate.Amps is { } amps)
        {
            // The newest sample at or before the start of the window stays: it is the value that
            // was in force when the window opened.
            var windowStart = now - hold;
            while (_samples.Count >= 2 && _samples[1].At <= windowStart) _samples.RemoveAt(0);
            _samples.Add((now, amps));
        }

        if (now - _since < hold) return null;
        return candidate.Amps is null ? candidate : candidate with { Amps = _samples.Min(s => s.Amps) };
    }
}
