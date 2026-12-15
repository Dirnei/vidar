using MongoDB.Bson;
using MongoDB.Driver;

namespace Vidar.Tools.HistoryCleanup.Tests;

/// <summary>A test that needs a MongoDB (VIDAR_TEST_MONGO, default the development stack's); skipped when none answers.</summary>
public sealed class MongoFactAttribute : FactAttribute
{
    public static readonly string ConnectionString =
        Environment.GetEnvironmentVariable("VIDAR_TEST_MONGO") ?? "mongodb://localhost:5281";

    private static readonly Lazy<bool> Reachable = new(() =>
    {
        try
        {
            var settings = MongoClientSettings.FromConnectionString(ConnectionString);
            settings.ServerSelectionTimeout = TimeSpan.FromSeconds(2);
            new MongoClient(settings).GetDatabase("admin").RunCommand<BsonDocument>(new BsonDocument("ping", 1));
            return true;
        }
        catch
        {
            return false;
        }
    });

    public MongoFactAttribute()
    {
        if (!Reachable.Value) Skip = $"No MongoDB at {ConnectionString} (set VIDAR_TEST_MONGO)";
    }
}

/// <summary>The cleanup tool against a database of its own on a real MongoDB.</summary>
public sealed class HistoryCleanupTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
    private const long Plenty = 100L * 1024 * 1024 * 1024;

    private readonly MongoClient _client = new(MongoFactAttribute.ConnectionString);
    private readonly string _name = "vidar_test_" + Guid.NewGuid().ToString("N");
    private readonly IMongoDatabase _db;
    private readonly List<string> _log = new();

    // A weather station whose capabilities are kept forever, and a printer with ordinary ones.
    private readonly BsonValue _station = Id();
    private readonly BsonValue _printer = Id();

    public HistoryCleanupTests()
    {
        _db = _client.GetDatabase(_name);
    }

    public void Dispose() => _client.DropDatabase(_name);

    private static BsonValue Id() => new BsonBinaryData(Guid.NewGuid(), GuidRepresentation.Standard);

    private IMongoCollection<BsonDocument> C(string name) => _db.GetCollection<BsonDocument>(name);

    private HistoryCleanup Tool(Func<Task<long>>? freeBytes = null, int batchSize = 1000, int retentionDays = 30) =>
        new(_db, new CleanupOptions(retentionDays, Now, BatchSize: batchSize, FreeBytes: freeBytes ?? (() => Task.FromResult(Plenty))), _log.Add);

    private static BsonDocument Capability(string key, bool keepForever) => new()
    {
        { "Key", key },
        { "Label", key },
        { "History", keepForever ? new BsonDocument { { "Record", true }, { "KeepForever", true } } : BsonNull.Value },
    };

    private void AddDevices(bool stationKeepsForever = true)
    {
        C(HistoryCleanup.Devices).InsertMany(
        [
            new BsonDocument
            {
                { "_id", _station }, { "Name", "Weather" },
                { "Capabilities", new BsonArray { Capability("outdoorTemperature", stationKeepsForever), Capability("windSpeed", stationKeepsForever) } },
            },
            new BsonDocument
            {
                { "_id", _printer }, { "Name", "Printer" },
                { "Capabilities", new BsonArray { Capability("nozzle_temp", false), Capability("state", false) } },
            },
        ]);
    }

    private static BsonDocument Entry(BsonValue device, string capability, BsonValue value, DateTime at, bool? expires = null)
    {
        var entry = new BsonDocument
        {
            { "_id", ObjectId.GenerateNewId() }, { "DeviceId", device }, { "Capability", capability },
            { "Value", value }, { "Timestamp", at },
        };
        if (expires is { } e) entry["Expires"] = e;
        return entry;
    }

    private void Old(params BsonDocument[] entries)
    {
        C(HistoryCleanup.Old).Indexes.CreateOne(new CreateIndexModel<BsonDocument>(new BsonDocument { { "DeviceId", 1 }, { "Timestamp", -1 } }));
        C(HistoryCleanup.Old).InsertMany(entries);
    }

    private List<BsonDocument> Copied(BsonValue device, string capability) =>
        C(HistoryCleanup.Live)
            .Find(new BsonDocument { { "DeviceId", device }, { "Capability", capability } })
            .Sort("{Timestamp: 1}").ToList();

    [MongoFact]
    public async Task OrdinaryCapability_OnlyChangedValuesOfTheRetentionPeriod_WithTheMarker()
    {
        AddDevices();
        var day = Now.AddDays(-10);
        Old(
            Entry(_printer, "nozzle_temp", 180.0, Now.AddDays(-40)),        // older than 30 days
            Entry(_printer, "nozzle_temp", 200.0, Now.AddDays(-31)),        // older than 30 days
            Entry(_printer, "nozzle_temp", 200.0, day),                     // first inside the period
            Entry(_printer, "nozzle_temp", 200, day.AddSeconds(1)),         // repeat (an int this time)
            Entry(_printer, "nozzle_temp", 200.0, day.AddSeconds(2)),       // repeat
            Entry(_printer, "nozzle_temp", 210.0, day.AddSeconds(3)),       // changed
            Entry(_printer, "nozzle_temp", 210.0, day.AddSeconds(4)),       // repeat
            Entry(_printer, "nozzle_temp", 200.0, day.AddSeconds(5)),       // changed back
            Entry(_printer, "state", "RUNNING", day.AddSeconds(1)),
            Entry(_printer, "state", "RUNNING", day.AddSeconds(2)),
            Entry(_printer, "state", "FINISH", day.AddSeconds(3)),
            Entry(_station, "windSpeed", 1.0, day));

        var report = await Tool().CopyAsync();

        Assert.True(report.Completed);
        var nozzle = Copied(_printer, "nozzle_temp");
        Assert.Equal(new[] { 200.0, 210.0, 200.0 }, nozzle.Select(e => e["Value"].ToDouble()));
        Assert.Equal(new[] { day, day.AddSeconds(3), day.AddSeconds(5) }, nozzle.Select(e => e["Timestamp"].ToUniversalTime()));
        Assert.All(nozzle, e => Assert.True(e["Expires"].AsBoolean));
        Assert.Equal(new[] { "RUNNING", "FINISH" }, Copied(_printer, "state").Select(e => e["Value"].AsString));

        var printer = report.Devices.Single(d => d.Name == "Printer");
        Assert.Equal(11, printer.InSource);
        Assert.Equal(5, printer.Selected);
        Assert.Equal(4, printer.Repeats);
        Assert.Equal(2, printer.OlderThanRetention);
        Assert.Equal(6, printer.LeftBehind);
    }

    [MongoFact]
    public async Task CompositeValues_AreComparedFieldByField()
    {
        AddDevices();
        var day = Now.AddDays(-1);
        BsonDocument Light(bool on, int brightness) => new() { { "on", on }, { "brightness", brightness } };
        Old(
            Entry(_printer, "state", Light(true, 60), day),
            Entry(_printer, "state", new BsonDocument { { "brightness", 60.0 }, { "on", true } }, day.AddSeconds(1)),
            Entry(_printer, "state", Light(true, 40), day.AddSeconds(2)),
            Entry(_station, "windSpeed", 1.0, day));

        await Tool().CopyAsync();

        Assert.Equal(new[] { 60, 40 }, Copied(_printer, "state").Select(e => e["Value"]["brightness"].ToInt32()));
    }

    [MongoFact]
    public async Task KeptForeverCapability_EveryEntryFromTheFirst_UnfilteredAndWithoutTheMarker()
    {
        AddDevices();
        var first = new DateTime(2026, 6, 1, 8, 0, 0, DateTimeKind.Utc);
        Old(
            Entry(_station, "outdoorTemperature", 12.5, first),
            Entry(_station, "outdoorTemperature", 12.5, first.AddMinutes(1)),              // repeat: still copied
            Entry(_station, "outdoorTemperature", 12.6, first.AddMinutes(2)),
            Entry(_station, "outdoorTemperature", 3.0, Now.AddDays(-2), expires: true),    // written by the new host before the rename
            Entry(_station, "windSpeed", 0.0, first),
            Entry(_station, "windSpeed", 0.0, Now.AddDays(-1)));

        var report = await Tool().CopyAsync();

        var temperature = Copied(_station, "outdoorTemperature");
        Assert.Equal(new[] { 12.5, 12.5, 12.6, 3.0 }, temperature.Select(e => e["Value"].ToDouble()));
        Assert.Equal(first, temperature[0]["Timestamp"].ToUniversalTime());
        Assert.All(temperature, e => Assert.False(e.Contains("Expires")));
        Assert.Equal(2, Copied(_station, "windSpeed").Count);

        // Ids are kept, so the old and the new entry are the same document.
        var oldIds = C(HistoryCleanup.Old).Find(FilterDefinition<BsonDocument>.Empty).ToList().Select(e => e["_id"]).ToHashSet();
        Assert.All(temperature, e => Assert.Contains(e["_id"], oldIds));

        var kept = report.KeptForever.Single(k => k.Capability == "outdoorTemperature");
        Assert.Equal(4, kept.Entries);
        Assert.Equal(first, kept.Oldest);
        Assert.Equal("Weather", kept.Device);
    }

    [MongoFact]
    public async Task DryRun_WritesNothing_AndCountsWhatTheCopyThenDoes()
    {
        AddDevices();
        var day = Now.AddDays(-3);
        var stranger = Id();
        Old(
            Entry(_printer, "state", "A", day), Entry(_printer, "state", "A", day.AddSeconds(1)), Entry(_printer, "state", "B", day.AddSeconds(2)),
            Entry(_station, "windSpeed", 1.0, Now.AddDays(-100)), Entry(_station, "windSpeed", 1.0, day),
            Entry(stranger, "x", 1, day), Entry(stranger, "x", 2, day.AddSeconds(1)));
        C(HistoryCleanup.States).InsertMany([new BsonDocument("_id", _printer), new BsonDocument("_id", stranger)]);

        var dry = await Tool().DryRunAsync();

        Assert.True(dry.DryRun);
        Assert.Equal(HistoryCleanup.Old, dry.Source);
        Assert.Equal(0, await C(HistoryCleanup.Live).CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty));
        Assert.Equal(7, dry.SourceEntries);
        Assert.Equal(4, dry.Selected);
        Assert.Equal(3, dry.LeftBehind);
        Assert.Equal(2, dry.OfNoDevice);
        Assert.Equal(1, dry.OrphanedStates);
        Assert.Equal(Now, dry.ReferenceTime);

        var copy = await Tool().CopyAsync();

        Assert.Equal(dry.Devices, copy.Devices);
        Assert.Equal(4, await C(HistoryCleanup.Live).CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty));
        var counts = await Tool().CountCopiedAsync();
        Assert.Equal(2, counts["Printer"]);
        Assert.Equal(2, counts["Weather"]);
        // Entries of an id that is no device are never copied.
        Assert.Equal(0, await C(HistoryCleanup.Live).CountDocumentsAsync(new BsonDocument("DeviceId", stranger)));
    }

    [MongoFact]
    public async Task DryRun_BeforeTheRename_ReadsTheLiveCollection()
    {
        AddDevices();
        C(HistoryCleanup.Live).InsertMany(
        [
            Entry(_printer, "state", "A", Now.AddDays(-1)), Entry(_printer, "state", "A", Now.AddHours(-1)),
        ]);

        var dry = await Tool().DryRunAsync();

        Assert.Equal(HistoryCleanup.Live, dry.Source);
        Assert.Equal(1, dry.Selected);
        Assert.Equal(2, await C(HistoryCleanup.Live).CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Tool().CopyAsync());
    }

    [MongoFact]
    public async Task StoppedCopy_ContinuesWhereItLeftOff_AndEndsWithTheSameResult()
    {
        AddDevices();
        var day = Now.AddDays(-5);
        var entries = new List<BsonDocument>();
        for (var i = 0; i < 400; i++)
        {
            // Entries share a timestamp, as they do when one report carries several values. A value
            // only changes from one timestamp to the next: entries of the same time come back in
            // no particular order.
            var at = day.AddSeconds(i / 4);
            entries.Add(Entry(_printer, "nozzle_temp", 200 + i / 8 % 5, at));
            entries.Add(Entry(_printer, "state", i / 48 % 2 == 0 ? "RUNNING" : "PAUSE", at));
            entries.Add(Entry(_station, "outdoorTemperature", 10 + i % 3, at));
            entries.Add(Entry(_station, "windSpeed", 2.0, at));
        }
        Old(entries.ToArray());
        // What the running host has recorded since the rename: newer than everything in the source.
        C(HistoryCleanup.Live).InsertMany(
        [
            Entry(_printer, "nozzle_temp", 25.0, Now.AddMinutes(-5), expires: true),
            Entry(_station, "windSpeed", 9.0, Now.AddMinutes(-5)),
        ]);

        // The disk runs low at the first check; a check happens every 50 batches.
        var low = new Queue<long>([Plenty, 1]);
        var first = await Tool(() => Task.FromResult(low.Count > 1 ? low.Dequeue() : low.Peek()), batchSize: 3).CopyAsync();

        Assert.False(first.Completed);
        Assert.Contains("free disk space", first.StoppedBecause);
        var partial = await C(HistoryCleanup.Live).CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty);
        Assert.InRange(partial, 3, 900);

        var second = await Tool(batchSize: 3).CopyAsync();
        Assert.True(second.Completed);
        Assert.Contains(_log, line => line.Contains("continued after"));

        // The reference: the same source copied in one go into another database.
        var expected = await CopiedInOneGo(entries);
        var actual = Comparable(C(HistoryCleanup.Live).Find(Builders<BsonDocument>.Filter.Lt("Timestamp", Now.AddDays(-1))).ToList());
        Assert.Equal(expected.Count, actual.Count);
        Assert.Equal(expected, actual);
        // And the host's own entries are untouched.
        Assert.Equal(2, await C(HistoryCleanup.Live).CountDocumentsAsync(Builders<BsonDocument>.Filter.Gte("Timestamp", Now.AddDays(-1))));

        // A third run finds nothing left to do.
        await Tool().CopyAsync();
        Assert.Equal(expected.Count + 2, await C(HistoryCleanup.Live).CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty));
    }

    // Entries without their id, in a fixed order. Of several entries with the same time and
    // value the copy keeps whichever the server hands out first, so the id is not comparable.
    // (An entry cannot be copied twice: it keeps its id, which is unique in the target.)
    private static List<string> Comparable(IEnumerable<BsonDocument> entries) =>
        entries.Select(e =>
        {
            var copy = new BsonDocument(e);
            copy.Remove("_id");
            return copy.ToJson();
        }).Order(StringComparer.Ordinal).ToList();

    private async Task<List<string>> CopiedInOneGo(List<BsonDocument> entries)
    {
        var name = _name + "_ref";
        var reference = _client.GetDatabase(name);
        try
        {
            await reference.GetCollection<BsonDocument>(HistoryCleanup.Devices)
                .InsertManyAsync(C(HistoryCleanup.Devices).Find(FilterDefinition<BsonDocument>.Empty).ToList());
            await reference.GetCollection<BsonDocument>(HistoryCleanup.Old).InsertManyAsync(entries.Select(e => new BsonDocument(e)));
            await new HistoryCleanup(reference, new CleanupOptions(30, Now, FreeBytes: () => Task.FromResult(Plenty)), _ => { }).CopyAsync();
            return Comparable(reference.GetCollection<BsonDocument>(HistoryCleanup.Live).Find(FilterDefinition<BsonDocument>.Empty).ToList());
        }
        finally
        {
            _client.DropDatabase(name);
        }
    }

    [MongoFact]
    public async Task Copy_Refuses_WhenNoCapabilityIsKeptForever()
    {
        AddDevices(stationKeepsForever: false);
        Old(Entry(_station, "windSpeed", 1.0, Now.AddDays(-100)));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Tool().CopyAsync());

        Assert.Contains("kept forever", refused.Message);
        Assert.Equal(0, await C(HistoryCleanup.Live).CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty));
        // The dry run still reports, and shows that nothing is kept.
        Assert.Empty((await Tool().DryRunAsync()).KeptForever);
    }

    [MongoFact]
    public async Task Copy_Refuses_WithTooLittleFreeDiskSpace()
    {
        AddDevices();
        Old(Entry(_station, "windSpeed", 1.0, Now.AddDays(-1)));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Tool(() => Task.FromResult(2L * 1024 * 1024 * 1024)).CopyAsync());

        Assert.Contains("free", refused.Message);
        Assert.Equal(0, await C(HistoryCleanup.Live).CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty));
    }

    [MongoFact]
    public async Task FreeDiskSpace_IsReadFromTheServer()
    {
        C(HistoryCleanup.Devices).InsertOne(new BsonDocument("_id", _printer));

        Assert.True(await new HistoryCleanup(_db, new CleanupOptions(), _ => { }).FreeBytesAsync() > 0);
    }

    [MongoFact]
    public async Task RetentionOff_CopiesTheChangedValuesOfAllTime()
    {
        AddDevices();
        Old(
            Entry(_printer, "state", "A", Now.AddDays(-300)), Entry(_printer, "state", "A", Now.AddDays(-200)),
            Entry(_printer, "state", "B", Now.AddDays(-100)), Entry(_station, "windSpeed", 1.0, Now.AddDays(-1)));

        await Tool(retentionDays: 0).CopyAsync();

        Assert.Equal(new[] { "A", "B" }, Copied(_printer, "state").Select(e => e["Value"].AsString));
    }

    [MongoFact]
    public async Task OrphanedStates_AreThoseOfNoDevice_AndOnlyTheyAreRemoved()
    {
        AddDevices();
        var discovered = Id();
        var unknown = Id();
        C(HistoryCleanup.Discovered).InsertOne(new BsonDocument("_id", discovered));
        C(HistoryCleanup.States).InsertMany(
        [
            new BsonDocument { { "_id", _printer }, { "Online", true } },
            new BsonDocument { { "_id", _station }, { "Online", true } },
            new BsonDocument { { "_id", discovered }, { "Online", true } },
            new BsonDocument { { "_id", unknown }, { "Online", true } },
        ]);

        var orphans = await Tool().FindOrphanedStatesAsync();
        Assert.Equal(2, orphans.Count);
        Assert.Equal(1, orphans.OfDiscoveredDevices);
        // Listing removes nothing.
        Assert.Equal(4, await C(HistoryCleanup.States).CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty));

        Assert.Equal(2, await Tool().RemoveOrphanedStatesAsync());

        var left = C(HistoryCleanup.States).Find(FilterDefinition<BsonDocument>.Empty).ToList().Select(s => s["_id"]).ToHashSet();
        Assert.Equal(new HashSet<BsonValue> { _printer, _station }, left);
    }

    [MongoFact]
    public async Task OrphanRemoval_Refuses_WhenThereIsNoDeviceAtAll()
    {
        C(HistoryCleanup.States).InsertOne(new BsonDocument("_id", Id()));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Tool().RemoveOrphanedStatesAsync());

        Assert.Equal(1, await C(HistoryCleanup.States).CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty));
    }

    [MongoFact]
    public async Task Rename_MovesTheLiveCollectionAside_Once_AndDropOldRemovesIt()
    {
        C(HistoryCleanup.Live).InsertOne(Entry(_printer, "state", "A", Now));

        await Tool().RenameAsync();

        Assert.False(await Tool().ExistsAsync(HistoryCleanup.Live));
        Assert.Equal(1, await C(HistoryCleanup.Old).CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty));
        // A second rename would overwrite the old data with what the host recorded since.
        C(HistoryCleanup.Live).InsertOne(Entry(_printer, "state", "B", Now));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Tool().RenameAsync());

        Assert.True(await Tool().DropOldAsync());
        Assert.False(await Tool().ExistsAsync(HistoryCleanup.Old));
        Assert.False(await Tool().DropOldAsync());
    }
}
