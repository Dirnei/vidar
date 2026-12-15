using MongoDB.Bson;
using MongoDB.Driver;

namespace Vidar.Host.History;

/// <summary>
/// How long state-history entries are kept: a TTL index on <c>Timestamp</c> that covers only
/// entries marked <c>Expires: true</c>. Because it is on the report time, a changed period also
/// applies to the entries already there.
/// </summary>
public static class StateHistoryRetention
{
    public const string Collection = "stateHistory";
    public const string IndexName = "Timestamp_expires";
    public const string Variable = "VIDAR_STATE_HISTORY_RETENTION_DAYS";
    public const int DefaultDays = 30;

    // Building the index on a collection this large takes time and disk space the host may not
    // have; the index is created once the collection has been replaced by a small one.
    public const long MaxDocumentsForIndexBuild = 10_000_000;

    public enum Outcome { Unchanged, Created, Changed, Dropped, Off, SkippedTooLarge }

    /// <summary>The retention period in days from the environment: default 30, 0 = keep forever.</summary>
    public static int DaysFromEnvironment(ILogger? log = null)
    {
        var raw = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrWhiteSpace(raw)) return DefaultDays;
        if (int.TryParse(raw, out var days) && days >= 0) return days;
        log?.LogWarning("{Variable}={Value} is not a number of days (0 or more); using {Default}",
            Variable, raw, DefaultDays);
        return DefaultDays;
    }

    /// <summary>Makes the index match <paramref name="days"/>: creates, changes or drops it.</summary>
    public static async Task<Outcome> EnsureAsync(
        IMongoDatabase database, int days, ILogger? log = null, long maxDocumentsForIndexBuild = MaxDocumentsForIndexBuild)
    {
        var collection = database.GetCollection<BsonDocument>(Collection);
        var existing = (await (await collection.Indexes.ListAsync()).ToListAsync())
            .FirstOrDefault(i => i["name"].AsString == IndexName);

        if (days <= 0)
        {
            if (existing is null) return Outcome.Off;
            await collection.Indexes.DropOneAsync(IndexName);
            log?.LogInformation("State history retention is off: dropped the expiry index");
            return Outcome.Dropped;
        }

        var seconds = (long)TimeSpan.FromDays(days).TotalSeconds;
        if (existing is not null)
        {
            if (existing.TryGetValue("expireAfterSeconds", out var current) && current.ToInt64() == seconds)
                return Outcome.Unchanged;
            // collMod changes the period in place; nothing is rebuilt.
            await database.RunCommandAsync<BsonDocument>(new BsonDocument
            {
                { "collMod", Collection },
                { "index", new BsonDocument { { "name", IndexName }, { "expireAfterSeconds", seconds } } },
            });
            log?.LogInformation("State history retention changed to {Days} days", days);
            return Outcome.Changed;
        }

        var count = await collection.EstimatedDocumentCountAsync();
        if (count >= maxDocumentsForIndexBuild)
        {
            log?.LogWarning(
                "State history holds {Count} entries: the expiry index is not built on a collection this large, " +
                "so nothing expires yet. It is created once the collection has been replaced (history cleanup tool).",
                count);
            return Outcome.SkippedTooLarge;
        }

        await collection.Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(
            new BsonDocument("Timestamp", 1),
            new CreateIndexOptions<BsonDocument>
            {
                Name = IndexName,
                ExpireAfter = TimeSpan.FromSeconds(seconds),
                PartialFilterExpression = new BsonDocument("Expires", true),
            }));
        log?.LogInformation("State history entries expire after {Days} days", days);
        return Outcome.Created;
    }
}
