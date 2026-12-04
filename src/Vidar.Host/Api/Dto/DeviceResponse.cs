using Vidar.Core.Capabilities;

namespace Vidar.Host.Api.Dto;

public sealed record DeviceResponse(
    Guid Id,
    string Name,
    Guid RoomId,
    string? RoomName,
    string CommunicationType,
    List<CapabilityDescriptor> Capabilities,
    Dictionary<string, object>? State,
    bool? Online,
    Dictionary<string, string>? Settings,
    Guid? GroupId,
    string? GroupName,
    // Effective health joined at read time with the owning plugin's health (worst wins).
    string Health = "online",
    string? HealthReason = null,
    DateTime? LastUpdated = null,
    // What kind of thing the device is (see DeviceClasses); never null.
    string DeviceClass = "unknown");
