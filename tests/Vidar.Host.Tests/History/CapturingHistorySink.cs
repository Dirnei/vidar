using Vidar.Host.History;

namespace Vidar.Host.Tests.History;

/// <summary>A sink that keeps what it is told, or fails every write when asked to.</summary>
public sealed class CapturingHistorySink(bool fails = false) : IStateHistorySink
{
    private readonly List<RecordedValue> _values = new();

    public IReadOnlyList<RecordedValue> Values
    {
        get { lock (_values) return _values.ToList(); }
    }

    public int Calls;

    public Task RecordAsync(RecordedValue value)
    {
        Interlocked.Increment(ref Calls);
        if (fails) throw new InvalidOperationException("sink down");
        lock (_values) _values.Add(value);
        return Task.CompletedTask;
    }
}
