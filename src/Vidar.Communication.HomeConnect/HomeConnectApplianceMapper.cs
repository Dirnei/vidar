using TurboHomeConnect.Model;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;

namespace Vidar.Communication.HomeConnect;

public static class HomeConnectApplianceMapper
{
    public const string DeviceClass = DeviceClasses.Appliance;

    // An appliance's operation state; not in the well-known catalogue.
    public const string OperationStateType = "appliance.operation_state";

    // BSH.Common.EnumType.OperationState, as HomeConnectStateMapper simplifies it (last segment).
    public static List<string> OperationStates() => new List<string>
    {
        "Inactive", "Ready", "DelayedStart", "Run", "Pause", "ActionRequired", "Finished", "Error", "Aborted",
    };

    public static DeviceDiscovered Map(HomeAppliance appliance)
    {
        var metadata = new Dictionary<string, string> { ["type"] = appliance.Type };

        if (appliance.Brand is not null)
            metadata["brand"] = appliance.Brand;
        if (appliance.Name is not null)
            metadata["name"] = appliance.Name;
        if (appliance.ENumber is not null)
            metadata["enumber"] = appliance.ENumber;
        if (appliance.Vib is not null)
            metadata["vib"] = appliance.Vib;

        var capabilities = new List<CapabilityDescriptor>
        {
            new() { Key = "switch", Label = "Power", Unit = UnitType.OnOff, Commandable = true, Type = CapabilityTypes.Switch },
            new()
            {
                Key = "operationState", Label = "Operation State", Unit = UnitType.Text,
                Type = OperationStateType, Kind = ValueKind.Enum, Values = OperationStates(),
            },
            new() { Key = "remainingTime", Label = "Remaining Time", Unit = UnitType.Number },
            new() { Key = "progress", Label = "Progress", Unit = UnitType.Percent },
        };

        return new DeviceDiscovered(
            DeviceId: Guid.NewGuid(),
            CommunicationType: "homeconnect",
            NativeId: appliance.HaId,
            Capabilities: capabilities,
            Metadata: metadata,
            DeviceClass: DeviceClass);
    }
}
