using Vidar.Core.Wire;
namespace Vidar.Core.Messages;

/// <summary>A device is unreachable or otherwise broken; carries a human-readable reason.
/// Extends the older one-way <see cref="DeviceOffline"/> (kept as a reason-less alias).</summary>
public sealed record DeviceUnhealthy(Guid DeviceId, string Reason) : IWithDeviceId, IVidarWire;

/// <summary>A previously unhealthy device is reachable again.</summary>
public sealed record DeviceHealthy(Guid DeviceId) : IWithDeviceId, IVidarWire;
