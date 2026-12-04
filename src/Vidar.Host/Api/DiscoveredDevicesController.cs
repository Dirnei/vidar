using Akka.Actor;
using Akka.Hosting;
using Microsoft.AspNetCore.Mvc;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Core.Plugins;
using Vidar.Host.Api.Dto;
using Vidar.Host.Persistence;

namespace Vidar.Host.Api;

[ApiController]
[Route("api/devices/discovered")]
public sealed class DiscoveredDevicesController : ControllerBase
{
    private readonly IDiscoveredDeviceRepository _discoveredRepo;
    private readonly IDeviceRepository _deviceRepo;
    private readonly IRequiredActor<PluginRegistry> _pluginRegistryProvider;
    private readonly IRoomMappingRepository _roomMappings;

    public DiscoveredDevicesController(IDiscoveredDeviceRepository discoveredRepo, IDeviceRepository deviceRepo, IRequiredActor<PluginRegistry> pluginRegistryProvider, IRoomMappingRepository roomMappings)
    {
        _discoveredRepo = discoveredRepo;
        _deviceRepo = deviceRepo;
        _pluginRegistryProvider = pluginRegistryProvider;
        _roomMappings = roomMappings;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        var discovered = await _discoveredRepo.GetAllAsync();
        var configured = await _deviceRepo.GetAllAsync();
        var configuredNativeIds = configured.Select(d => d.NativeId).ToHashSet();

        var response = discovered
            .Where(d => !configuredNativeIds.Contains(d.NativeId))
            .Select(d => new DiscoveredDeviceResponse(
                d.Id, d.CommunicationType, d.NativeId, d.Capabilities, d.Metadata, d.DiscoveredAt,
                DeviceClassResolver.Resolve(d)))
            .ToList();
        return Ok(response);
    }

    [HttpPost("{id:guid}/configure")]
    public async Task<IActionResult> Configure(Guid id, [FromBody] ConfigureDeviceRequest request)
    {
        var discovered = await _discoveredRepo.GetByIdAsync(id);
        if (discovered == null) return NotFound();

        // Copy relevant metadata into Settings so it is available after the DiscoveredDevice is deleted
        var settings = new Dictionary<string, string>();
        foreach (var kv in discovered.Metadata)
            settings[kv.Key] = kv.Value;

        // Merge optional per-device settings overlay (e.g. local IP for Dyson)
        if (request.Settings is not null)
            foreach (var kv in request.Settings)
                settings[kv.Key] = kv.Value;

        // Auto-apply a room mapping when the caller didn't pick a room explicitly and the device
        // carries external-room metadata (e.g. a Loxone control's room). Explicit RoomId always wins.
        var roomId = request.RoomId;
        if (roomId == Guid.Empty)
        {
            var serial = settings.GetValueOrDefault("serial", "");
            var externalRoomId = settings.GetValueOrDefault("loxoneRoomUuid", "");
            if (serial.Length > 0 && externalRoomId.Length > 0)
            {
                var mapping = await _roomMappings.GetByExternalAsync(discovered.CommunicationType, serial, externalRoomId);
                if (mapping?.VidarRoomId is Guid mapped) roomId = mapped;
            }
        }

        var device = new DeviceConfiguration
        {
            Id = Guid.NewGuid(),
            Name = request.Name,
            RoomId = roomId,
            CommunicationType = discovered.CommunicationType,
            NativeId = discovered.NativeId,
            Capabilities = discovered.Capabilities,
            Settings = settings,
            DeviceClass = DeviceClassResolver.Resolve(discovered)
        };

        await _deviceRepo.CreateAsync(device);
        await _discoveredRepo.DeleteAsync(id);

        // Route registration to the appropriate plugin via PluginRegistry
        var pluginRegistry = await _pluginRegistryProvider.GetAsync();

        var host = discovered.Metadata.GetValueOrDefault("host", "");
        var friendlyName = discovered.Metadata.GetValueOrDefault("friendly_name", device.NativeId);
        int.TryParse(discovered.Metadata.GetValueOrDefault("generation", "0"), out var generation);

        var reg = new RegisterDeviceForPolling(
            device.Id, device.CommunicationType, device.NativeId,
            discovered.CommunicationType == "shelly" ? host : friendlyName,
            generation, device.Capabilities, device.Settings);

        pluginRegistry.Tell(new RouteToPlugin(discovered.CommunicationType, reg));

        return Created($"/api/devices/{device.Id}", new DeviceResponse(
            device.Id, device.Name, device.RoomId, null,
            device.CommunicationType, device.Capabilities, null, true, device.Settings,
            null, null, DeviceClass: DeviceClassResolver.Resolve(device)));
    }
}
