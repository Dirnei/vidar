using Vidar.Core.Capabilities;

namespace Vidar.Communication.UniFi;

// What the UniFi integration tells the platform about the kind of device it discovered.
public static class UniFiCapabilityModel
{
    /// <summary>A tracked network client: present or not.</summary>
    public const string ClientClass = DeviceClasses.Presence;

    /// <summary>A UniFi Protect camera.</summary>
    public const string CameraClass = DeviceClasses.Camera;

    /// <summary>
    /// A network device's class from its <c>features</c> metadata (switching / routing /
    /// access_point); <c>unknown</c> when it reports none of them.
    /// </summary>
    public static string NetworkDeviceClass(IReadOnlyDictionary<string, string> metadata)
    {
        var features = metadata.GetValueOrDefault("features", "");
        if (features.Contains("switching", StringComparison.Ordinal)) return DeviceClasses.NetworkSwitch;
        if (features.Contains("routing", StringComparison.Ordinal)) return DeviceClasses.NetworkRouter;
        if (features.Contains("access_point", StringComparison.Ordinal)) return DeviceClasses.NetworkAccessPoint;
        return DeviceClasses.Unknown;
    }

    public static List<CapabilityDescriptor> CameraCapabilities() => new List<CapabilityDescriptor>
    {
        new() { Key = "camera", Label = "Camera", Unit = UnitType.Url, Type = CapabilityTypes.CameraSnapshot },
        new() { Key = "cameraModel", Label = "Model", Unit = UnitType.Text },
        new() { Key = "cameraState", Label = "State", Unit = UnitType.Text },
    };
}
