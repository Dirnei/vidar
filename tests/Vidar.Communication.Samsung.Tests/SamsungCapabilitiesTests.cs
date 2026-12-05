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

    [Fact]
    public void ArtPicture_is_offered_on_a_frame_only()
    {
        var picture = SamsungCapabilities.Build(SamsungAppCatalog.Default, frameTv: true)
            .Single(c => c.Key == "art_picture");
        Assert.Equal(ValueKind.String, picture.Kind);
        Assert.Equal(SamsungCapabilities.ArtPictureType, picture.Type);
        Assert.True(picture.Commandable);

        Assert.DoesNotContain(SamsungCapabilities.Build(SamsungAppCatalog.Default, frameTv: false),
            c => c.Key == "art_picture");
    }

    [Fact]
    public void Media_types_kinds_and_the_tv_class_are_declared()
    {
        var caps = SamsungCapabilities.Build(SamsungAppCatalog.Default, frameTv: true).ToDictionary(c => c.Key);

        // Same key as a power meter's `power`, different meaning.
        Assert.Equal(CapabilityTypes.MediaPower, caps["power"].Type);
        Assert.Equal(ValueKind.Boolean, caps["power"].Kind);
        Assert.Equal(CapabilityTypes.MediaVolume, caps["volume"].Type);
        Assert.Equal(CapabilityTypes.MediaMute, caps["mute"].Type);
        Assert.Equal(CapabilityTypes.MediaApp, caps["app_launch"].Type);
        Assert.Equal(ValueKind.Numeric, caps["app_launch"].Kind);
        Assert.Equal(SamsungCapabilities.ArtModeType, caps["art_mode"].Type);
        Assert.All(caps.Values.Where(c => c.Unit == UnitType.Action), c =>
        {
            Assert.Equal(CapabilityTypes.MediaKey, c.Type);
            Assert.Equal(ValueKind.Trigger, c.Kind);
        });
        Assert.All(caps.Values, c => Assert.StartsWith("media.", c.Type));
        Assert.Equal(DeviceClasses.Tv, SamsungCapabilities.DeviceClass);
    }

    // Keys SamsungTvCard.tsx passes to cmd(...) (directly, through press(...), stepVolume and the
    // keyboard map), listed literally. A key the card sends that is not a commandable capability
    // is rejected by command validation and breaks the card.
    private static readonly string[] CardCommandKeys =
    [
        "power", "art_mode", "art_picture", "app_launch", "app_launch_id", "mute", "volume", "volume_up", "volume_down",
        "nav_up", "nav_down", "nav_left", "nav_right", "nav_enter", "nav_back",
        "channel_up", "channel_down",
        "key_home", "key_menu", "key_guide", "source",
        "media_rewind", "media_play", "media_pause", "media_stop", "media_fast_forward",
    ];

    [Fact]
    public void Every_key_the_card_sends_is_a_commandable_capability()
    {
        var caps = SamsungCapabilities.Build(SamsungAppCatalog.Default, frameTv: true);

        foreach (var key in CardCommandKeys)
            Assert.True(Assert.Single(caps, c => c.Key == key).Commandable, $"{key} must be commandable");
    }

    [Fact]
    public void The_values_the_card_sends_pass_validation()
    {
        var caps = CapabilityUpgrade.UpgradeAll(SamsungCapabilities.Build(SamsungAppCatalog.Default, frameTv: true));

        Assert.True(CommandValidator.Check(caps, "power", true).Ok);
        Assert.True(CommandValidator.Check(caps, "art_mode", false).Ok);
        Assert.True(CommandValidator.Check(caps, "art_picture", "MY_F0010").Ok);
        Assert.True(CommandValidator.Check(caps, "mute", true).Ok);
        Assert.True(CommandValidator.Check(caps, "volume", 0d).Ok);
        Assert.True(CommandValidator.Check(caps, "volume", 100d).Ok);
        // The app grid sends the option's value.
        foreach (var option in caps.Single(c => c.Key == "app_launch").Options!)
            Assert.True(CommandValidator.Check(caps, "app_launch", option.Value).Ok);
        // The app grid sends the TV's own app id, whatever kind of id it is.
        Assert.True(CommandValidator.Check(caps, "app_launch_id", "3202302030097").Ok);
        Assert.False(CommandValidator.Check(caps, "app_launch_id", 5d).Ok);
        // Remote keys are triggers: the card sends `true`.
        foreach (var key in CardCommandKeys.Where(k => caps.Single(c => c.Key == k).ValueKind == ValueKind.Trigger))
            Assert.Equal(true, CommandValidator.Check(caps, key, true).Normalized);
    }
}
