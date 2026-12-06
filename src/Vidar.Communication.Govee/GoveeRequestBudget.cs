using System.Globalization;

namespace Vidar.Communication.Govee;

// Counts every request to Govee's servers per UTC day. The account's limit could not be read from
// the service (answers carry no rate-limit headers); 10,000 a day is from Govee's published terms.
// Near the limit background requests stop until the next day; commands a user gives are always
// sent. Shared by the bridge and the lamp actors, hence the lock.
public sealed class GoveeRequestBudget
{
    public const int DailyLimit = 10_000;
    /// <summary>Background requests stop once this many requests were made in a day.</summary>
    public const int BackgroundStopAt = 8_000;
    /// <summary>The count is stored again when it has grown by this much (and on a new day).</summary>
    public const int SaveEvery = 25;

    private readonly TimeProvider _clock;
    private readonly object _lock = new();
    private DateOnly _day;
    private int _count;
    private bool _limitReached;
    private DateOnly _savedDay;
    private int _savedCount;

    public GoveeRequestBudget(TimeProvider clock)
    {
        _clock = clock;
        _day = Today();
        _savedDay = _day;
    }

    private DateOnly Today() => DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime);

    // Caller holds the lock.
    private void Roll()
    {
        var today = Today();
        if (today == _day) return;
        _day = today;
        _count = 0;
        _limitReached = false;
    }

    /// <summary>Requests made today (UTC).</summary>
    public int Count
    {
        get { lock (_lock) { Roll(); return _count; } }
    }

    /// <summary>True while background requests are held back for the rest of the day.</summary>
    public bool BackgroundStopped
    {
        get { lock (_lock) { Roll(); return _limitReached || _count >= BackgroundStopAt; } }
    }

    /// <summary>Counts a background request, unless they are stopped; then false and nothing is sent.</summary>
    public bool TryCountBackground()
    {
        lock (_lock)
        {
            Roll();
            if (_limitReached || _count >= BackgroundStopAt) return false;
            _count++;
            return true;
        }
    }

    /// <summary>Counts a request made for a user command; those are never held back.</summary>
    public void CountCommand()
    {
        lock (_lock) { Roll(); _count++; }
    }

    /// <summary>Govee answered "too many requests": treated as limit reached until the next day.</summary>
    public void MarkLimitReached()
    {
        lock (_lock) { Roll(); _limitReached = true; }
    }

    /// <summary>Takes over a stored "yyyy-MM-dd:count" of today; never lowers the count.</summary>
    public void Restore(string? stored)
    {
        if (!TryParse(stored, out var day, out var count)) return;
        lock (_lock)
        {
            Roll();
            if (day != _day) return;
            if (count > _count) _count = count;
            if (_savedDay != day || count > _savedCount) (_savedDay, _savedCount) = (day, count);
        }
    }

    /// <summary>The value to store now, or null when the stored one is still close enough.</summary>
    public string? TakeUnsaved()
    {
        lock (_lock)
        {
            Roll();
            if (_day == _savedDay && _count - _savedCount < SaveEvery) return null;
            // A new day with nothing counted yet has nothing worth storing.
            if (_day != _savedDay && _count == 0) return null;
            (_savedDay, _savedCount) = (_day, _count);
            return Format(_day, _count);
        }
    }

    public static string Format(DateOnly day, int count) =>
        $"{day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}:{count.ToString(CultureInfo.InvariantCulture)}";

    public static bool TryParse(string? stored, out DateOnly day, out int count)
    {
        day = default;
        count = 0;
        if (string.IsNullOrWhiteSpace(stored)) return false;
        var colon = stored.IndexOf(':');
        return colon > 0
            && DateOnly.TryParseExact(stored[..colon], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day)
            && int.TryParse(stored[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out count);
    }
}
