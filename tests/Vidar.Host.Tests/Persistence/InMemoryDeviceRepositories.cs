using Vidar.Core.Model;
using Vidar.Host.Persistence;

namespace Vidar.Host.Tests.Persistence;

public sealed class InMemoryDeviceRepository : IDeviceRepository
{
    private readonly Dictionary<Guid, DeviceConfiguration> _store = new();

    public int Writes { get; private set; }
    public DeviceConfiguration? LastCreated { get; private set; }

    public InMemoryDeviceRepository(params DeviceConfiguration[] seed)
    {
        foreach (var d in seed) _store[d.Id] = d;
    }

    public Task<List<DeviceConfiguration>> GetAllAsync() => Task.FromResult(_store.Values.ToList());

    public Task<DeviceConfiguration?> GetByIdAsync(Guid id) => Task.FromResult(_store.GetValueOrDefault(id));

    public Task<List<DeviceConfiguration>> GetByRoomIdAsync(Guid roomId) =>
        Task.FromResult(_store.Values.Where(d => d.RoomId == roomId).ToList());

    public Task CreateAsync(DeviceConfiguration device)
    {
        _store[device.Id] = device;
        LastCreated = device;
        Writes++;
        return Task.CompletedTask;
    }

    public Task UpdateAsync(DeviceConfiguration device)
    {
        _store[device.Id] = device;
        Writes++;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid id)
    {
        _store.Remove(id);
        return Task.CompletedTask;
    }
}

public sealed class InMemoryDiscoveredDeviceRepository : IDiscoveredDeviceRepository
{
    private readonly Dictionary<Guid, DiscoveredDevice> _store = new();

    public int Writes { get; private set; }

    public InMemoryDiscoveredDeviceRepository(params DiscoveredDevice[] seed)
    {
        foreach (var d in seed) _store[d.Id] = d;
    }

    public Task<List<DiscoveredDevice>> GetAllAsync() => Task.FromResult(_store.Values.ToList());

    public Task<DiscoveredDevice?> GetByIdAsync(Guid id) => Task.FromResult(_store.GetValueOrDefault(id));

    public Task<DiscoveredDevice?> GetByNativeIdAsync(string communicationType, string nativeId) =>
        Task.FromResult(_store.Values.FirstOrDefault(d =>
            d.CommunicationType == communicationType && d.NativeId == nativeId));

    public Task UpsertAsync(DiscoveredDevice device)
    {
        _store[device.Id] = device;
        Writes++;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid id)
    {
        _store.Remove(id);
        return Task.CompletedTask;
    }
}
