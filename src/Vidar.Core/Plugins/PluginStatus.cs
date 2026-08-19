namespace Vidar.Core.Plugins;

/// <summary>
/// Closed set of semantic plugin health states. The wire field on
/// <see cref="Messages.ApplicationStatusUpdate"/> stays a string for
/// mid-rollout compatibility; parse it with <see cref="PluginStatuses.TryParse"/>.
/// </summary>
public enum PluginStatus
{
    Starting,
    Running,
    Degraded,
    Error,
    Stopped,
}

public static class PluginStatuses
{
    /// <summary>
    /// Parses a wire status string. Unknown or missing values yield <see cref="PluginStatus.Running"/>
    /// and a false return so the caller can log a warning — an old worker announcing an
    /// unrecognized status must never crash the host.
    /// </summary>
    public static bool TryParse(string? value, out PluginStatus status)
    {
        switch (value?.ToLowerInvariant())
        {
            case "starting": status = PluginStatus.Starting; return true;
            case "running": status = PluginStatus.Running; return true;
            case "degraded": status = PluginStatus.Degraded; return true;
            case "error": status = PluginStatus.Error; return true;
            case "stopped": status = PluginStatus.Stopped; return true;
            default: status = PluginStatus.Running; return false;
        }
    }

    public static string ToWire(this PluginStatus status) => status switch
    {
        PluginStatus.Starting => "starting",
        PluginStatus.Degraded => "degraded",
        PluginStatus.Error => "error",
        PluginStatus.Stopped => "stopped",
        _ => "running",
    };
}
