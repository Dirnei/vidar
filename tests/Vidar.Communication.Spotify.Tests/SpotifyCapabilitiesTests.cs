using Vidar.Communication.Spotify;
using Vidar.Core.Capabilities;
using Xunit;
using Vidar.Core.Wire;

namespace Vidar.Communication.Spotify.Tests;

public class SpotifyCapabilitiesTests
{
    [Fact]
    public void Build_HasExpectedKeys_NoZone()
    {
        var keys = SpotifyCapabilities.Build().Select(c => c.Key).ToHashSet();
        Assert.Contains("playback", keys);
        Assert.Contains("track", keys);
        Assert.Contains("volume", keys);
        Assert.Contains("now_playing", keys);
        Assert.Contains("active", keys);
        Assert.DoesNotContain("zone", keys);
    }

    [Fact]
    public void Active_IsReadOnly()
    {
        var active = SpotifyCapabilities.Build().Single(c => c.Key == "active");
        Assert.False(active.Commandable);
    }

    [Fact]
    public void Volume_IsPercent_0To100_Commandable()
    {
        var volume = SpotifyCapabilities.Build().Single(c => c.Key == "volume");
        Assert.Equal(UnitType.Percent, volume.Unit);
        Assert.Equal(0, volume.Min);
        Assert.Equal(100, volume.Max);
        Assert.True(volume.Commandable);
    }

    [Fact]
    public void Track_IsAction_Commandable()
    {
        var track = SpotifyCapabilities.Build().Single(c => c.Key == "track");
        Assert.Equal(UnitType.Action, track.Unit);
        Assert.True(track.Commandable);
    }

    [Fact]
    public void Track_IsAnEnumOfNextAndPrevious()
    {
        foreach (var caps in new[] { SpotifyCapabilities.Build(), SpotifyCapabilities.BuildPlayer() })
        {
            var track = caps.Single(c => c.Key == "track");
            Assert.Equal(ValueKind.Enum, track.Kind);
            Assert.Equal(new[] { "next", "previous" }, track.Values);
            Assert.IsType<List<string>>(track.Values);
        }
    }

    [Fact]
    public void MediaTypes_AndClass_AreDeclared()
    {
        var player = SpotifyCapabilities.BuildPlayer().ToDictionary(c => c.Key);
        Assert.Equal(CapabilityTypes.MediaPlayback, player["playback"].Type);
        Assert.Equal(CapabilityTypes.MediaTrack, player["track"].Type);
        Assert.Equal(CapabilityTypes.MediaVolume, player["volume"].Type);
        Assert.Equal(CapabilityTypes.MediaNowPlaying, player["now_playing"].Type);
        Assert.Equal(CapabilityTypes.MediaSource, player["zone"].Type);
        // Zones are dynamic: free text, not an enum.
        Assert.Null(player["zone"].Values);
        Assert.Equal(ValueKind.String, CapabilityUpgrade.Upgrade(player["zone"]).Kind);
        Assert.Equal(ValueKind.Trigger, player["refresh"].Kind);

        var speaker = SpotifyCapabilities.Build().ToDictionary(c => c.Key);
        Assert.Equal(CapabilityTypes.MediaPlayback, speaker["playback"].Type);
        Assert.Equal(DeviceClasses.MediaPlayer, SpotifyCapabilities.DeviceClass);
        Assert.Equal(DeviceClasses.MediaPlayer, DeviceClassInference.Infer(speaker.Values));
    }

    // Keys SpotifyPlayerCard.tsx passes to cmd(...), listed literally:
    //   cmd('refresh', true)            - the 10 s live tick and the refresh button
    //   cmd('track', 'previous' | 'next')
    //   cmd('playback', bool)
    //   cmd('volume', number)
    //   cmd('zone', deviceId)           - central player only (the zone picker)
    // A key the card sends that is not a commandable capability is rejected by command
    // validation and breaks the card.
    private static readonly string[] SpeakerCardCommandKeys = ["refresh", "track", "playback", "volume"];
    private static readonly string[] PlayerCardCommandKeys = ["refresh", "track", "playback", "volume", "zone"];

    [Fact]
    public void EveryKeyTheCardSends_IsACommandableCapability_OnASpeaker()
    {
        var caps = SpotifyCapabilities.Build();
        foreach (var key in SpeakerCardCommandKeys)
            Assert.True(Assert.Single(caps, c => c.Key == key).Commandable, $"{key} must be commandable");
    }

    [Fact]
    public void EveryKeyTheCardSends_IsACommandableCapability_OnTheCentralPlayer()
    {
        var caps = SpotifyCapabilities.BuildPlayer();
        foreach (var key in PlayerCardCommandKeys)
            Assert.True(Assert.Single(caps, c => c.Key == key).Commandable, $"{key} must be commandable");
    }

    [Fact]
    public void TheValuesTheCardSends_PassValidation_AndReachTheBuilderIntact()
    {
        var caps = CapabilityUpgrade.UpgradeAll(SpotifyCapabilities.BuildPlayer());

        // `track` must arrive as the text, not as a trigger's `true`.
        Assert.Equal("next", CommandValidator.Check(caps, "track", "next").Normalized);
        Assert.Equal("previous", CommandValidator.Check(caps, "track", "previous").Normalized);
        Assert.Equal(CommandValidator.NotAnOption, CommandValidator.Check(caps, "track", "sideways").Code);
        Assert.NotNull(SpotifyCommandBuilder.Build("track",
            CapabilityValue.From(CommandValidator.Check(caps, "track", "next").Normalized), null, isActive: true));

        Assert.True(CommandValidator.Check(caps, "refresh", true).Ok);
        Assert.True(CommandValidator.Check(caps, "playback", false).Ok);
        Assert.True(CommandValidator.Check(caps, "volume", 35d).Ok);
        Assert.Equal(CommandValidator.OutOfRange, CommandValidator.Check(caps, "volume", 101d).Code);
        Assert.True(CommandValidator.Check(caps, "zone", "some-device-id").Ok);
    }

    [Fact]
    public void NowPlaying_IsReadOnly()
    {
        var nowPlaying = SpotifyCapabilities.Build().Single(c => c.Key == "now_playing");
        Assert.False(nowPlaying.Commandable);
    }
}
