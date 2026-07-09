using Vidar.Communication.Samsung;
using Vidar.Core.Capabilities;

namespace Vidar.Communication.Samsung.Tests;

public class SamsungCapabilitiesTests
{
    [Fact]
    public void Build_includes_power_and_named_commands()
    {
        var caps = SamsungCapabilities.Build(SamsungAppCatalog.Default);
        var keys = caps.Select(c => c.Key).ToHashSet();
        Assert.Contains("power", keys);
        Assert.Contains("volume_up", keys);
        Assert.Contains("mute", keys);
        Assert.Contains("source", keys);
        Assert.Contains("app_launch", keys);
        Assert.True(caps.Single(c => c.Key == "power").Commandable);
        Assert.Equal(UnitType.OnOff, caps.Single(c => c.Key == "power").Unit);
        Assert.All(caps.Where(c => c.Key.StartsWith("nav_")), c => Assert.Equal(UnitType.Action, c.Unit));
    }

    [Fact]
    public void AppLaunch_options_come_from_app_list()
    {
        var apps = new (string, string)[] { ("111", "Netflix"), ("222", "YouTube") };
        var launch = SamsungCapabilities.Build(apps).Single(c => c.Key == "app_launch");
        Assert.NotNull(launch.Options);
        Assert.Equal(2, launch.Options!.Count);
        Assert.Equal("Netflix", launch.Options[0].Label);
        Assert.Equal(0, launch.Options[0].Value);
        Assert.Equal("222", SamsungCapabilities.AppIds(apps)[1]);
    }

    [Fact]
    public void Build_with_no_apps_omits_app_launch()
    {
        var launch = SamsungCapabilities.Build(Array.Empty<(string, string)>()).FirstOrDefault(c => c.Key == "app_launch");
        Assert.Null(launch);
    }
}
