using Vidar.Core.Capabilities;

namespace Vidar.Host.History;

/// <summary>
/// One value the recording rules let through. <paramref name="Type"/> and <paramref name="Unit"/>
/// are the capability's, null for a key the device does not declare.
/// </summary>
public sealed record RecordedValue(
    Guid DeviceId,
    string Capability,
    string? Type,
    UnitType? Unit,
    object? Value,
    DateTime Timestamp,
    bool KeepForever);

/// <summary>
/// A destination of recorded values. Every registered sink gets every recorded value; one that
/// fails is logged and does not affect the others. Reading the history stays on
/// <see cref="Persistence.IHistoryRepository"/>.
/// </summary>
public interface IStateHistorySink
{
    Task RecordAsync(RecordedValue value);
}
