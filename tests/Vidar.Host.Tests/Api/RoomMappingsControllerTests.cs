using Microsoft.AspNetCore.Mvc;
using Vidar.Core.Capabilities;
using Vidar.Core.Model;
using Vidar.Host.Api;
using Vidar.Host.Persistence;
using Vidar.Host.Tests.Persistence;
using Xunit;

namespace Vidar.Host.Tests.Api;

// External-room mapping for any integration (ported from the Loxone-named endpoint it replaces).
// The plugin id used here is deliberately not a real integration: the controller must not care.
public class RoomMappingsControllerTests
{
    private const string Plugin = "roomy";

    private static DiscoveredDevice Discovered(string scope, string roomId, string roomName, string plugin = Plugin) => new()
    {
        Id = Guid.NewGuid(), CommunicationType = plugin, NativeId = $"{scope}/u{Guid.NewGuid():N}",
        Capabilities = new List<CapabilityDescriptor>(),
        Metadata = new()
        {
            [ExternalRoomLabels.Scope] = scope,
            [ExternalRoomLabels.RoomId] = roomId,
            [ExternalRoomLabels.RoomName] = roomName,
        },
    };

    private static DeviceConfiguration Accepted(string scope, string roomId, string roomName = "", string plugin = Plugin, Guid? room = null) => new()
    {
        Id = Guid.NewGuid(), Name = "Device", CommunicationType = plugin, NativeId = $"{scope}/u{Guid.NewGuid():N}",
        RoomId = room ?? Guid.Empty,
        Capabilities = new(),
        Settings = new()
        {
            [ExternalRoomLabels.Scope] = scope,
            [ExternalRoomLabels.RoomId] = roomId,
            [ExternalRoomLabels.RoomName] = roomName,
        },
    };

    private sealed class FakeDiscoveredRepo : IDiscoveredDeviceRepository
    {
        private readonly List<DiscoveredDevice> _items;
        public FakeDiscoveredRepo(List<DiscoveredDevice> items) => _items = items;
        public Task<List<DiscoveredDevice>> GetAllAsync() => Task.FromResult(_items.ToList());
        public Task<DiscoveredDevice?> GetByIdAsync(Guid id) =>
            Task.FromResult(_items.FirstOrDefault(d => d.Id == id));
        public Task<DiscoveredDevice?> GetByNativeIdAsync(string communicationType, string nativeId) =>
            Task.FromResult(_items.FirstOrDefault(d => d.CommunicationType == communicationType && d.NativeId == nativeId));
        public Task UpsertAsync(DiscoveredDevice device)
        {
            _items.RemoveAll(d => d.Id == device.Id);
            _items.Add(device);
            return Task.CompletedTask;
        }
        public Task DeleteAsync(Guid id) { _items.RemoveAll(d => d.Id == id); return Task.CompletedTask; }
    }

    private sealed class FakeRoomRepo : IRoomRepository
    {
        private readonly List<RoomConfiguration> _items;
        public List<RoomConfiguration> Created { get; } = new();
        public FakeRoomRepo(List<RoomConfiguration>? items = null) => _items = items ?? new();
        public Task<List<RoomConfiguration>> GetAllAsync() => Task.FromResult(_items.ToList());
        public Task<RoomConfiguration?> GetByIdAsync(Guid id) =>
            Task.FromResult(_items.FirstOrDefault(r => r.Id == id));
        public Task CreateAsync(RoomConfiguration room)
        {
            _items.Add(room);
            Created.Add(room);
            return Task.CompletedTask;
        }
        public Task UpdateAsync(RoomConfiguration room) => Task.CompletedTask;
        public Task DeleteAsync(Guid id) { _items.RemoveAll(r => r.Id == id); return Task.CompletedTask; }
    }

    internal sealed class FakeDeviceRepo : IDeviceRepository
    {
        private readonly List<DeviceConfiguration> _items;
        public List<DeviceConfiguration> Updated { get; } = new();
        public FakeDeviceRepo(List<DeviceConfiguration>? items = null) => _items = items ?? new();
        public Task<List<DeviceConfiguration>> GetAllAsync() => Task.FromResult(_items.ToList());
        public Task<DeviceConfiguration?> GetByIdAsync(Guid id) =>
            Task.FromResult(_items.FirstOrDefault(d => d.Id == id));
        public Task<List<DeviceConfiguration>> GetByRoomIdAsync(Guid roomId) =>
            Task.FromResult(_items.Where(d => d.RoomId == roomId).ToList());
        public Task CreateAsync(DeviceConfiguration device) { _items.Add(device); return Task.CompletedTask; }
        public Task UpdateAsync(DeviceConfiguration device) { Updated.Add(device); return Task.CompletedTask; }
        public Task DeleteAsync(Guid id) { _items.RemoveAll(d => d.Id == id); return Task.CompletedTask; }
    }

    private static RoomMappingsController BuildController(
        InMemoryRoomMappingRepository mappings,
        List<DiscoveredDevice>? discovered = null,
        List<DeviceConfiguration>? configured = null,
        List<RoomConfiguration>? rooms = null,
        FakeRoomRepo? roomRepo = null,
        FakeDeviceRepo? deviceRepo = null)
    {
        var discoveredRepo = new FakeDiscoveredRepo(discovered ?? new());
        deviceRepo ??= new FakeDeviceRepo(configured ?? new());
        roomRepo ??= new FakeRoomRepo(rooms ?? new());
        return new RoomMappingsController(mappings, discoveredRepo, deviceRepo, roomRepo);
    }

    private static async Task<List<ExternalRoomResponse>> GetRooms(RoomMappingsController controller, string plugin = Plugin)
    {
        var ok = Assert.IsType<OkObjectResult>(await controller.GetRooms(plugin));
        return Assert.IsType<List<ExternalRoomResponse>>(ok.Value);
    }

    [Fact]
    public async Task GetRooms_returns_distinct_rooms_from_discovered_devices_with_mapping()
    {
        var mappings = new InMemoryRoomMappingRepository();
        var vidarRoom = Guid.NewGuid();
        await mappings.UpsertAsync(new RoomMapping { Id = Guid.NewGuid(), PluginId = Plugin, Serial = "AAA", ExternalRoomId = "r1", ExternalRoomName = "OG Kitchen", VidarRoomId = vidarRoom });

        var controller = BuildController(mappings,
            discovered: [Discovered("AAA", "r1", "OG Kitchen"), Discovered("AAA", "r1", "OG Kitchen"), Discovered("AAA", "r2", "Living")],
            rooms: [new RoomConfiguration { Id = vidarRoom, Name = "Kitchen" }]);

        var rooms = await GetRooms(controller);

        Assert.Equal(2, rooms.Count); // r1 (deduped) + r2
        var living = rooms[0];        // ordered by external room name
        Assert.Equal(("AAA", "r2", "Living"), (living.Scope, living.ExternalRoomId, living.ExternalRoomName));
        Assert.Null(living.VidarRoomId);
        Assert.Null(living.VidarRoomName);
        var kitchen = rooms[1];
        Assert.Equal(("AAA", "r1", "OG Kitchen"), (kitchen.Scope, kitchen.ExternalRoomId, kitchen.ExternalRoomName));
        Assert.Equal(vidarRoom, kitchen.VidarRoomId);
        Assert.Equal("Kitchen", kitchen.VidarRoomName);
        Assert.All(rooms, r => Assert.Equal(Plugin, r.PluginId));
    }

    [Fact]
    public async Task GetRooms_lists_a_room_once_when_one_device_is_discovered_and_another_accepted()
    {
        var controller = BuildController(new InMemoryRoomMappingRepository(),
            discovered: [Discovered("AAA", "r1", "Kitchen")],
            configured: [Accepted("AAA", "r1")]);

        var room = Assert.Single(await GetRooms(controller));

        Assert.Equal("Kitchen", room.ExternalRoomName);   // the name comes from whichever entry has one
    }

    [Fact]
    public async Task GetRooms_same_room_id_in_two_scopes_is_two_rooms()
    {
        var controller = BuildController(new InMemoryRoomMappingRepository(),
            discovered: [Discovered("AAA", "r1", "Kitchen"), Discovered("BBB", "r1", "Kitchen")]);

        Assert.Equal(new[] { "AAA", "BBB" }, (await GetRooms(controller)).Select(r => r.Scope).Order());
    }

    [Fact]
    public async Task GetRooms_only_lists_the_requested_plugin_and_ignores_devices_without_labels()
    {
        var unlabelled = new DiscoveredDevice
        {
            Id = Guid.NewGuid(), CommunicationType = Plugin, NativeId = "x",
            Capabilities = new List<CapabilityDescriptor>(), Metadata = new() { ["serial"] = "AAA" },
        };
        var controller = BuildController(new InMemoryRoomMappingRepository(),
            discovered: [Discovered("AAA", "r1", "Kitchen", plugin: "other"), unlabelled]);

        Assert.Empty(await GetRooms(controller));
        Assert.Single(await GetRooms(controller, "other"));
    }

    [Fact]
    public async Task GetRooms_without_plugin_id_is_a_bad_request()
    {
        var controller = BuildController(new InMemoryRoomMappingRepository());

        Assert.IsType<BadRequestObjectResult>(await controller.GetRooms(null));
    }

    [Fact]
    public async Task PutMapping_createRoom_creates_vidar_room_and_maps()
    {
        var mappings = new InMemoryRoomMappingRepository();
        var rooms = new FakeRoomRepo();
        var controller = BuildController(mappings, discovered: [Discovered("AAA", "r1", "OG Kitchen")], roomRepo: rooms);

        await controller.PutRoomMapping(new RoomMappingRequest(Plugin, "AAA", "r1", "OG Kitchen", null, "Kitchen"));

        var m = await mappings.GetByExternalAsync(Plugin, "AAA", "r1");
        Assert.NotNull(m);
        Assert.NotNull(m!.VidarRoomId);
        Assert.Equal("OG Kitchen", m.ExternalRoomName);
        Assert.Contains(rooms.Created, r => r.Name == "Kitchen" && r.Id == m.VidarRoomId);
    }

    [Fact]
    public async Task PutMapping_reassigns_already_accepted_devices_in_that_room()
    {
        var mappings = new InMemoryRoomMappingRepository();
        var vidarRoom = Guid.NewGuid();
        var inRoom = Accepted("AAA", "r1");
        var otherRoom = Accepted("AAA", "r2");
        var otherScope = Accepted("BBB", "r1");
        var otherPlugin = Accepted("AAA", "r1", plugin: "other");
        var devRepo = new FakeDeviceRepo([inRoom, otherRoom, otherScope, otherPlugin]);
        var controller = BuildController(mappings, deviceRepo: devRepo,
            rooms: [new RoomConfiguration { Id = vidarRoom, Name = "Kitchen" }]);

        await controller.PutRoomMapping(new RoomMappingRequest(Plugin, "AAA", "r1", "OG Kitchen", vidarRoom, null));

        var moved = Assert.Single(devRepo.Updated);
        Assert.Same(inRoom, moved);
        Assert.Equal(vidarRoom, moved.RoomId);
        Assert.Equal(vidarRoom, (await mappings.GetByExternalAsync(Plugin, "AAA", "r1"))!.VidarRoomId);
    }

    [Fact]
    public async Task PutMapping_without_target_removes_the_mapping_and_moves_no_device()
    {
        var mappings = new InMemoryRoomMappingRepository();
        var vidarRoom = Guid.NewGuid();
        await mappings.UpsertAsync(new RoomMapping { Id = Guid.NewGuid(), PluginId = Plugin, Serial = "AAA", ExternalRoomId = "r1", ExternalRoomName = "OG Kitchen", VidarRoomId = vidarRoom });
        var accepted = Accepted("AAA", "r1", room: vidarRoom);
        var devRepo = new FakeDeviceRepo([accepted]);
        var controller = BuildController(mappings, deviceRepo: devRepo);

        var result = await controller.PutRoomMapping(new RoomMappingRequest(Plugin, "AAA", "r1", "OG Kitchen", null, null));

        var body = Assert.IsType<RoomMappingResponse>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Null(body.VidarRoomId);
        Assert.Null(await mappings.GetByExternalAsync(Plugin, "AAA", "r1"));
        Assert.Empty(devRepo.Updated);
        Assert.Equal(vidarRoom, accepted.RoomId);   // stays where it is
    }

    [Fact]
    public async Task PutMapping_updates_an_existing_mapping_in_place()
    {
        var mappings = new InMemoryRoomMappingRepository();
        var id = Guid.NewGuid();
        await mappings.UpsertAsync(new RoomMapping { Id = id, PluginId = Plugin, Serial = "AAA", ExternalRoomId = "r1", ExternalRoomName = "Old name", VidarRoomId = Guid.NewGuid() });
        var newRoom = Guid.NewGuid();
        var controller = BuildController(mappings);

        await controller.PutRoomMapping(new RoomMappingRequest(Plugin, "AAA", "r1", "New name", newRoom, null));

        var m = Assert.Single(await mappings.GetAllAsync());
        Assert.Equal(id, m.Id);
        Assert.Equal("New name", m.ExternalRoomName);
        Assert.Equal(newRoom, m.VidarRoomId);
    }

    [Theory]
    [InlineData("", "AAA", "r1")]
    [InlineData("roomy", "", "r1")]
    [InlineData("roomy", "AAA", "")]
    public async Task PutMapping_without_plugin_scope_or_room_is_a_bad_request(string plugin, string scope, string roomId)
    {
        var mappings = new InMemoryRoomMappingRepository();
        var controller = BuildController(mappings);

        var result = await controller.PutRoomMapping(new RoomMappingRequest(plugin, scope, roomId, "x", Guid.NewGuid(), null));

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(await mappings.GetAllAsync());
    }
}
