using Vidar.Core.Capabilities;

namespace Vidar.Communication.Samsung;

// The Samsung remote-control socket is a virtual remote: it takes key presses and reports nothing.
// Readable state therefore comes from elsewhere - power from REST /api/v2/, art mode from the
// art-app channel, volume/mute from UPnP RenderingControl. Everything else is command-only.
// The set is fixed (independent of the payload); app_launch is the one dynamic capability, its
// dropdown Options built from the TV's installed-app list (or the curated fallback).
public static class SamsungCapabilities
{
    public static List<CapabilityDescriptor> Build(IReadOnlyList<(string AppId, string Name)> apps)
    {
        var caps = new List<CapabilityDescriptor>
        {
            new() { Key = "power", Label = "Power", Unit = UnitType.OnOff, Commandable = true },
            // Readable + settable via UPnP RenderingControl (see SamsungUpnp); the remote keys can
            // only step, and report nothing back. The step keys stay for convenience.
            new() { Key = "volume", Label = "Volume", Unit = UnitType.Percent, Commandable = true, Min = 0, Max = 100 },
            new() { Key = "mute", Label = "Mute", Unit = UnitType.OnOff, Commandable = true },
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

        if (apps.Count > 0)
        {
            caps.Add(new CapabilityDescriptor
            {
                Key = "app_launch",
                Label = "Launch App",
                Unit = UnitType.Number,
                Commandable = true,
                Options = apps.Select((a, i) => new CapabilityOption(i, a.Name)).ToList(),
            });
        }

        return caps;
    }

    // The ordered app ids matching the app_launch Options indices, handed to the command builder.
    public static IReadOnlyList<string> AppIds(IReadOnlyList<(string AppId, string Name)> apps) =>
        apps.Select(a => a.AppId).ToList();

    private static CapabilityDescriptor Cmd(string key, string label) =>
        new() { Key = key, Label = label, Unit = UnitType.Action, Commandable = true };
}
