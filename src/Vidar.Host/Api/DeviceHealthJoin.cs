using Vidar.Core.Messages;
using Vidar.Host.Actors;

namespace Vidar.Host.Api;

/// <summary>
/// Effective device health = worst of (device's own health, owning plugin's health),
/// computed at read time so a plugin flap never needs per-device writes.
/// </summary>
public static class DeviceHealthJoin
{
    public const string Online = "online";
    public const string Unreachable = "unreachable";

    // Announced by OAuth integrations that hold no token at all. Not in the PluginStatus closed
    // set (that stays as specified), but it provably means the backend is unreachable.
    private const string AwaitingAuth = "awaiting_auth";

    public static (string Health, string? Reason) Effective(
        bool? deviceOnline, string? deviceReason, ApplicationStatusUpdate? pluginStatus)
    {
        // A plugin that is broken, silent, stopped, or unauthorized makes all of its devices unreachable.
        if (pluginStatus is not null && IsUnhealthy(pluginStatus.Status))
            return (Unreachable, pluginStatus.ErrorMessage ?? FallbackReason(pluginStatus.Status));

        if (deviceOnline == false)
            return (Unreachable, deviceReason ?? "offline");

        return (Online, null);
    }

    private static bool IsUnhealthy(string status) =>
        status is "error" or "stopped" or AwaitingAuth or ApplicationStatusActor.UnreachableStatus;

    private static string FallbackReason(string status) =>
        status == AwaitingAuth ? "integration awaiting authorization" : $"integration {status}";
}
