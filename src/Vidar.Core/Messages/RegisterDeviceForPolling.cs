using Vidar.Core.Wire;
using Vidar.Core.Capabilities;
namespace Vidar.Core.Messages;
public sealed record RegisterDeviceForPolling(
    Guid DeviceId,
    string CommunicationType,
    string NativeId,
    List<CapabilityDescriptor> Capabilities,
    // Per-device settings (persisted on the DeviceConfiguration) carried through to the worker:
    // everything a plugin needs to reach the device again after a restart (address, generation,
    // access code, friendly name, ...). Never null.
    Dictionary<string, string> Settings) : IVidarWire;
