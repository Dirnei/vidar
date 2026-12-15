using MongoDB.Bson;
using MongoDB.Driver;

namespace Vidar.Tools.HistoryCleanup;

/// <param name="RetentionDays">Entries of ordinary capabilities older than this are left behind; 0 = none are.</param>
/// <param name="Now">The time the retention period is counted back from. Give a dry run's reference time to a later copy to get the same selection.</param>
/// <param name="MinFreeBytes">The copy does not start, and stops, with less free disk space than this on the database server.</param>
/// <param name="FreeBytes">Replaces the free-space reading (tests).</param>
public sealed record CleanupOptions(
    int RetentionDays = 30,
    DateTime? Now = null,
    long MinFreeBytes = 3L * 1024 * 1024 * 1024,
    int BatchSize = 1000,
    Func<Task<long>>? FreeBytes = null);

public sealed record DeviceResult(
    string Id, string Name, long InSource, long Selected, long KeptForever, long Repeats, long OlderThanRetention)
{
    /// <summary>Entries of this device that are not copied.</summary>
    public long LeftBehind => InSource - Selected;
}

public sealed record KeptCapability(string Device, string Capability, long Entries, DateTime? Oldest);

public sealed record CleanupReport(
    string Source,
    bool DryRun,
    DateTime ReferenceTime,
    DateTime? RetentionStart,
    long FreeBytes,
    long SourceEntries,
    IReadOnlyList<DeviceResult> Devices,
    IReadOnlyList<KeptCapability> KeptForever,
    long OrphanedStates,
    bool Completed,
    string? StoppedBecause)
{
    public long Selected => Devices.Sum(d => d.Selected);
    public long LeftBehind => SourceEntries - Selected;
    /// <summary>Entries in the source whose device id is no device; never copied.</summary>
    public long OfNoDevice => SourceEntries - Devices.Sum(d => d.InSource);
}

/// <summary>
/// The one-time cleanup of the state history (openspec change history-recording-policy, D6).
/// Copies from <c>stateHistory_old</c> into <c>stateHistory</c>, device by device: every entry of
/// a capability declared as kept forever, unchanged and without the expiry marker; of all other
/// capabilities the retention period, only entries whose value differs from the previous one of
/// the same capability, with the marker. Entries keep their <c>_id</c>, so copying twice adds
/// nothing, and a run that was stopped continues where it left off.
/// </summary>
public sealed class HistoryCleanup(IMongoDatabase database, CleanupOptions options, Action<string> log)
{
    public const string Live = "stateHistory";
    public const string Old = "stateHistory_old";
    public const string Devices = "devices";
    public const string Discovered = "discoveredDevices";
    public const string States = "deviceState";

    private const int DuplicateKey = 11000;
    private const int FreeSpaceCheckEveryBatches = 50;

    private sealed record Device(BsonValue Id, string Name, HashSet<string> KeepForever);

    private IMongoCollection<BsonDocument> Collection(string name) => database.GetCollection<BsonDocument>(name);

    public async Task<bool> ExistsAsync(string collection) =>
        (await (await database.ListCollectionNamesAsync(
            new ListCollectionNamesOptions { Filter = new BsonDocument("name", collection) })).ToListAsync()).Count > 0;

    /// <summary>Free space on the file system the database lives on.</summary>
    public async Task<long> FreeBytesAsync()
    {
        if (options.FreeBytes is not null) return await options.FreeBytes();
        var stats = await database.RunCommandAsync<BsonDocument>(new BsonDocument("dbStats", 1));
        return stats["fsTotalSize"].ToInt64() - stats["fsUsedSize"].ToInt64();
    }

    private async Task<List<Device>> ReadDevicesAsync()
    {
        var devices = new List<Device>();
        foreach (var doc in await Collection(Devices).Find(FilterDefinition<BsonDocument>.Empty).ToListAsync())
        {
            var keep = new HashSet<string>(StringComparer.Ordinal);
            if (doc.TryGetValue("Capabilities", out var capabilities) && capabilities.IsBsonArray)
                foreach (var capability in capabilities.AsBsonArray.OfType<BsonDocument>())
                    if (capability.TryGetValue("History", out var history) && history.IsBsonDocument
                        && history.AsBsonDocument.TryGetValue("KeepForever", out var flag) && flag.IsBoolean && flag.AsBoolean)
                        keep.Add(capability["Key"].AsString);
            devices.Add(new Device(doc["_id"], doc.GetValue("Name", "").ToString()!, keep));
        }
        return devices.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The dry run: reads everything the copy would read and writes nothing.</summary>
    public Task<CleanupReport> DryRunAsync(CancellationToken cancel = default) => RunAsync(dryRun: true, cancel);

    /// <summary>The copy. Refuses without <c>stateHistory_old</c>, without a capability declared as kept forever, and without enough free disk space.</summary>
    public Task<CleanupReport> CopyAsync(CancellationToken cancel = default) => RunAsync(dryRun: false, cancel);

    private async Task<CleanupReport> RunAsync(bool dryRun, CancellationToken cancel)
    {
        var oldExists = await ExistsAsync(Old);
        if (!dryRun && !oldExists)
            throw new InvalidOperationException(
                $"There is no {Old} collection. Stop the host, run 'rename', start the host, then copy.");
        // Before the rename a dry run reads the live collection: the same data, earlier.
        var sourceName = oldExists ? Old : Live;
        var source = Collection(sourceName);
        var target = Collection(Live);

        var devices = await ReadDevicesAsync();
        if (!dryRun && !devices.Any(d => d.KeepForever.Count > 0))
            throw new InvalidOperationException(
                "No stored device declares a capability as kept forever. The weather station's history would be " +
                "cut to the retention period: deploy the new workers, wait until they have announced their " +
                "devices, and check with a dry run.");

        var free = await FreeBytesAsync();
        if (!dryRun && free < options.MinFreeBytes)
            throw new InvalidOperationException(
                $"Only {Format.Bytes(free)} free on the database server; the copy needs at least {Format.Bytes(options.MinFreeBytes)}.");

        var now = options.Now ?? DateTime.UtcNow;
        DateTime? retentionStart = options.RetentionDays > 0 ? now.AddDays(-options.RetentionDays) : null;
        var sourceEntries = await source.EstimatedDocumentCountAsync(cancellationToken: cancel);
        log($"Source {sourceName}: about {sourceEntries:N0} entries. Reference time {now:O}, " +
            (retentionStart is { } s ? $"ordinary capabilities from {s:O}." : "no retention period.") +
            $" Free disk space {Format.Bytes(free)}.");

        var results = new List<DeviceResult>();
        var kept = new List<KeptCapability>();
        string? stopped = null;
        var batches = 0;

        foreach (var device in devices)
        {
            cancel.ThrowIfCancellationRequested();
            var byDevice = Builders<BsonDocument>.Filter.Eq("DeviceId", device.Id);
            var inSource = await source.CountDocumentsAsync(byDevice, cancellationToken: cancel);
            if (inSource == 0)
            {
                results.Add(new DeviceResult(device.Id.ToString()!, device.Name, 0, 0, 0, 0, 0));
                continue;
            }

            // Where an earlier run stopped: the newest entry of this device in the target that is
            // not newer than the source's newest. What the running host has written since the
            // rename is newer than everything in the source and does not count.
            var previous = new Dictionary<string, BsonValue>(StringComparer.Ordinal);
            BsonValue? resumeFrom = null;
            if (!dryRun)
            {
                var newestInSource = (await source.Find(byDevice).Sort("{Timestamp: -1}").Limit(1).FirstAsync(cancel))["Timestamp"];
                var copied = byDevice & Builders<BsonDocument>.Filter.Lte("Timestamp", newestInSource);
                var newestCopied = await target.Find(copied).Sort("{Timestamp: -1}").Limit(1).FirstOrDefaultAsync(cancel);
                if (newestCopied is not null)
                {
                    resumeFrom = newestCopied["Timestamp"];
                    // The values the comparison continues from: the last copied one per capability.
                    var last = await target.Aggregate(new AggregateOptions { AllowDiskUse = true })
                        .Match(copied)
                        .Sort("{Timestamp: 1}")
                        .Group(new BsonDocument { { "_id", "$Capability" }, { "value", new BsonDocument("$last", "$Value") } })
                        .ToListAsync(cancel);
                    foreach (var entry in last) previous[entry["_id"].AsString] = entry["value"];
                }
            }

            // Ordinary capabilities start at the retention period, kept-forever ones at the very
            // first entry. One pass in report order over the DeviceId + Timestamp index.
            BsonValue? from = device.KeepForever.Count > 0 || retentionStart is null ? null : new BsonDateTime(retentionStart.Value);
            if (resumeFrom is not null && (from is null || resumeFrom > from)) from = resumeFrom;
            var filter = from is null ? byDevice : byDevice & Builders<BsonDocument>.Filter.Gte("Timestamp", from);

            long read = 0, selected = 0, keptForever = 0, repeats = 0, tooOld = 0;
            var keptStats = device.KeepForever.ToDictionary(k => k, _ => (Entries: 0L, Oldest: (DateTime?)null));
            var batch = new List<BsonDocument>(options.BatchSize);

            async Task<bool> FlushAsync()
            {
                if (batch.Count == 0) return true;
                if (!dryRun)
                {
                    try
                    {
                        await target.InsertManyAsync(batch, new InsertManyOptions { IsOrdered = false }, cancel);
                    }
                    catch (MongoBulkWriteException<BsonDocument> ex) when (ex.WriteErrors.All(e => e.Code == DuplicateKey))
                    {
                        // Copied by an earlier run.
                    }
                    if (++batches % FreeSpaceCheckEveryBatches == 0 && await FreeBytesAsync() < options.MinFreeBytes)
                    {
                        batch.Clear();
                        return false;
                    }
                }
                batch.Clear();
                return true;
            }

            using (var cursor = await source.Find(filter).Sort("{Timestamp: 1}").ToCursorAsync(cancel))
            {
                while (stopped is null && await cursor.MoveNextAsync(cancel))
                {
                    foreach (var entry in cursor.Current)
                    {
                        read++;
                        var capability = entry["Capability"].AsString;
                        var timestamp = entry["Timestamp"].ToUniversalTime();
                        var value = entry.GetValue("Value", BsonNull.Value);

                        if (device.KeepForever.Contains(capability))
                        {
                            entry.Remove("Expires");
                            keptForever++;
                            var stats = keptStats[capability];
                            keptStats[capability] = (stats.Entries + 1, stats.Oldest ?? timestamp);
                        }
                        else if (retentionStart is { } start && timestamp < start)
                        {
                            tooOld++;
                            continue;
                        }
                        else if (previous.TryGetValue(capability, out var before) && BsonValues.AreEqual(before, value))
                        {
                            repeats++;
                            continue;
                        }
                        else
                        {
                            previous[capability] = value;
                            entry["Expires"] = true;
                        }

                        selected++;
                        batch.Add(entry);
                        if (batch.Count >= options.BatchSize && !await FlushAsync())
                        {
                            stopped = $"free disk space fell below {Format.Bytes(options.MinFreeBytes)}";
                            break;
                        }
                    }
                    if (read > 0 && read % 1_000_000 < cursor.Current.Count())
                        log($"  {device.Name}: {read:N0} read, {selected:N0} selected");
                }
            }
            if (stopped is null && !await FlushAsync())
                stopped = $"free disk space fell below {Format.Bytes(options.MinFreeBytes)}";

            foreach (var (capability, stats) in keptStats.OrderBy(k => k.Key, StringComparer.Ordinal))
                kept.Add(new KeptCapability(device.Name, capability, stats.Entries, stats.Oldest));
            // Entries before the point the pass started at were not read; for a first run they
            // are the ones older than the retention period.
            tooOld += resumeFrom is null ? inSource - read : 0;
            results.Add(new DeviceResult(device.Id.ToString()!, device.Name, inSource, selected, keptForever, repeats, tooOld));
            log($"  {device.Name}: {inSource:N0} in source, {selected:N0} {(dryRun ? "to copy" : "copied")}" +
                (resumeFrom is null ? "" : $" (continued after {resumeFrom.ToUniversalTime():O})"));
            if (stopped is not null) break;
        }

        var orphans = (await FindOrphanedStatesAsync(cancel)).Count;
        return new CleanupReport(
            sourceName, dryRun, now, retentionStart, free, sourceEntries, results, kept, orphans,
            Completed: stopped is null, StoppedBecause: stopped);
    }

    /// <summary>Entries per device now in <c>stateHistory</c> that came from <c>stateHistory_old</c>.</summary>
    public async Task<Dictionary<string, long>> CountCopiedAsync(CancellationToken cancel = default)
    {
        var counts = new Dictionary<string, long>();
        foreach (var device in await ReadDevicesAsync())
        {
            var byDevice = Builders<BsonDocument>.Filter.Eq("DeviceId", device.Id);
            var newest = await Collection(Old).Find(byDevice).Sort("{Timestamp: -1}").Limit(1).FirstOrDefaultAsync(cancel);
            counts[device.Name] = newest is null
                ? 0
                : await Collection(Live).CountDocumentsAsync(
                    byDevice & Builders<BsonDocument>.Filter.Lte("Timestamp", newest["Timestamp"]), cancellationToken: cancel);
        }
        return counts;
    }

    public sealed record OrphanedStates(long Count, long OfDiscoveredDevices, FilterDefinition<BsonDocument> Filter);

    /// <summary>
    /// Current-state documents whose id is no device. Ids of devices that are only discovered are
    /// among them: such a device gets a new id when it is accepted, so its state is never read.
    /// </summary>
    public async Task<OrphanedStates> FindOrphanedStatesAsync(CancellationToken cancel = default)
    {
        var deviceIds = await Collection(Devices).Find(FilterDefinition<BsonDocument>.Empty)
            .Project(new BsonDocument("_id", 1)).ToListAsync(cancel);
        var filter = Builders<BsonDocument>.Filter.Nin("_id", deviceIds.Select(d => d["_id"]));
        var count = await Collection(States).CountDocumentsAsync(filter, cancellationToken: cancel);

        var discoveredIds = await Collection(Discovered).Find(FilterDefinition<BsonDocument>.Empty)
            .Project(new BsonDocument("_id", 1)).ToListAsync(cancel);
        var ofDiscovered = await Collection(States).CountDocumentsAsync(
            filter & Builders<BsonDocument>.Filter.In("_id", discoveredIds.Select(d => d["_id"])), cancellationToken: cancel);

        return new OrphanedStates(count, ofDiscovered, filter);
    }

    /// <summary>Deletes the orphaned current-state documents. Refuses when there is no device at all.</summary>
    public async Task<long> RemoveOrphanedStatesAsync(CancellationToken cancel = default)
    {
        if (await Collection(Devices).CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty, cancellationToken: cancel) == 0)
            throw new InvalidOperationException(
                "The devices collection is empty: every state document would count as orphaned. Wrong database?");
        var orphans = await FindOrphanedStatesAsync(cancel);
        return (await Collection(States).DeleteManyAsync(orphans.Filter, cancel)).DeletedCount;
    }

    /// <summary>Renames <c>stateHistory</c> to <c>stateHistory_old</c>. The host must be stopped.</summary>
    public async Task RenameAsync(CancellationToken cancel = default)
    {
        if (await ExistsAsync(Old))
            throw new InvalidOperationException($"{Old} exists already: the rename has been done.");
        if (!await ExistsAsync(Live))
            throw new InvalidOperationException($"There is no {Live} collection to rename.");
        await database.RenameCollectionAsync(Live, Old, cancellationToken: cancel);
    }

    /// <summary>Drops <c>stateHistory_old</c>; its disk space is returned at once.</summary>
    public async Task<bool> DropOldAsync(CancellationToken cancel = default)
    {
        if (!await ExistsAsync(Old)) return false;
        await database.DropCollectionAsync(Old, cancel);
        return true;
    }
}

/// <summary>Whether two stored values are the same: numbers by value, objects field by field in any order.</summary>
public static class BsonValues
{
    public static bool AreEqual(BsonValue a, BsonValue b)
    {
        if (a.IsNumeric && b.IsNumeric) return a.ToDouble().Equals(b.ToDouble());
        if (a.IsBsonDocument && b.IsBsonDocument)
        {
            var left = a.AsBsonDocument;
            var right = b.AsBsonDocument;
            if (left.ElementCount != right.ElementCount) return false;
            foreach (var element in left)
                if (!right.TryGetValue(element.Name, out var other) || !AreEqual(element.Value, other)) return false;
            return true;
        }
        if (a.IsBsonArray && b.IsBsonArray)
        {
            var left = a.AsBsonArray;
            var right = b.AsBsonArray;
            if (left.Count != right.Count) return false;
            for (var i = 0; i < left.Count; i++)
                if (!AreEqual(left[i], right[i])) return false;
            return true;
        }
        return a.Equals(b);
    }
}

public static class Format
{
    public static string Bytes(long bytes) => $"{bytes / (1024.0 * 1024 * 1024):N1} GB";
}
