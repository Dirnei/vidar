using Vidar.Core.Capabilities;

namespace Vidar.Communication.UniFi.Tests;

public class UniFiCapabilityModelTests
{
    [Theory]
    [InlineData("switching", DeviceClasses.NetworkSwitch)]
    [InlineData("routing", DeviceClasses.NetworkRouter)]
    [InlineData("access_point", DeviceClasses.NetworkAccessPoint)]
    [InlineData("switching,access_point", DeviceClasses.NetworkSwitch)]
    [InlineData("", DeviceClasses.Unknown)]
    public void Network_device_class_comes_from_the_features_metadata(string features, string expected)
    {
        var metadata = new Dictionary<string, string> { ["name"] = "USW", ["features"] = features };

        Assert.Equal(expected, UniFiCapabilityModel.NetworkDeviceClass(metadata));
    }

    [Fact]
    public void Network_device_without_features_is_unknown()
    {
        Assert.Equal(DeviceClasses.Unknown, UniFiCapabilityModel.NetworkDeviceClass(new Dictionary<string, string>()));
    }

    [Fact]
    public void Declared_network_class_matches_what_the_platform_would_infer()
    {
        var metadata = new Dictionary<string, string> { ["features"] = "access_point" };
        var caps = new List<CapabilityDescriptor> { new() { Key = "uptime", Label = "Uptime", Unit = UnitType.Number } };

        Assert.Equal(DeviceClassInference.Infer(caps, metadata), UniFiCapabilityModel.NetworkDeviceClass(metadata));
    }

    [Fact]
    public void Camera_is_a_snapshot_capability_and_a_camera_class()
    {
        var caps = UniFiCapabilityModel.CameraCapabilities();

        Assert.Equal(new[] { "camera", "cameraModel", "cameraState" }, caps.Select(c => c.Key));
        Assert.Equal(CapabilityTypes.CameraSnapshot, caps[0].Type);
        Assert.Equal(UnitType.Url, caps[0].Unit);
        Assert.Equal(DeviceClasses.Camera, UniFiCapabilityModel.CameraClass);
        Assert.Equal(DeviceClasses.Camera, DeviceClassInference.Infer(caps));
    }

    [Fact]
    public void Client_is_a_presence_device()
    {
        Assert.Equal(DeviceClasses.Presence, UniFiCapabilityModel.ClientClass);
    }
}
