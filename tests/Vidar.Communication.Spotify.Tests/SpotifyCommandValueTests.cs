using System.Text.Json;
using Vidar.Core.Wire;
using Xunit;

namespace Vidar.Communication.Spotify.Tests;

// Commands arrive as typed wire values: a whole number is a number, whatever width it was boxed as.
public class SpotifyCommandValueTests
{
    public static TheoryData<object> Zero => new() { 0, 0L, 0d };

    [Theory]
    [MemberData(nameof(Zero))]
    public void VolumeZero_OfAnyWidth_IsSentAsZero(object boxed)
    {
        var request = SpotifyCommandBuilder.Build("volume", CapabilityValue.From(boxed), "speaker-1", isActive: true);

        Assert.Equal("0", request!.Query["volume_percent"]);
    }

    [Fact]
    public void VolumeZero_ReadFromTheWireJson_IsSentAsZero()
    {
        var value = JsonSerializer.Deserialize<CapabilityValue>("0")!;

        var request = SpotifyCommandBuilder.Build("volume", value, null, isActive: true);

        Assert.Equal("0", request!.Query["volume_percent"]);
    }

    [Fact]
    public void Playback_NumberOne_CountsAsPlay_AndTextIsNotAZone()
    {
        Assert.EndsWith("/play", SpotifyCommandBuilder.Build("playback", 1, null, isActive: true)!.Path);
        Assert.EndsWith("/pause", SpotifyCommandBuilder.Build("playback", 0, null, isActive: true)!.Path);
        // A zone is named by text; a number names nothing.
        Assert.Null(SpotifyCommandBuilder.Build("zone", 5, null, isActive: true));
        Assert.NotNull(SpotifyCommandBuilder.Build("zone", "speaker-2", null, isActive: true));
    }
}
