using MongoDB.Bson;
using MongoDB.Driver;
using Vidar.Core.Model;
using Vidar.Host.History;
using Vidar.Host.Persistence;
using Vidar.Host.Tests.Persistence;

namespace Vidar.Host.Tests.History;

/// <summary>The retention index against a real MongoDB: create, change, drop and skip.</summary>
public sealed class StateHistoryRetentionTests : IDisposable
{
    private readonly MongoTestDatabase _mongo = new();

    public void Dispose() => _mongo.Dispose();

    private BsonDocument? Index() =>
        _mongo.Database.GetCollection<BsonDocument>(StateHistoryRetention.Collection)
            .Indexes.List().ToList().FirstOrDefault(i => i["name"] == StateHistoryRetention.IndexName);

    [MongoFact]
    public async Task Create_IsAPartialTtlIndexOnTheReportTime()
    {
        var outcome = await StateHistoryRetention.EnsureAsync(_mongo.Database, 30);

        Assert.Equal(StateHistoryRetention.Outcome.Created, outcome);
        var index = Index()!;
        Assert.Equal(new BsonDocument("Timestamp", 1), index["key"]);
        Assert.Equal(30L * 24 * 3600, index["expireAfterSeconds"].ToInt64());
        Assert.Equal(new BsonDocument("Expires", true), index["partialFilterExpression"]);
    }

    [MongoFact]
    public async Task SamePeriodAgain_ChangesNothing()
    {
        await StateHistoryRetention.EnsureAsync(_mongo.Database, 30);

        Assert.Equal(StateHistoryRetention.Outcome.Unchanged, await StateHistoryRetention.EnsureAsync(_mongo.Database, 30));
    }

    [MongoFact]
    public async Task ChangedPeriod_IsAppliedToTheExistingIndex()
    {
        await StateHistoryRetention.EnsureAsync(_mongo.Database, 30);

        var outcome = await StateHistoryRetention.EnsureAsync(_mongo.Database, 7);

        Assert.Equal(StateHistoryRetention.Outcome.Changed, outcome);
        Assert.Equal(7L * 24 * 3600, Index()!["expireAfterSeconds"].ToInt64());
        Assert.Equal(new BsonDocument("Expires", true), Index()!["partialFilterExpression"]);
    }

    [MongoFact]
    public async Task Zero_DropsTheIndex_AndStaysOff()
    {
        await StateHistoryRetention.EnsureAsync(_mongo.Database, 30);

        Assert.Equal(StateHistoryRetention.Outcome.Dropped, await StateHistoryRetention.EnsureAsync(_mongo.Database, 0));
        Assert.Null(Index());
        Assert.Equal(StateHistoryRetention.Outcome.Off, await StateHistoryRetention.EnsureAsync(_mongo.Database, 0));
        Assert.Null(Index());
    }

    [MongoFact]
    public async Task LargeCollection_IsNotIndexed_UntilItIsSmallEnough()
    {
        var sink = new MongoStateHistorySink(_mongo.Database);
        for (var i = 0; i < 3; i++)
            await sink.RecordAsync(new RecordedValue(Guid.NewGuid(), "k", null, null, i, DateTime.UtcNow, false));

        var skipped = await StateHistoryRetention.EnsureAsync(_mongo.Database, 30, maxDocumentsForIndexBuild: 3);
        Assert.Equal(StateHistoryRetention.Outcome.SkippedTooLarge, skipped);
        Assert.Null(Index());

        var created = await StateHistoryRetention.EnsureAsync(_mongo.Database, 30, maxDocumentsForIndexBuild: 4);
        Assert.Equal(StateHistoryRetention.Outcome.Created, created);
    }

    [Theory]
    [InlineData(null, 30)]
    [InlineData("", 30)]
    [InlineData("0", 0)]
    [InlineData("7", 7)]
    [InlineData("-1", 30)]
    [InlineData("soon", 30)]
    public void Days_ComeFromTheEnvironment_WithADefaultOf30(string? value, int expected)
    {
        var before = Environment.GetEnvironmentVariable(StateHistoryRetention.Variable);
        try
        {
            Environment.SetEnvironmentVariable(StateHistoryRetention.Variable, value);
            Assert.Equal(expected, StateHistoryRetention.DaysFromEnvironment());
        }
        finally
        {
            Environment.SetEnvironmentVariable(StateHistoryRetention.Variable, before);
        }
    }

    // --- What the Mongo sink writes, and what the index then removes ------------------------

    [MongoFact]
    public async Task Sink_MarksEveryEntryAsExpiring_ExceptThoseKeptForever()
    {
        var device = Guid.NewGuid();
        var at = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        var sink = new MongoStateHistorySink(_mongo.Database);

        await sink.RecordAsync(new RecordedValue(device, "fan", "generic", null, 40L, at, KeepForever: false));
        await sink.RecordAsync(new RecordedValue(device, "temperature", "temperature", null, 21.5, at.AddSeconds(1), KeepForever: true));

        var raw = await _mongo.Database.GetCollection<BsonDocument>(StateHistoryRetention.Collection)
            .Find(FilterDefinition<BsonDocument>.Empty).ToListAsync();
        var fan = raw.Single(d => d["Capability"] == "fan");
        var temperature = raw.Single(d => d["Capability"] == "temperature");
        Assert.True(fan["Expires"].AsBoolean);
        Assert.False(temperature.Contains("Expires"));
        Assert.Equal(BsonType.Int64, fan["Value"].BsonType);

        // The history is read as before: newest first, capability, value and report time.
        var read = await new MongoHistoryRepository(_mongo.Database).GetStateHistoryAsync(device);
        Assert.Equal(new[] { "temperature", "fan" }, read.Select(e => e.Capability));
        Assert.Equal(21.5, read[0].Value);
        Assert.Equal(40L, read[1].Value);
        Assert.Equal(at, read[1].Timestamp);
    }

    [MongoFact]
    public async Task LastStateBefore_IsTheNewestEntryOfThatCapabilityInTheTimeLookedAt()
    {
        var device = Guid.NewGuid();
        var midnight = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);
        var sink = new MongoStateHistorySink(_mongo.Database);
        await sink.RecordAsync(new RecordedValue(device, "pv", null, null, 100.0, midnight.AddHours(-5), false));
        await sink.RecordAsync(new RecordedValue(device, "pv", null, null, 0.0, midnight.AddHours(-3), false));
        await sink.RecordAsync(new RecordedValue(device, "home", null, null, 400.0, midnight.AddHours(-1), false));
        await sink.RecordAsync(new RecordedValue(device, "pv", null, null, 50.0, midnight, false));
        await sink.RecordAsync(new RecordedValue(Guid.NewGuid(), "pv", null, null, 7.0, midnight.AddHours(-2), false));
        var history = new MongoHistoryRepository(_mongo.Database);

        var last = await history.GetLastStateBeforeAsync(device, "pv", midnight, midnight.AddDays(-3));
        Assert.Equal(0.0, last!.Value);
        Assert.Equal(midnight.AddHours(-3), last.Timestamp);

        // Not looked for further back than asked.
        Assert.Null(await history.GetLastStateBeforeAsync(device, "pv", midnight, midnight.AddHours(-2)));
        Assert.Null(await history.GetLastStateBeforeAsync(device, "battery", midnight, midnight.AddDays(-3)));
    }

    /// <summary>
    /// The real thing: MongoDB's expiry task runs once a minute, so this waits for up to two runs.
    /// </summary>
    [MongoFact]
    [Trait("Category", "Slow")]
    public async Task OldMarkedEntry_IsRemovedByTheIndex_AndAnOldUnmarkedOneStays()
    {
        var device = Guid.NewGuid();
        var twoYearsAgo = DateTime.UtcNow.AddYears(-2);
        var sink = new MongoStateHistorySink(_mongo.Database);
        await sink.RecordAsync(new RecordedValue(device, "old-marked", null, null, 1.0, twoYearsAgo, KeepForever: false));
        await sink.RecordAsync(new RecordedValue(device, "old-kept", null, null, 2.0, twoYearsAgo, KeepForever: true));
        await sink.RecordAsync(new RecordedValue(device, "recent-marked", null, null, 3.0, DateTime.UtcNow.AddDays(-1), KeepForever: false));
        await StateHistoryRetention.EnsureAsync(_mongo.Database, 30);

        var history = new MongoHistoryRepository(_mongo.Database);
        var deadline = DateTime.UtcNow.AddSeconds(150);
        List<StateHistoryEntry> left;
        do
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            left = await history.GetStateHistoryAsync(device);
        } while (left.Count == 3 && DateTime.UtcNow < deadline);

        Assert.Equal(new[] { "old-kept", "recent-marked" }, left.Select(e => e.Capability).Order());
    }
}
