using Microsoft.AspNetCore.Mvc;
using Vidar.Core.Model;
using Vidar.Host.Persistence;

namespace Vidar.Host.Api;

// External-room mapping for any integration. A plugin labels its discovered devices with an
// external room (ExternalRoomLabels); this controller lists those rooms per plugin and maps them
// to Vidar rooms. It knows nothing about any particular integration.
[ApiController]
[Route("api/room-mappings")]
public sealed class RoomMappingsController : ControllerBase
{
    private readonly IRoomMappingRepository _roomMappings;
    private readonly IDiscoveredDeviceRepository _discoveredRepo;
    private readonly IDeviceRepository _deviceRepo;
    private readonly IRoomRepository _roomRepo;

    public RoomMappingsController(IRoomMappingRepository roomMappings,
        IDiscoveredDeviceRepository discoveredRepo, IDeviceRepository deviceRepo, IRoomRepository roomRepo)
    {
        _roomMappings = roomMappings;
        _discoveredRepo = discoveredRepo;
        _deviceRepo = deviceRepo;
        _roomRepo = roomRepo;
    }

    [HttpGet]
    public async Task<IActionResult> GetRooms([FromQuery] string? pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId))
            return BadRequest(new { error = "pluginId is required" });

        var mappings = await _roomMappings.GetAllAsync();
        var vidarRooms = (await _roomRepo.GetAllAsync()).ToDictionary(r => r.Id, r => r.Name);

        // Distinct external rooms from BOTH unaccepted (discovered) and accepted (device settings) devices.
        var discovered = (await _discoveredRepo.GetAllAsync()).Where(d => d.CommunicationType == pluginId)
            .Select(d => Labels(d.Metadata));
        var accepted = (await _deviceRepo.GetAllAsync()).Where(d => d.CommunicationType == pluginId)
            .Select(d => Labels(d.Settings));

        var rooms = discovered.Concat(accepted)
            .Where(x => x.Scope.Length > 0 && x.RoomId.Length > 0)
            .GroupBy(x => (x.Scope, x.RoomId))
            .Select(g =>
            {
                var (scope, roomId) = g.Key;
                var name = g.Select(x => x.Name).FirstOrDefault(n => n.Length > 0) ?? roomId;
                var map = mappings.FirstOrDefault(m => m.PluginId == pluginId && m.Serial == scope && m.ExternalRoomId == roomId);
                Guid? vidarId = map?.VidarRoomId;
                string? vidarName = vidarId is Guid id && vidarRooms.TryGetValue(id, out var n) ? n : null;
                return new ExternalRoomResponse(pluginId, scope, roomId, name, vidarId, vidarName);
            })
            .OrderBy(r => r.ExternalRoomName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Ok(rooms);
    }

    [HttpPut]
    public async Task<IActionResult> PutRoomMapping([FromBody] RoomMappingRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.PluginId) || string.IsNullOrWhiteSpace(req.Scope)
            || string.IsNullOrWhiteSpace(req.ExternalRoomId))
            return BadRequest(new { error = "pluginId, scope and externalRoomId are required" });

        Guid? vidarRoomId = req.VidarRoomId;

        if (!string.IsNullOrWhiteSpace(req.CreateRoomName))
        {
            var room = new RoomConfiguration { Id = Guid.NewGuid(), Name = req.CreateRoomName.Trim() };
            await _roomRepo.CreateAsync(room);
            vidarRoomId = room.Id;
        }

        // Null target with no create → unmap. No device is moved.
        if (vidarRoomId is null)
        {
            await _roomMappings.DeleteAsync(req.PluginId, req.Scope, req.ExternalRoomId);
            return Ok(new RoomMappingResponse(req.PluginId, req.Scope, req.ExternalRoomId, null));
        }

        var roomName = req.ExternalRoomName ?? "";
        var existing = await _roomMappings.GetByExternalAsync(req.PluginId, req.Scope, req.ExternalRoomId);
        // RoomMapping.Serial is the stored name of what the API calls the scope.
        var mapping = existing ?? new RoomMapping
        {
            Id = Guid.NewGuid(), PluginId = req.PluginId, Serial = req.Scope,
            ExternalRoomId = req.ExternalRoomId, ExternalRoomName = roomName,
        };
        mapping.ExternalRoomName = roomName;
        mapping.VidarRoomId = vidarRoomId;
        await _roomMappings.UpsertAsync(mapping);

        // Re-assign already-accepted devices of this external room to the mapped Vidar room.
        var devices = await _deviceRepo.GetAllAsync();
        foreach (var d in devices.Where(d => d.CommunicationType == req.PluginId
            && d.Settings.GetValueOrDefault(ExternalRoomLabels.Scope, "") == req.Scope
            && d.Settings.GetValueOrDefault(ExternalRoomLabels.RoomId, "") == req.ExternalRoomId))
        {
            d.RoomId = vidarRoomId.Value;
            await _deviceRepo.UpdateAsync(d);
        }

        return Ok(new RoomMappingResponse(req.PluginId, req.Scope, req.ExternalRoomId, vidarRoomId));
    }

    private static (string Scope, string RoomId, string Name) Labels(IReadOnlyDictionary<string, string> labels) =>
        (labels.GetValueOrDefault(ExternalRoomLabels.Scope, ""),
         labels.GetValueOrDefault(ExternalRoomLabels.RoomId, ""),
         labels.GetValueOrDefault(ExternalRoomLabels.RoomName, ""));
}

public sealed record ExternalRoomResponse(
    string PluginId, string Scope, string ExternalRoomId, string ExternalRoomName,
    Guid? VidarRoomId, string? VidarRoomName);

public sealed record RoomMappingRequest(
    string PluginId, string Scope, string ExternalRoomId, string? ExternalRoomName,
    Guid? VidarRoomId, string? CreateRoomName);

public sealed record RoomMappingResponse(string PluginId, string Scope, string ExternalRoomId, Guid? VidarRoomId);
