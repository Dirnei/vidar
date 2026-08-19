namespace Vidar.Communication.Samsung;

/// <summary>
/// Pure edge-trigger logic for per-device health reporting. The device actor tracks a single
/// nullable <c>_reachable</c> and only tells the twin shard proxy on a transition, so a flapping
/// poll doesn't spam <c>DeviceUnhealthy</c>/<c>DeviceHealthy</c> once per tick. Kept pure and unit
/// tested the same way as the other Samsung protocol helpers; the actor wiring itself is exercised
/// at E2E.
/// </summary>
public static class SamsungHealth
{
    /// <summary>Returns the new reachability to report (and latch) when it differs from the
    /// previous one, or null when nothing changed and the caller should stay quiet. A null
    /// previous value means "not observed yet", so the first observation — reachable OR not —
    /// always reports: a TV that is off the network at worker start must not read as online.</summary>
    public static bool? ReportOn(bool? previouslyReachable, bool reachable) =>
        previouslyReachable == reachable ? null : reachable;

    /// <summary>Default reason used when a poll or probe fails without a more specific cause.</summary>
    public static string UnreachableReason(string name, string host) =>
        $"Samsung TV {name} unreachable at {host}:8001 (state poll failed)";
}
