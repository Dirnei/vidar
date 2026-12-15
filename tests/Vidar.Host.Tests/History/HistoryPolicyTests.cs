using Vidar.Core.Capabilities;
using Vidar.Host.History;

namespace Vidar.Host.Tests.History;

/// <summary>
/// The scenarios of the state-history spec that decide whether a value is recorded: changed,
/// tolerance, minimum interval and excluded.
/// </summary>
public sealed class HistoryPolicyTests
{
    private static readonly DateTime Noon = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static CapabilityDescriptor Cap(CapabilityHistory? history = null) =>
        new() { Key = "k", Label = "K", History = history };

    private static Dictionary<string, object> Light(bool on, double brightness) =>
        new() { ["on"] = on, ["brightness"] = brightness };

    // --- A value is recorded only when it changed -------------------------------------------

    [Fact]
    public void FirstValueEver_IsRecorded()
    {
        Assert.Equal(HistoryDecision.Record, new HistoryPolicy().Decide("k", Cap(), 21.5, Noon));
    }

    [Fact]
    public void UnchangedValue_IsNotRecorded()
    {
        var policy = new HistoryPolicy();
        policy.Decide("k", Cap(), 21.5, Noon);

        Assert.Equal(HistoryDecision.Skip, policy.Decide("k", Cap(), 21.5, Noon.AddSeconds(1)));
    }

    [Fact]
    public void ChangedValue_IsRecorded()
    {
        var policy = new HistoryPolicy();
        policy.Decide("k", Cap(), 21.5, Noon);

        Assert.Equal(HistoryDecision.Record, policy.Decide("k", Cap(), 21.6, Noon.AddSeconds(1)));
    }

    [Fact]
    public void CompositeValue_WithOneChangedField_IsRecorded_AndUnchangedIsNot()
    {
        var policy = new HistoryPolicy();
        policy.Decide("k", Cap(), Light(true, 60), Noon);

        Assert.Equal(HistoryDecision.Skip, policy.Decide("k", Cap(), Light(true, 60), Noon.AddSeconds(1)));
        Assert.Equal(HistoryDecision.Record, policy.Decide("k", Cap(), Light(true, 40), Noon.AddSeconds(2)));
    }

    [Fact]
    public void SeededValue_IsTheBaseline_SameIsSkippedAndDifferentRecorded()
    {
        var policy = new HistoryPolicy();
        policy.Seed("same", 21.5);
        policy.Seed("other", 21.5);

        Assert.Equal(HistoryDecision.Skip, policy.Decide("same", Cap(), 21.5, Noon));
        Assert.Equal(HistoryDecision.Record, policy.Decide("other", Cap(), 21.6, Noon));
    }

    [Fact]
    public void SeededValue_OfAnotherNumericType_StillCountsAsTheSameNumber()
    {
        // MongoDB hands back the integer type a capability is stored with.
        var policy = new HistoryPolicy();
        policy.Seed("k", 30L);

        Assert.Equal(HistoryDecision.Skip, policy.Decide("k", Cap(), 30.0, Noon));
    }

    [Fact]
    public void KeyTheDeviceDoesNotDeclare_GetsTheDefaultRule()
    {
        var policy = new HistoryPolicy();

        Assert.Equal(HistoryDecision.Record, policy.Decide("undeclared", null, "a", Noon));
        Assert.Equal(HistoryDecision.Skip, policy.Decide("undeclared", null, "a", Noon.AddSeconds(1)));
        Assert.Equal(HistoryDecision.Record, policy.Decide("undeclared", null, "b", Noon.AddSeconds(2)));
    }

    [Fact]
    public void Capabilities_AreTrackedSeparately()
    {
        var policy = new HistoryPolicy();
        policy.Decide("a", Cap(), 1.0, Noon);

        Assert.Equal(HistoryDecision.Record, policy.Decide("b", Cap(), 1.0, Noon));
    }

    // --- Tolerance --------------------------------------------------------------------------

    [Fact]
    public void Tolerance_MovementBelowIt_IsNotRecorded()
    {
        var cap = Cap(new CapabilityHistory { Tolerance = 0.5 });
        var policy = new HistoryPolicy();
        policy.Decide("k", cap, 20.0, Noon);

        Assert.Equal(HistoryDecision.Skip, policy.Decide("k", cap, 20.3, Noon.AddSeconds(1)));
    }

    [Fact]
    public void Tolerance_SlowDriftAddsUp_AgainstTheLastRecordedValue()
    {
        var cap = Cap(new CapabilityHistory { Tolerance = 0.5 });
        var policy = new HistoryPolicy();
        policy.Decide("k", cap, 20.0, Noon);

        Assert.Equal(HistoryDecision.Skip, policy.Decide("k", cap, 20.2, Noon.AddSeconds(1)));
        Assert.Equal(HistoryDecision.Skip, policy.Decide("k", cap, 20.4, Noon.AddSeconds(2)));
        Assert.Equal(HistoryDecision.Record, policy.Decide("k", cap, 20.6, Noon.AddSeconds(3)));
        // 20.6 is the new reference.
        Assert.Equal(HistoryDecision.Skip, policy.Decide("k", cap, 20.9, Noon.AddSeconds(4)));
    }

    [Theory]
    [InlineData(20.0, 20.5)]
    [InlineData(0.1, 0.3)] // 0.3 - 0.1 is a hair below 0.2 in binary
    public void Tolerance_MovementOfExactlyTheTolerance_IsRecorded(double first, double second)
    {
        var cap = Cap(new CapabilityHistory { Tolerance = Math.Round(second - first, 3) });
        var policy = new HistoryPolicy();
        policy.Decide("k", cap, first, Noon);

        Assert.Equal(HistoryDecision.Record, policy.Decide("k", cap, second, Noon.AddSeconds(1)));
    }

    [Fact]
    public void Tolerance_OnANonNumericValue_HasNoEffect()
    {
        var cap = Cap(new CapabilityHistory { Tolerance = 5 });
        var policy = new HistoryPolicy();
        policy.Decide("k", cap, "idle", Noon);

        Assert.Equal(HistoryDecision.Skip, policy.Decide("k", cap, "idle", Noon.AddSeconds(1)));
        Assert.Equal(HistoryDecision.Record, policy.Decide("k", cap, "printing", Noon.AddSeconds(2)));
        Assert.Equal(HistoryDecision.Record, policy.Decide("k", cap, true, Noon.AddSeconds(3)));
    }

    // --- Minimum interval -------------------------------------------------------------------

    private static readonly CapabilityDescriptor EveryMinute = Cap(new CapabilityHistory { MinIntervalSeconds = 60 });

    [Fact]
    public void Interval_BurstWithinIt_IsHeld_AndTheLatestIsReleasedWithItsReportTime()
    {
        var policy = new HistoryPolicy();
        policy.Decide("k", EveryMinute, 1.0, Noon);

        var until = Noon.AddSeconds(60);
        Assert.Equal(HistoryDecision.Hold(until), policy.Decide("k", EveryMinute, 2.0, Noon.AddSeconds(10)));
        Assert.Equal(HistoryDecision.Hold(until), policy.Decide("k", EveryMinute, 3.0, Noon.AddSeconds(20)));
        Assert.Equal(HistoryDecision.Hold(until), policy.Decide("k", EveryMinute, 4.0, Noon.AddSeconds(30)));

        var released = policy.Release("k", EveryMinute, until);

        Assert.Equal((4.0, Noon.AddSeconds(30)), released);
        // Released once.
        Assert.Null(policy.Release("k", EveryMinute, until));
    }

    [Fact]
    public void Interval_ValueReturnsToTheRecordedOneBeforeItEnds_NothingIsReleased()
    {
        var policy = new HistoryPolicy();
        policy.Decide("k", EveryMinute, 1.0, Noon);
        policy.Decide("k", EveryMinute, 2.0, Noon.AddSeconds(10));

        Assert.Equal(HistoryDecision.Skip, policy.Decide("k", EveryMinute, 1.0, Noon.AddSeconds(20)));
        Assert.Null(policy.Release("k", EveryMinute, Noon.AddSeconds(60)));
    }

    [Fact]
    public void Interval_ChangeAfterAQuietPeriod_IsRecordedAtOnce()
    {
        var policy = new HistoryPolicy();
        policy.Decide("k", EveryMinute, 1.0, Noon);

        Assert.Equal(HistoryDecision.Record, policy.Decide("k", EveryMinute, 2.0, Noon.AddSeconds(60)));
    }

    [Fact]
    public void Interval_AfterARelease_TheNextIntervalCountsFromTheRelease()
    {
        var policy = new HistoryPolicy();
        policy.Decide("k", EveryMinute, 1.0, Noon);
        policy.Decide("k", EveryMinute, 2.0, Noon.AddSeconds(30));
        policy.Release("k", EveryMinute, Noon.AddSeconds(60));

        Assert.Equal(HistoryDecision.Hold(Noon.AddSeconds(120)), policy.Decide("k", EveryMinute, 3.0, Noon.AddSeconds(90)));
    }

    [Fact]
    public void Interval_ChangeRecordedDirectly_DropsWhatWasHeld()
    {
        var policy = new HistoryPolicy();
        policy.Decide("k", EveryMinute, 1.0, Noon);
        policy.Decide("k", EveryMinute, 2.0, Noon.AddSeconds(10));

        // The timer is late: the next change arrives after the interval and is recorded directly.
        Assert.Equal(HistoryDecision.Record, policy.Decide("k", EveryMinute, 3.0, Noon.AddSeconds(61)));
        Assert.Null(policy.Release("k", EveryMinute, Noon.AddSeconds(62)));
    }

    [Fact]
    public void Interval_FirstChangeAfterASeed_IsRecordedAtOnce()
    {
        var policy = new HistoryPolicy();
        policy.Seed("k", 1.0);

        Assert.Equal(HistoryDecision.Record, policy.Decide("k", EveryMinute, 2.0, Noon));
    }

    [Fact]
    public void ToleranceAndInterval_BothApply()
    {
        var cap = Cap(new CapabilityHistory { Tolerance = 1, MinIntervalSeconds = 60 });
        var policy = new HistoryPolicy();
        policy.Decide("k", cap, 20.0, Noon);

        // Inside the tolerance: not even held.
        Assert.Equal(HistoryDecision.Skip, policy.Decide("k", cap, 20.5, Noon.AddSeconds(10)));
        Assert.Null(policy.Release("k", cap, Noon.AddSeconds(60)));

        // Outside the tolerance but inside the interval: held.
        Assert.Equal(HistoryDecision.Hold(Noon.AddSeconds(60)), policy.Decide("k", cap, 22.0, Noon.AddSeconds(20)));
        // Drifts back inside the tolerance of the recorded value: what was held is dropped.
        Assert.Equal(HistoryDecision.Skip, policy.Decide("k", cap, 20.4, Noon.AddSeconds(30)));
        Assert.Null(policy.Release("k", cap, Noon.AddSeconds(60)));
    }

    // --- Excluded ---------------------------------------------------------------------------

    [Fact]
    public void ExcludedCapability_IsNeverRecorded()
    {
        var cap = Cap(new CapabilityHistory { Record = false });
        var policy = new HistoryPolicy();

        Assert.Equal(HistoryDecision.Skip, policy.Decide("k", cap, 0.4, Noon));
        Assert.Equal(HistoryDecision.Skip, policy.Decide("k", cap, 0.6, Noon.AddSeconds(1)));
    }

    // --- Comparison of stored values --------------------------------------------------------

    [Fact]
    public void StoredValues_CompareStructurally()
    {
        Assert.True(StoredValues.AreEqual(null, null));
        Assert.False(StoredValues.AreEqual(null, 0));
        Assert.True(StoredValues.AreEqual(5, 5.0));
        Assert.True(StoredValues.AreEqual(5L, 5));
        Assert.False(StoredValues.AreEqual("5", 5));
        Assert.False(StoredValues.AreEqual(true, 1));
        Assert.True(StoredValues.AreEqual("a", "a"));

        // An object of fields comes back from MongoDB as a dictionary or an ExpandoObject.
        IDictionary<string, object?> expando = new System.Dynamic.ExpandoObject();
        expando["on"] = true;
        expando["brightness"] = 60;
        Assert.True(StoredValues.AreEqual(Light(true, 60), expando));
        Assert.False(StoredValues.AreEqual(Light(true, 40), expando));
        Assert.False(StoredValues.AreEqual(new Dictionary<string, object> { ["on"] = true }, expando));

        Assert.True(StoredValues.AreEqual(new List<object> { 1, "a" }, new object[] { 1.0, "a" }));
        Assert.False(StoredValues.AreEqual(new List<object> { 1 }, new List<object> { 1, 2 }));
        Assert.False(StoredValues.AreEqual(new List<object> { 1 }, Light(true, 1)));
    }
}
