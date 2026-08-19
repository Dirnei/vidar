namespace Vidar.Communication.Samsung.Tests;

public class SamsungHealthTests
{
    // ── Edge-triggered transition decision ─────────────────────────────────

    [Fact]
    public void ReportOn_stays_quiet_when_still_unreachable()
    {
        Assert.Null(SamsungHealth.ReportOn(previouslyReachable: false, reachable: false));
    }

    // Startup: reachability is unknown, so the FIRST observation always reports - otherwise a TV
    // that is off the network when the worker starts is never reported unhealthy at all.
    [Fact]
    public void ReportOn_reports_the_first_observation_when_it_is_unreachable()
    {
        Assert.False(SamsungHealth.ReportOn(previouslyReachable: null, reachable: false));
    }

    [Fact]
    public void ReportOn_reports_the_first_observation_when_it_is_reachable()
    {
        Assert.True(SamsungHealth.ReportOn(previouslyReachable: null, reachable: true));
    }

    [Fact]
    public void ReportOn_stays_quiet_when_still_reachable()
    {
        Assert.Null(SamsungHealth.ReportOn(previouslyReachable: true, reachable: true));
    }

    [Fact]
    public void ReportOn_reports_recovery_on_the_unreachable_to_reachable_edge()
    {
        Assert.True(SamsungHealth.ReportOn(previouslyReachable: false, reachable: true));
    }

    [Fact]
    public void ReportOn_reports_failure_on_the_reachable_to_unreachable_edge()
    {
        Assert.False(SamsungHealth.ReportOn(previouslyReachable: true, reachable: false));
    }

    // ── Reason text ─────────────────────────────────────────────────────────

    [Fact]
    public void UnreachableReason_names_the_tv_and_host()
    {
        var reason = SamsungHealth.UnreachableReason("Living Room TV", "192.0.2.10");
        Assert.Contains("Living Room TV", reason);
        Assert.Contains("192.0.2.10", reason);
    }
}
