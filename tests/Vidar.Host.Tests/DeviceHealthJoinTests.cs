using Vidar.Core.Messages;
using Vidar.Host.Api;

namespace Vidar.Host.Tests;

public sealed class DeviceHealthJoinTests
{
    private static ApplicationStatusUpdate Plugin(string status, string? error = null) =>
        new("e3dc", status, 1, error);

    [Fact]
    public void HealthyDeviceAndPlugin_IsOnline()
    {
        var (health, reason) = DeviceHealthJoin.Effective(true, null, Plugin("running"));
        Assert.Equal("online", health);
        Assert.Null(reason);
    }

    [Theory]
    [InlineData("error")]
    [InlineData("unreachable")]
    [InlineData("stopped")]
    [InlineData("awaiting_auth")]
    public void UnhealthyPlugin_WinsOverHealthyDevice(string pluginStatus)
    {
        var (health, reason) = DeviceHealthJoin.Effective(true, null, Plugin(pluginStatus, "no data received for 6d"));
        Assert.Equal("unreachable", health);
        Assert.Equal("no data received for 6d", reason);
    }

    [Fact]
    public void UnhealthyPluginWithoutReason_FallsBackToStatusText()
    {
        var (health, reason) = DeviceHealthJoin.Effective(true, null, Plugin("stopped"));
        Assert.Equal("unreachable", health);
        Assert.Contains("stopped", reason);
    }

    // An OAuth integration with no token at all provably cannot reach its backend, so its devices
    // are unreachable — with a reason a user can act on, not the raw wire status.
    [Fact]
    public void AwaitingAuthPlugin_WithoutReason_ExplainsTheAuthorizationGap()
    {
        var (health, reason) = DeviceHealthJoin.Effective(true, null, Plugin("awaiting_auth"));
        Assert.Equal("unreachable", health);
        Assert.Equal("integration awaiting authorization", reason);
    }

    // Unconfigured is NOT degrading: an integration nobody has set up yet shouldn't flip every
    // device it might one day own to unreachable.
    [Fact]
    public void UnconfiguredPlugin_DoesNotDegradeDevice()
    {
        Assert.Equal("online", DeviceHealthJoin.Effective(true, null, Plugin("unconfigured")).Health);
    }

    [Fact]
    public void UnhealthyDevice_WithHealthyPlugin_IsUnreachableWithDeviceReason()
    {
        var (health, reason) = DeviceHealthJoin.Effective(false, "TV not answering", Plugin("running"));
        Assert.Equal("unreachable", health);
        Assert.Equal("TV not answering", reason);
    }

    [Theory]
    [InlineData("starting")]
    [InlineData("degraded")]
    public void StartingOrDegradedPlugin_DoesNotDegradeDevice(string pluginStatus)
    {
        var (health, _) = DeviceHealthJoin.Effective(true, null, Plugin(pluginStatus, "warming up"));
        Assert.Equal("online", health);
    }

    [Fact]
    public void MissingPluginStatus_DeviceOwnHealthGoverns()
    {
        Assert.Equal("online", DeviceHealthJoin.Effective(true, null, null).Health);
        Assert.Equal("unreachable", DeviceHealthJoin.Effective(false, "gone", null).Health);
    }

    [Fact]
    public void MissingDeviceState_IsOnlineWhenPluginHealthy()
    {
        var (health, reason) = DeviceHealthJoin.Effective(null, null, Plugin("running"));
        Assert.Equal("online", health);
        Assert.Null(reason);
    }

    [Fact]
    public void OfflineDeviceWithoutReason_StillUnreachable()
    {
        var (health, reason) = DeviceHealthJoin.Effective(false, null, Plugin("running"));
        Assert.Equal("unreachable", health);
        Assert.NotNull(reason);
    }
}
