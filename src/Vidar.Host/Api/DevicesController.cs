using Akka.Actor;
using Akka.Hosting;
using Microsoft.AspNetCore.Mvc;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;
using Vidar.Core.Wire;
using Vidar.Host.Actors;
using Vidar.Host.Api.Dto;
using Vidar.Host.Persistence;

namespace Vidar.Host.Api;

[ApiController]
[Route("api/devices")]
public sealed class DevicesController : ControllerBase
{
    private readonly IDeviceRepository _deviceRepo;
    private readonly IDeviceStateRepository _stateRepo;
    private readonly IRoomRepository _roomRepo;
    private readonly IGroupRepository _groupRepo;
    private readonly IHistoryRepository _historyRepo;
    private readonly IRequiredActor<DeviceTwinRegion> _twinRegion;
    private readonly IRequiredActor<PluginRegistry> _pluginRegistryProvider;
    private readonly IRequiredActor<ApplicationStatusActor> _statusActorProvider;
    private readonly IPluginManifestRepository _manifests;
    private readonly ILogger<DevicesController> _logger;
    private readonly CommandValidationOptions _validation;

    public DevicesController(
        IDeviceRepository deviceRepo,
        IDeviceStateRepository stateRepo,
        IRoomRepository roomRepo,
        IGroupRepository groupRepo,
        IHistoryRepository historyRepo,
        IRequiredActor<DeviceTwinRegion> twinRegion,
        IRequiredActor<PluginRegistry> pluginRegistryProvider,
        IRequiredActor<ApplicationStatusActor> statusActorProvider,
        IPluginManifestRepository manifests,
        ILogger<DevicesController> logger,
        CommandValidationOptions validation)
    {
        _validation = validation;
        _manifests = manifests;
        _deviceRepo = deviceRepo;
        _stateRepo = stateRepo;
        _roomRepo = roomRepo;
        _groupRepo = groupRepo;
        _historyRepo = historyRepo;
        _twinRegion = twinRegion;
        _pluginRegistryProvider = pluginRegistryProvider;
        _statusActorProvider = statusActorProvider;
        _logger = logger;
    }

    private Task<Dictionary<string, ApplicationStatusUpdate>> GetPluginStatusesAsync() =>
        PluginStatusLookup.FetchAsync(_statusActorProvider, _logger);

    // Optional filters, combined with AND: a capability's semantic type, the device class, the room.
    [HttpGet]
    public async Task<IActionResult> GetAll(
        [FromQuery] string? capabilityType = null,
        [FromQuery] string? deviceClass = null,
        [FromQuery] Guid? roomId = null)
    {
        var devices = await _deviceRepo.GetAllAsync();
        if (!string.IsNullOrWhiteSpace(capabilityType))
            devices = devices.Where(d => d.Capabilities.Any(c => c.Type == capabilityType)).ToList();
        if (!string.IsNullOrWhiteSpace(deviceClass))
            devices = devices.Where(d => DeviceClassResolver.Resolve(d) == deviceClass).ToList();
        if (roomId is { } room)
            devices = devices.Where(d => d.RoomId == room).ToList();

        var states = await _stateRepo.GetByDeviceIdsAsync(devices.Select(d => d.Id));
        var rooms = await _roomRepo.GetAllAsync();
        var groups = await _groupRepo.GetAllAsync();
        var pluginStatuses = await GetPluginStatusesAsync();
        var stateMap = states.ToDictionary(s => s.DeviceId);
        var roomMap = rooms.ToDictionary(r => r.Id, r => r.Name);
        // Build deviceId -> (groupId, groupName) lookup
        var deviceGroupMap = new Dictionary<Guid, (Guid GroupId, string GroupName)>();
        foreach (var g in groups)
        {
            foreach (var deviceId in g.DeviceIds)
                deviceGroupMap[deviceId] = (g.Id, g.Name);
        }

        var response = devices.Select(d =>
        {
            stateMap.TryGetValue(d.Id, out var state);
            roomMap.TryGetValue(d.RoomId, out var roomName);
            deviceGroupMap.TryGetValue(d.Id, out var groupInfo);
            var stateDict = state?.States;
            pluginStatuses.TryGetValue(d.CommunicationType, out var pluginStatus);
            var (health, healthReason) = DeviceHealthJoin.Effective(state?.Online, state?.HealthReason, pluginStatus);
            return new DeviceResponse(d.Id, d.Name, d.RoomId, roomName, d.CommunicationType, d.Capabilities, stateDict, state?.Online, d.Settings,
                groupInfo.GroupId == Guid.Empty ? null : groupInfo.GroupId,
                groupInfo.GroupName,
                health, healthReason, state?.LastUpdated, DeviceClassResolver.Resolve(d));
        }).ToList();

        return Ok(response);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id)
    {
        var device = await _deviceRepo.GetByIdAsync(id);
        if (device == null) return NotFound();

        var state = await _stateRepo.GetByDeviceIdAsync(id);
        var room = await _roomRepo.GetByIdAsync(device.RoomId);
        var stateDict = state?.States;

        var groups = await _groupRepo.GetAllAsync();
        var group = groups.FirstOrDefault(g => g.DeviceIds.Contains(id));

        var pluginStatuses = await GetPluginStatusesAsync();
        pluginStatuses.TryGetValue(device.CommunicationType, out var pluginStatus);
        var (health, healthReason) = DeviceHealthJoin.Effective(state?.Online, state?.HealthReason, pluginStatus);

        return Ok(new DeviceResponse(
            device.Id, device.Name, device.RoomId, room?.Name,
            device.CommunicationType, device.Capabilities, stateDict, state?.Online, device.Settings,
            group?.Id, group?.Name,
            health, healthReason, state?.LastUpdated, DeviceClassResolver.Resolve(device)));
    }

    [HttpPost("{id:guid}/command")]
    public async Task<IActionResult> SendCommand(Guid id, [FromBody] DeviceCommandRequest request)
    {
        var device = await _deviceRepo.GetByIdAsync(id);
        if (device == null) return NotFound();

        // Convert the JSON value to a primitive / field dictionary so it survives Akka
        // serialization, then check it against the capability before the twin hears about it:
        // a rejected command reaches neither the plugin nor the command history.
        var value = CommandValue.FromJson(request.Value);
        var check = CommandValidator.Check(device.Capabilities, request.CapabilityKey, value);
        object? forward = check.Normalized;
        if (!check.Ok)
        {
            if (_validation.Enforce)
            {
                _logger.LogInformation("Rejected command {Capability} for device {DeviceId}: {Code} {Reason}",
                    request.CapabilityKey, id, check.Code, check.Message);
                return BadRequest(new CommandRejectedResponse(check.Code!, check.Message!, request.CapabilityKey));
            }

            _logger.LogWarning(
                "Command validation (warn mode): device {DeviceId} ({DeviceName}) capability {Capability}: {Code} {Reason} - forwarding unchanged",
                id, device.Name, request.CapabilityKey, check.Code, check.Message);
            forward = value;
        }

        // REST value â†’ wire value. Everything CommandValue.FromJson yields is a capability value.
        var command = new DeviceCommand(id, device.CommunicationType, device.NativeId, request.CapabilityKey,
            CapabilityValue.From(forward));
        _logger.LogInformation("Sending command {Capability}={Value} ({Type}) to device {DeviceId}",
            request.CapabilityKey, forward, forward?.GetType().Name ?? "null", id);
        var region = _twinRegion.ActorRef;
        region.Tell(command);
        return Accepted();
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] ConfigureDeviceRequest request)
    {
        var device = await _deviceRepo.GetByIdAsync(id);
        if (device == null) return NotFound();
        device.Name = request.Name;
        device.RoomId = request.RoomId;
        await _deviceRepo.UpdateAsync(device);
        return NoContent();
    }

    [HttpPut("{id:guid}/settings")]
    public async Task<IActionResult> UpdateSettings(Guid id, [FromBody] UpdateDeviceSettingsRequest request)
    {
        var device = await _deviceRepo.GetByIdAsync(id);
        if (device == null) return NotFound();

        // Only the per-device settings the owning plugin declares in its manifest can be changed.
        // Everything else in device.Settings is the plugin's own bookkeeping from discovery.
        var manifest = await _manifests.GetByIdAsync(device.CommunicationType);
        var declared = (manifest?.DeviceSettings ?? new List<PluginField>()).Select(f => f.Key).ToHashSet();
        var undeclared = request.Settings.Keys.Where(k => !declared.Contains(k)).ToList();
        if (undeclared.Count > 0)
            return BadRequest(new { error = $"'{undeclared[0]}' is not a setting of this device", field = undeclared[0] });

        var changed = false;
        foreach (var kvp in request.Settings)
        {
            var value = kvp.Value?.Trim() ?? "";
            if (device.Settings.GetValueOrDefault(kvp.Key) == value) continue;
            device.Settings[kvp.Key] = value;
            changed = true;
        }

        if (!changed) return NoContent();

        await _deviceRepo.UpdateAsync(device);

        // Hand the device's updated settings to its plugin: a registration for a device it
        // already knows replaces what it had (e.g. a new address).
        var msg = new RegisterDeviceForPolling(
            device.Id, device.CommunicationType, device.NativeId, device.Capabilities, device.Settings);
        var pluginRegistry = await _pluginRegistryProvider.GetAsync();
        pluginRegistry.Tell(new RouteToPlugin(device.CommunicationType, msg));
        _logger.LogInformation("Re-registered device {DeviceId} with its plugin after a settings change", id);

        return NoContent();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var device = await _deviceRepo.GetByIdAsync(id);
        if (device == null) return NotFound();
        await _deviceRepo.DeleteAsync(id);
        return NoContent();
    }

    [HttpGet("{id:guid}/history/state")]
    public async Task<IActionResult> GetStateHistory(
        Guid id,
        [FromQuery] int skip = 0,
        [FromQuery] int limit = 20,
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null)
    {
        var entries = await _historyRepo.GetStateHistoryAsync(id, skip, limit, from, to);
        var response = entries.Select(e => new { e.Capability, e.Value, e.Timestamp });
        return Ok(response);
    }

    [HttpGet("{id:guid}/history/commands")]
    public async Task<IActionResult> GetCommandHistory(
        Guid id,
        [FromQuery] int skip = 0,
        [FromQuery] int limit = 20,
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null)
    {
        var entries = await _historyRepo.GetCommandHistoryAsync(id, skip, limit, from, to);
        var response = entries.Select(e => new { e.Capability, e.Value, e.Source, e.Timestamp });
        return Ok(response);
    }
}
