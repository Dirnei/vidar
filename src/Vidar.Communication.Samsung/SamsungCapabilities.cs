using Vidar.Core.Capabilities;

namespace Vidar.Communication.Samsung;

// The Samsung remote-control socket is a virtual remote: it takes key presses and reports nothing.
// Readable state therefore comes from elsewhere - power from REST /api/v2/, art mode from the
// art-app channel, volume/mute from UPnP RenderingControl. Everything else is command-only.
// The set is otherwise fixed: app_launch's Options are the built-in and extra apps the TV has
// (the TV's full list is a device resource, launched through app_launch_id), and art_mode exists
// only on a Frame.
public static class SamsungCapabilities
{
    public const string DeviceClass = DeviceClasses.Tv;

    // Art mode is specific to The Frame; an open (not well-known) media type.
    public const string ArtModeType = "media.art_mode";

    // The picture a Frame shows: state is the picture's id on the TV, a command with an id shows
    // that picture. The pictures themselves are device resources (SamsungArtLibraryActor).
    public const string ArtPictureType = "media.art_picture";

    // Launch by the TV's own app id (text). The TV's installed-app list has no stable numbers, so
    // it cannot be options of app_launch; the list itself is a device resource (SamsungAppLibraryActor).
    public const string AppLaunchIdCapability = "app_launch_id";
    public const string AppIdType = "media.app_id";

    /// <param name="frameTv">Only The Frame has an art mode; on any other model the toggle would
    /// be dead, so it is left out entirely rather than shipped inert.</param>
    public static List<CapabilityDescriptor> Build(IReadOnlyList<(string AppId, string Name)> apps,
        bool frameTv = false) =>
        Build(apps.Select((a, i) => (i, a.Name)).ToList(), frameTv);

    /// <param name="apps">The apps to offer, each with its stable option value (see
    /// SamsungAppCatalog): values need not be contiguous, a TV only lists what it has.</param>
    public static List<CapabilityDescriptor> Build(IReadOnlyList<(int Index, string Name)> apps, bool frameTv)
    {
        var caps = new List<CapabilityDescriptor>
        {
            // `power` here is the TV's on/off, not watts: media.power tells it apart from a meter.
            new() { Key = "power", Label = "Power", Unit = UnitType.OnOff, Commandable = true, Type = CapabilityTypes.MediaPower, Kind = ValueKind.Boolean },
            // Readable + settable via UPnP RenderingControl (see SamsungUpnp); the remote keys can
            // only step, and report nothing back. The step keys stay for convenience.
            new() { Key = "volume", Label = "Volume", Unit = UnitType.Percent, Commandable = true, Min = 0, Max = 100, Type = CapabilityTypes.MediaVolume, Kind = ValueKind.Numeric },
            new() { Key = "mute", Label = "Mute", Unit = UnitType.OnOff, Commandable = true, Type = CapabilityTypes.MediaMute, Kind = ValueKind.Boolean },
            Cmd("volume_up", "Volume Up"),
            Cmd("volume_down", "Volume Down"),
            Cmd("channel_up", "Channel Up"),
            Cmd("channel_down", "Channel Down"),
            Cmd("media_play", "Play"),
            Cmd("media_pause", "Pause"),
            Cmd("media_stop", "Stop"),
            Cmd("media_rewind", "Rewind"),
            Cmd("media_fast_forward", "Fast Forward"),
            Cmd("nav_up", "Up"),
            Cmd("nav_down", "Down"),
            Cmd("nav_left", "Left"),
            Cmd("nav_right", "Right"),
            Cmd("nav_enter", "Enter"),
            Cmd("nav_back", "Back"),
            Cmd("key_home", "Home"),
            Cmd("key_menu", "Menu"),
            Cmd("key_guide", "Guide"),
            Cmd("source", "Source"),
        };

        // Art mode reads as powered-off (SamsungArtMode.ResolvePower), so this is not a duplicate
        // of power: it is the difference between a dark panel and one showing a picture.
        if (frameTv)
        {
            caps.Add(new CapabilityDescriptor
            {
                Key = "art_mode", Label = "Art Mode", Unit = UnitType.OnOff, Commandable = true,
                Type = ArtModeType, Kind = ValueKind.Boolean,
            });
            caps.Add(new CapabilityDescriptor
            {
                Key = SamsungArtLibraryActor.PictureCapability, Label = "Art Picture", Unit = UnitType.Text,
                Commandable = true, Type = ArtPictureType, Kind = ValueKind.String,
            });
        }

        if (apps.Count > 0)
        {
            caps.Add(new CapabilityDescriptor
            {
                Key = "app_launch",
                Label = "Launch App",
                Unit = UnitType.Number,
                Commandable = true,
                Type = CapabilityTypes.MediaApp,
                Kind = ValueKind.Numeric,
                Options = apps.Select(a => new CapabilityOption(a.Index, a.Name)).ToList(),
            });
        }

        caps.Add(new CapabilityDescriptor
        {
            Key = AppLaunchIdCapability, Label = "Launch App by Id", Unit = UnitType.Text,
            Commandable = true, Type = AppIdType, Kind = ValueKind.String,
        });

        return caps;
    }

    // The ordered app ids matching the app_launch Options indices, handed to the command builder.
    public static IReadOnlyList<string> AppIds(IReadOnlyList<(string AppId, string Name)> apps) =>
        apps.Select(a => a.AppId).ToList();

    // A remote key: a momentary trigger with no state.
    private static CapabilityDescriptor Cmd(string key, string label) =>
        new()
        {
            Key = key, Label = label, Unit = UnitType.Action, Commandable = true,
            Type = CapabilityTypes.MediaKey, Kind = ValueKind.Trigger,
        };
}
