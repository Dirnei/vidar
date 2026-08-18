using System.Globalization;

namespace Vidar.Communication.Samsung;

public enum SamsungFrameKind { RemoteKey, AppLaunch, WakeOnLan, SetVolume, SetMute, SetArtMode }

/// <summary>A resolved outbound action: a WebSocket text frame (<see cref="Json"/>), a Wake-on-LAN
/// request, an app launch carrying its <see cref="AppId"/> (sent over REST), a UPnP volume/mute
/// set carrying <see cref="Number"/>, or an art-mode set (also <see cref="Number"/>, 1/0) bound for
/// the Frame's art-app channel. The device actor dispatches on <see cref="Kind"/>.</summary>
public sealed record SamsungFrame(SamsungFrameKind Kind, string Json, string? AppId = null, int Number = 0);

/// <summary>
/// Translates a fixed, named capability into the TV's WebSocket frame. Raw KEY_* codes are an
/// implementation detail here only — never a capability, never surfaced to the UI.
/// </summary>
public static class SamsungCommandBuilder
{
    /// <param name="tvAwake">Whether the TV is reachable over the remote socket right now. "Off" no
    /// longer implies "unreachable": a Frame in Art Mode reports off (see <see cref="SamsungArtMode"/>)
    /// while being fully awake, and Wake-on-LAN does nothing to a TV that is already up.</param>
    public static SamsungFrame? Build(string capabilityKey, object value, IReadOnlyList<string> appIds,
        bool tvAwake = false)
    {
        if (capabilityKey == "power")
        {
            var on = value is bool b ? b : Convert.ToDouble(value, CultureInfo.InvariantCulture) != 0;
            // Power-off always sends KEY_POWER over the live socket. Power-on depends on where the
            // TV actually is: KEY_POWER to come back from Art Mode, Wake-on-LAN from real standby
            // (where the socket is gone and only a magic packet can reach it).
            return on && !tvAwake
                ? new SamsungFrame(SamsungFrameKind.WakeOnLan, "")
                : new SamsungFrame(SamsungFrameKind.RemoteKey, RemoteKey("KEY_POWER"));
        }

        // Volume and mute go over UPnP RenderingControl, which is the only way to set an absolute
        // value (and the only way to read one back). Intercepted before the KEY_* lookup.
        if (capabilityKey == "volume")
        {
            var level = (int)Math.Round(Convert.ToDouble(value, CultureInfo.InvariantCulture));
            return new SamsungFrame(SamsungFrameKind.SetVolume, "", Number: Math.Clamp(level, 0, 100));
        }

        if (capabilityKey == "mute")
        {
            var muted = value is bool m ? m : Convert.ToDouble(value, CultureInfo.InvariantCulture) != 0;
            return new SamsungFrame(SamsungFrameKind.SetMute, "", Number: muted ? 1 : 0);
        }

        // Art mode belongs to the art-app channel, not the remote socket. Intercepted here for the
        // same reason as volume/mute: the KEY_* lookup below has no code that could express it.
        if (capabilityKey == "art_mode")
        {
            var on = value is bool a ? a : Convert.ToDouble(value, CultureInfo.InvariantCulture) != 0;
            return new SamsungFrame(SamsungFrameKind.SetArtMode, "", Number: on ? 1 : 0);
        }

        if (capabilityKey == "app_launch")
        {
            var idx = (int)Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (idx < 0 || idx >= appIds.Count) return null;
            // Launching is a REST POST to /api/v2/applications/<id>; the ed.apps.launch WebSocket
            // event is silently ignored on 2022+ Tizen (confirmed on a 2023 Frame, which accepted
            // the frame and did nothing). Carry the id and let the actor do the HTTP call.
            return new SamsungFrame(SamsungFrameKind.AppLaunch, "", appIds[idx]);
        }

        var key = SamsungKeyMap.KeyFor(capabilityKey);
        return key is null ? null : new SamsungFrame(SamsungFrameKind.RemoteKey, RemoteKey(key));
    }

    private static string RemoteKey(string key) =>
        $"{{\"method\":\"ms.remote.control\",\"params\":{{\"Cmd\":\"Click\",\"DataOfCmd\":\"{key}\",\"Option\":\"false\",\"TypeOfRemote\":\"SendRemoteKey\"}}}}";
}
