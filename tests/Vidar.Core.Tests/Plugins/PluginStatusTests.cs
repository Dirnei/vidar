using Vidar.Core.Plugins;

namespace Vidar.Core.Tests.Plugins;

public sealed class PluginStatusTests
{
    [Theory]
    [InlineData("starting", PluginStatus.Starting)]
    [InlineData("running", PluginStatus.Running)]
    [InlineData("degraded", PluginStatus.Degraded)]
    [InlineData("error", PluginStatus.Error)]
    [InlineData("stopped", PluginStatus.Stopped)]
    public void TryParse_KnownValues_Parse(string wire, PluginStatus expected)
    {
        Assert.True(PluginStatuses.TryParse(wire, out var status));
        Assert.Equal(expected, status);
    }

    [Fact]
    public void TryParse_IsCaseInsensitive()
    {
        Assert.True(PluginStatuses.TryParse("Running", out var status));
        Assert.Equal(PluginStatus.Running, status);
    }

    [Theory]
    [InlineData("bogus")]
    [InlineData("")]
    [InlineData(null)]
    public void TryParse_UnknownValues_FailAndDefaultToRunning(string? wire)
    {
        Assert.False(PluginStatuses.TryParse(wire, out var status));
        Assert.Equal(PluginStatus.Running, status);
    }

    [Theory]
    [InlineData(PluginStatus.Starting, "starting")]
    [InlineData(PluginStatus.Running, "running")]
    [InlineData(PluginStatus.Degraded, "degraded")]
    [InlineData(PluginStatus.Error, "error")]
    [InlineData(PluginStatus.Stopped, "stopped")]
    public void ToWire_RoundTrips(PluginStatus status, string wire)
    {
        Assert.Equal(wire, status.ToWire());
        Assert.True(PluginStatuses.TryParse(status.ToWire(), out var parsed));
        Assert.Equal(status, parsed);
    }
}
