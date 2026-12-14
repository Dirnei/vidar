using Vidar.Core.Model;

namespace Vidar.Host.Persistence;

public interface IHistoryRepository
{
    Task AddStateEntryAsync(StateHistoryEntry entry);
    Task AddCommandEntryAsync(CommandHistoryEntry entry);
    Task<List<StateHistoryEntry>> GetStateHistoryAsync(Guid deviceId, int skip = 0, int limit = 20, DateTime? from = null, DateTime? to = null);
    /// <summary>Every recorded value of these capabilities of a device from <paramref name="from"/> up to, not including, <paramref name="to"/>, in no particular order.</summary>
    Task<List<StateHistoryEntry>> GetStateSeriesAsync(Guid deviceId, IReadOnlyCollection<string> capabilities, DateTime from, DateTime to);
    Task<List<CommandHistoryEntry>> GetCommandHistoryAsync(Guid deviceId, int skip = 0, int limit = 20, DateTime? from = null, DateTime? to = null);
}
