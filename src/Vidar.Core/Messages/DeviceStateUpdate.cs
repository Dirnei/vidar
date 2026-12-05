using Vidar.Core.Wire;
namespace Vidar.Core.Messages;
public sealed record DeviceStateUpdate(Guid DeviceId, string CapabilityKey, CapabilityValue Value) : IWithDeviceId, IVidarWire;
