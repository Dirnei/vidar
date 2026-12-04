using Vidar.Core.Capabilities;

namespace Vidar.Communication.Roborock;

public static class RoborockModelRegistry
{
    public const string DeviceClass = DeviceClasses.Vacuum;

    // Vacuum keys are already namespaced (`vacuum.<role>`), so the key is the semantic type. The
    // shape follows the unit, except that an Action is a trigger, not a boolean.
    private static CapabilityDescriptor Describe(string key, string label, UnitType unit, bool commandable,
        double? min, double? max) =>
        new()
        {
            Key = key, Label = label, Unit = unit, Commandable = commandable, Min = min, Max = max,
            Type = key,
            Kind = unit == UnitType.Action ? ValueKind.Trigger : Units.KindOf(unit),
        };

    private static CapabilityDescriptor Read(string key, string label, UnitType unit,
        double? min = null, double? max = null) =>
        Describe(key, label, unit, false, min, max);

    private static CapabilityDescriptor Cmd(string key, string label, UnitType unit,
        double? min = null, double? max = null) =>
        Describe(key, label, unit, true, min, max);

    // Default vacuum profile — covers the Qrevo S Pro and any python-roborock V1 device.
    private static readonly IReadOnlyList<CapabilityDescriptor> DefaultCapabilities = new[]
    {
        Read("vacuum.state", "State", UnitType.Text),
        Read("vacuum.battery", "Battery", UnitType.Percent, 0, 100),
        Read("vacuum.wasteWaterFull", "Waste water full", UnitType.YesNo),
        Read("vacuum.freshWaterLow", "Fresh water low", UnitType.YesNo),
        Cmd("vacuum.fanPower", "Suction", UnitType.Number, 101, 106),
        Cmd("vacuum.start", "Start", UnitType.Action),
        Cmd("vacuum.stop", "Stop", UnitType.Action),
        Cmd("vacuum.pause", "Pause", UnitType.Action),
        Cmd("vacuum.dock", "Return to dock", UnitType.Action),
        Cmd("vacuum.locate", "Locate", UnitType.Action),
        Cmd("vacuum.resume", "Resume", UnitType.Action),
        Cmd("vacuum.cleanSegments", "Clean rooms", UnitType.Text),
        Read("vacuum.rooms", "Rooms", UnitType.Text),
        Read("vacuum.scenes", "Routines", UnitType.Text),
        Cmd("vacuum.runScene", "Run routine", UnitType.Number),
    };

    public static bool IsSupported(string model) => !string.IsNullOrWhiteSpace(model);

    public static RoborockModelProfile Resolve(string model) =>
        new(model, DefaultCapabilities);

    public static IReadOnlyList<CapabilityDescriptor> Capabilities(string model) =>
        Resolve(model).Capabilities;
}
