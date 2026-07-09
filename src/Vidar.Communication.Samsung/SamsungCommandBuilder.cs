using System.Globalization;

namespace Vidar.Communication.Samsung;

public enum SamsungFrameKind { RemoteKey, AppLaunch, WakeOnLan }

/// <summary>A resolved outbound action: either a WebSocket text frame (<see cref="Json"/>) or a
/// Wake-on-LAN request (empty <see cref="Json"/>). The device actor dispatches on <see cref="Kind"/>.</summary>
public sealed record SamsungFrame(SamsungFrameKind Kind, string Json);

/// <summary>
/// Translates a fixed, named capability into the TV's WebSocket frame. Raw KEY_* codes are an
/// implementation detail here only — never a capability, never surfaced to the UI.
/// </summary>
public static class SamsungCommandBuilder
{
    public static SamsungFrame? Build(string capabilityKey, object value, IReadOnlyList<string> appIds)
    {
        if (capabilityKey == "power")
        {
            var on = value is bool b ? b : Convert.ToDouble(value, CultureInfo.InvariantCulture) != 0;
            // The TV cannot be woken over the socket once in standby, so power-on uses Wake-on-LAN;
            // power-off sends KEY_POWER over the live socket.
            return on
                ? new SamsungFrame(SamsungFrameKind.WakeOnLan, "")
                : new SamsungFrame(SamsungFrameKind.RemoteKey, RemoteKey("KEY_POWER"));
        }

        if (capabilityKey == "app_launch")
        {
            var idx = (int)Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (idx < 0 || idx >= appIds.Count) return null;
            return new SamsungFrame(SamsungFrameKind.AppLaunch, AppLaunch(appIds[idx]));
        }

        var key = SamsungKeyMap.KeyFor(capabilityKey);
        return key is null ? null : new SamsungFrame(SamsungFrameKind.RemoteKey, RemoteKey(key));
    }

    private static string RemoteKey(string key) =>
        $"{{\"method\":\"ms.remote.control\",\"params\":{{\"Cmd\":\"Click\",\"DataOfCmd\":\"{key}\",\"Option\":\"false\",\"TypeOfRemote\":\"SendRemoteKey\"}}}}";

    private static string AppLaunch(string appId) =>
        $"{{\"method\":\"ms.channel.emit\",\"params\":{{\"event\":\"ed.apps.launch\",\"to\":\"host\",\"data\":{{\"action_type\":\"DEEP_LINK\",\"appId\":\"{appId}\"}}}}}}";
}
