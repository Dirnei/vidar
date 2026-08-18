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
    public void Volume_and_mute_are_readable_state_not_fire_and_forget_actions()
    {
        // Both are backed by UPnP RenderingControl, so they carry real state and take a value -
        // unlike the volume_up/down step keys, which report nothing.
        var caps = SamsungCapabilities.Build(SamsungAppCatalog.Default);

        var volume = caps.Single(c => c.Key == "volume");
        Assert.Equal(UnitType.Percent, volume.Unit);
        Assert.True(volume.Commandable);
        Assert.Equal(0, volume.Min);
        Assert.Equal(100, volume.Max);

        var mute = caps.Single(c => c.Key == "mute");
        Assert.Equal(UnitType.OnOff, mute.Unit);
        Assert.True(mute.Commandable);

        // the step keys remain, as plain actions
        Assert.Equal(UnitType.Action, caps.Single(c => c.Key == "volume_up").Unit);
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

    [Fact]
    public void ArtMode_is_offered_on_a_frame()
    {
        var art = SamsungCapabilities.Build(SamsungAppCatalog.Default, frameTv: true)
            .Single(c => c.Key == "art_mode");
        Assert.Equal(UnitType.OnOff, art.Unit);
        Assert.True(art.Commandable);
    }

    [Fact]
    public void ArtMode_is_absent_on_a_non_frame()
    {
        // Only The Frame has an art mode; every other model would get a toggle that does nothing.
        var caps = SamsungCapabilities.Build(SamsungAppCatalog.Default, frameTv: false);
        Assert.DoesNotContain(caps, c => c.Key == "art_mode");
    }
}
