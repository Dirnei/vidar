using Vidar.Core.Wire;
namespace Vidar.Core.Messages;
public sealed record DeviceCommand(Guid DeviceId, string CommunicationType, string NativeId, string CapabilityKey, CapabilityValue Value) : IWithDeviceId, IVidarWire;
