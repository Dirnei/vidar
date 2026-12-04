using TurboHomeConnect.Model;
using Vidar.Communication.HomeConnect;
using Vidar.Core.Capabilities;

namespace Vidar.Communication.HomeConnect.Tests;

public class HomeConnectCapabilityModelTests
{
    private static Vidar.Core.Messages.DeviceDiscovered Map() => HomeConnectApplianceMapper.Map(new HomeAppliance(
        HaId: "BOSCH-HCS06COM1-68A40E27EC5A", Vib: "SMV6ZCX49E", Brand: "Bosch", Type: "Dishwasher",
        Name: "Dishwasher Kitchen", ENumber: "SMV6ZCX49E/14", Connected: true));

    [Fact]
    public void Appliance_is_declared_an_appliance_although_it_has_a_switch()
    {
        var discovered = Map();

        Assert.Equal(DeviceClasses.Appliance, discovered.DeviceClass);
        // Inference alone would call it a switch: the declared class has to win.
        Assert.Equal(DeviceClasses.Switch, DeviceClassInference.Infer(discovered.Capabilities));
    }

    [Fact]
    public void OperationState_is_an_enum_with_its_known_values()
    {
        var state = Map().Capabilities.Single(c => c.Key == "operationState");

        Assert.Equal(ValueKind.Enum, state.Kind);
        Assert.Equal(HomeConnectApplianceMapper.OperationStateType, state.Type);
        Assert.False(state.Commandable);
        Assert.IsType<List<string>>(state.Values);
        Assert.Equal(
            new[] { "Inactive", "Ready", "DelayedStart", "Run", "Pause", "ActionRequired", "Finished", "Error", "Aborted" },
            state.Values);
    }

    [Theory]
    [InlineData("BSH.Common.EnumType.OperationState.Run")]
    [InlineData("BSH.Common.EnumType.OperationState.Finished")]
    [InlineData("BSH.Common.EnumType.OperationState.DelayedStart")]
    public void Reported_operation_states_are_among_the_declared_values(string raw)
    {
        Assert.Contains(HomeConnectStateMapper.SimplifyEnumValue(raw), HomeConnectApplianceMapper.OperationStates());
    }

    [Fact]
    public void Switch_is_typed_and_the_rest_upgrades_to_generic_numbers()
    {
        var caps = CapabilityUpgrade.UpgradeAll(Map().Capabilities).ToDictionary(c => c.Key);

        Assert.Equal(CapabilityTypes.Switch, caps["switch"].Type);
        Assert.Equal(ValueKind.Boolean, caps["switch"].Kind);
        Assert.Equal(CapabilityTypes.Generic, caps["remainingTime"].Type);
        Assert.Equal(ValueKind.Numeric, caps["progress"].Kind);
    }
}
