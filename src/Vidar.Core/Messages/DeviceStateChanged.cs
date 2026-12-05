using Vidar.Core.Wire;
namespace Vidar.Core.Messages;
public sealed record DeviceStateChanged(Guid DeviceId, string CapabilityKey, CapabilityValue Value, DateTime Timestamp) : IWithDeviceId, IVidarWire;
