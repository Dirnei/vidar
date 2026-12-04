using Vidar.Communication.Samsung;
using Vidar.Core.Messages;

namespace Vidar.Communication.Samsung.Tests;

public class SamsungBridgeActorTests
{
    [Fact]
    public void ConfigFromRegistration_reads_settings()
    {
        var reg = new RegisterDeviceForPolling(
            Guid.NewGuid(), "samsung", "dev1", new(),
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

    [Theory]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("false", false)]
    [InlineData(null, false)]
    public void ConfigFromRegistration_reads_frameTv(string? stored, bool expected)
    {
        // The re-published capability set is derived from this flag, so a Frame that loses it here
        // silently loses its Art Mode toggle on the next restart.
        var settings = new Dictionary<string, string> { ["host"] = "192.0.2.30" };
        if (stored is not null) settings["frameTv"] = stored;

        var reg = new RegisterDeviceForPolling(
            Guid.NewGuid(), "samsung", "dev3", new(), settings);

        Assert.Equal(expected, SamsungBridgeActor.ConfigFromRegistration(reg).FrameTv);
    }

    [Fact]
    public void ConfigFromRegistration_without_settings_has_no_host_and_falls_back_to_nativeid()
    {
        var reg = new RegisterDeviceForPolling(
            Guid.NewGuid(), "samsung", "dev2", new(), new Dictionary<string, string>());

        var cfg = SamsungBridgeActor.ConfigFromRegistration(reg);

        Assert.Equal("", cfg.Host);
        Assert.Equal("dev2", cfg.DeviceId);
        Assert.Equal("dev2", cfg.Name);
        Assert.Equal("", cfg.Token);
    }
}
