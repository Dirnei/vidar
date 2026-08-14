namespace Vidar.Communication.Samsung;

// Named capability -> Samsung remote key. Raw KEY_* strings live ONLY here and in the command
// builder; they are never a capability and never surfaced to the UI (same rule as Bambu's gcode).
public static class SamsungKeyMap
{
    private static readonly Dictionary<string, string> Map = new()
    {
        ["volume_up"] = "KEY_VOLUP",
        ["volume_down"] = "KEY_VOLDOWN",
        // No "mute" here: it is a stateful UPnP SetMute capability, not a KEY_MUTE toggle, so the
        // command builder intercepts it before this lookup. Two paths for one control invites drift.
        ["channel_up"] = "KEY_CHUP",
        ["channel_down"] = "KEY_CHDOWN",
        ["media_play"] = "KEY_PLAY",
        ["media_pause"] = "KEY_PAUSE",
        ["media_stop"] = "KEY_STOP",
        ["media_rewind"] = "KEY_REWIND",
        ["media_fast_forward"] = "KEY_FF",
        ["nav_up"] = "KEY_UP",
        ["nav_down"] = "KEY_DOWN",
        ["nav_left"] = "KEY_LEFT",
        ["nav_right"] = "KEY_RIGHT",
        ["nav_enter"] = "KEY_ENTER",
        ["nav_back"] = "KEY_RETURN",
        ["key_home"] = "KEY_HOME",
        ["key_menu"] = "KEY_MENU",
        ["key_guide"] = "KEY_GUIDE",
        ["source"] = "KEY_SOURCE",
    };

    public static string? KeyFor(string capabilityKey) => Map.GetValueOrDefault(capabilityKey);

    // The ordered keys that map to a plain remote-key Click (used to build the command capability set).
    public static IEnumerable<string> CommandKeys => Map.Keys;
}
