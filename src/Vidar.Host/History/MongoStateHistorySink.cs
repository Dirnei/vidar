using MongoDB.Driver;

namespace Vidar.Host.History;

/// <summary>
/// Writes recorded values to the <c>stateHistory</c> collection. Every entry carries
/// <c>Expires: true</c> except those of a capability declared as kept forever; the retention
/// index (<see cref="StateHistoryRetention"/>) only sees entries with that marker.
/// </summary>
public sealed class MongoStateHistorySink : IStateHistorySink
{
    private readonly IMongoCollection<StateHistoryDocument> _collection;

    public MongoStateHistorySink(IMongoDatabase database)
    {
        _collection = database.GetCollection<StateHistoryDocument>(StateHistoryRetention.Collection);
    }

    public Task RecordAsync(RecordedValue value) =>
        _collection.InsertOneAsync(new StateHistoryDocument
        {
            DeviceId = value.DeviceId,
            Capability = value.Capability,
            Value = value.Value,
            Timestamp = value.Timestamp,
            Expires = value.KeepForever ? null : true,
        });
}

/// <summary>
/// A state-history entry as it is written. Read back as <see cref="Vidar.Core.Model.StateHistoryEntry"/>,
/// which ignores the marker.
/// </summary>
public sealed class StateHistoryDocument
{
    public Guid DeviceId { get; init; }
    public required string Capability { get; init; }
    public object? Value { get; init; }
    public DateTime Timestamp { get; init; }
    // true or absent, never false: the retention index matches on true.
    public bool? Expires { get; init; }
}
