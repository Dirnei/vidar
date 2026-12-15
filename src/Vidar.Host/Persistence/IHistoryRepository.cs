using Vidar.Core.Model;

namespace Vidar.Host.Persistence;

public interface IHistoryRepository
{
    Task AddCommandEntryAsync(CommandHistoryEntry entry);
    Task<List<StateHistoryEntry>> GetStateHistoryAsync(Guid deviceId, int skip = 0, int limit = 20, DateTime? from = null, DateTime? to = null);
    /// <summary>Every recorded value of these capabilities of a device from <paramref name="from"/> up to, not including, <paramref name="to"/>, in no particular order.</summary>
    Task<List<StateHistoryEntry>> GetStateSeriesAsync(Guid deviceId, IReadOnlyCollection<string> capabilities, DateTime from, DateTime to);
    /// <summary>
    /// The newest recorded value of a capability from <paramref name="since"/> up to, not including,
    /// <paramref name="before"/>: the value in effect at <paramref name="before"/>, since the history
    /// holds changes. Null when nothing was recorded in that time.
    /// </summary>
    Task<StateHistoryEntry?> GetLastStateBeforeAsync(Guid deviceId, string capability, DateTime before, DateTime since);
    Task<List<CommandHistoryEntry>> GetCommandHistoryAsync(Guid deviceId, int skip = 0, int limit = 20, DateTime? from = null, DateTime? to = null);
}
