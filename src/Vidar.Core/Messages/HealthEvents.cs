using Vidar.Core.Wire;
namespace Vidar.Core.Messages;

/// <summary>Edge-triggered plugin health transition, published on "plugin-health-changes".
/// Status is the effective status (including host-synthesized "unreachable").</summary>
public sealed record PluginHealthChanged(string PluginId, string Status, string? Reason) : IVidarWire;

/// <summary>Edge-triggered device-level health transition, published on "device-health-changes".
/// Carries the device's own health; clients join it with plugin health themselves.</summary>
public sealed record DeviceHealthChanged(Guid DeviceId, bool Online, string? Reason) : IVidarWire;
