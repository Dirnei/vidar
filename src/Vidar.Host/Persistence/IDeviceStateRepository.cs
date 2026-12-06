using Vidar.Core.Model;

namespace Vidar.Host.Persistence;

public interface IDeviceStateRepository
{
    Task<DeviceState?> GetByDeviceIdAsync(Guid deviceId);
    Task<List<DeviceState>> GetAllAsync();
    /// <summary>The states of these devices only. The collection also holds states of ids that are no device.</summary>
    Task<List<DeviceState>> GetByDeviceIdsAsync(IEnumerable<Guid> deviceIds);
    Task UpsertAsync(DeviceState state);
}
