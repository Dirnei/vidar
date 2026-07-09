using Vidar.Communication.Samsung;
using Vidar.Core.Messages;

namespace Vidar.Communication.Samsung.Tests;

public class SamsungBridgeActorTests
{
    [Fact]
    public void ConfigFromRegistration_reads_settings()
    {
        var reg = new RegisterDeviceForPolling(
            Guid.NewGuid(), "samsung", "dev1", "192.0.2.10", 0, new(),
            new Dictionary<string, string>
            {
                ["host"] = "192.0.2.10",
                ["mac"] = "AA:BB:CC:DD:EE:FF",
                ["token"] = "tok",
                ["model"] = "UE55",
                ["name"] = "Living Room TV",
            });

        var cfg = SamsungBridgeActor.ConfigFromRegistration(reg);

        Assert.Equal("192.0.2.10", cfg.Host);
        Assert.Equal("dev1", cfg.DeviceId);
        Assert.Equal("AA:BB:CC:DD:EE:FF", cfg.Mac);
        Assert.Equal("tok", cfg.Token);
        Assert.Equal("UE55", cfg.Model);
        Assert.Equal("Living Room TV", cfg.Name);
    }

    [Fact]
    public void ConfigFromRegistration_falls_back_to_host_and_nativeid()
    {
        var reg = new RegisterDeviceForPolling(
            Guid.NewGuid(), "samsung", "dev2", "192.0.2.20", 0, new(), null);

        var cfg = SamsungBridgeActor.ConfigFromRegistration(reg);

        Assert.Equal("192.0.2.20", cfg.Host);
        Assert.Equal("dev2", cfg.DeviceId);
        Assert.Equal("dev2", cfg.Name);
        Assert.Equal("", cfg.Token);
    }
}
