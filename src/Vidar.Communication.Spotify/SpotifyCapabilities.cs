using Vidar.Core.Capabilities;

namespace Vidar.Communication.Spotify;

public static class SpotifyCapabilities
{
    public const string DeviceClass = DeviceClasses.MediaPlayer;

    // `track` skips to the next / previous track: the command VALUE says which, so it is an enum,
    // not a value-less trigger (the Action unit is kept for older clients that read the unit).
    private static CapabilityDescriptor Track() => new()
    {
        Key = "track", Label = "Track", Unit = UnitType.Action, Commandable = true,
        Type = CapabilityTypes.MediaTrack, Kind = ValueKind.Enum,
        Values = new List<string> { "next", "previous" },
    };

    // On-demand fetch of the current playback state. The worker never polls in the background, so
    // the player card sends this while it is open (and from its refresh button).
    private static CapabilityDescriptor Refresh() => new()
    {
        Key = "refresh", Label = "Refresh", Unit = UnitType.Action, Commandable = true,
        Type = "media.refresh", Kind = ValueKind.Trigger,
    };

    // Per-speaker device: controls THIS Connect device; `active` says whether it is the current
    // playback target ("Play here" when not).
    public static List<CapabilityDescriptor> Build() =>
    [
        new() { Key = "playback",    Label = "Playback",    Unit = UnitType.OnOff,   Commandable = true, Type = CapabilityTypes.MediaPlayback },
        Track(),
        new() { Key = "volume",      Label = "Volume",      Unit = UnitType.Percent, Commandable = true, Min = 0, Max = 100, Type = CapabilityTypes.MediaVolume },
        new() { Key = "now_playing", Label = "Now Playing", Unit = UnitType.Text,    Commandable = false, Type = CapabilityTypes.MediaNowPlaying },
        new() { Key = "active",      Label = "Active",      Unit = UnitType.OnOff,   Commandable = false },
        Refresh(),
    ];

    // Central "Spotify Player" device: controls whatever is currently playing and picks the target
    // device via `zone` (transfer the stream). Populated with the full device list for the dropdown.
    public static List<CapabilityDescriptor> BuildPlayer() =>
    [
        new() { Key = "playback",    Label = "Playback",    Unit = UnitType.OnOff,   Commandable = true, Type = CapabilityTypes.MediaPlayback },
        Track(),
        new() { Key = "volume",      Label = "Volume",      Unit = UnitType.Percent, Commandable = true, Min = 0, Max = 100, Type = CapabilityTypes.MediaVolume },
        new() { Key = "now_playing", Label = "Now Playing", Unit = UnitType.Text,    Commandable = false, Type = CapabilityTypes.MediaNowPlaying },
        // The target Connect device. Zones come and go, so this stays free text, not an enum.
        new() { Key = "zone",        Label = "Zone",        Unit = UnitType.Text,    Commandable = true, Type = CapabilityTypes.MediaSource },
        Refresh(),
    ];
}
