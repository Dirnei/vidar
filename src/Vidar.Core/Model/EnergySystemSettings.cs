namespace Vidar.Core.Model;

/// <summary>
/// Settings of an energy system device that the platform reads, whatever integration the device
/// belongs to. An integration offers one by declaring a per-device setting with this key in its
/// manifest; the user fills it in on the device page.
/// </summary>
public static class EnergySystemSettings
{
    /// <summary>The most power the inverter can deliver to the house, in kilowatts.</summary>
    public const string InverterLimitKw = "inverterLimitKw";

    /// <summary>Used while the setting is missing or unusable.</summary>
    public const int DefaultInverterLimitW = 12000;
}
