using E3dc;
using Vidar.Core.Messages;

namespace Vidar.Communication.E3dc;

public static class E3dcStateMapper
{
    public static List<DeviceStateUpdate> MapSnapshot(Guid deviceId, EmsPowerSnapshot snapshot)
    {
        return
        [
            new DeviceStateUpdate(deviceId, "solarProduction", snapshot.PvWatts),
            new DeviceStateUpdate(deviceId, "gridPower", snapshot.GridWatts),
            new DeviceStateUpdate(deviceId, "consumption", snapshot.HomeWatts),
            new DeviceStateUpdate(deviceId, "batteryCharge", Percent(snapshot.Soc)),
            new DeviceStateUpdate(deviceId, "batteryPower", snapshot.BatteryWatts),
            new DeviceStateUpdate(deviceId, "additionalPower", snapshot.AdditionalWatts),
            new DeviceStateUpdate(deviceId, "autarky", Percent(snapshot.Autarky)),
            new DeviceStateUpdate(deviceId, "selfConsumption", Percent(snapshot.SelfConsumption)),
        ];
    }

    private static double Percent(float value) => Math.Round((double)value, 1);
}
