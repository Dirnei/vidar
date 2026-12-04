namespace Vidar.Core.Model;

/// <summary>
/// Standard labels an integration puts into a discovered device's metadata (and that are kept in
/// the device's settings on accept) to say which room of the external system the device sits in.
/// The platform lists these rooms per integration and lets the user map them to Vidar rooms.
/// </summary>
public static class ExternalRoomLabels
{
    /// <summary>The external system's id of the room.</summary>
    public const string RoomId = "externalRoomId";

    /// <summary>The room's name on the external system.</summary>
    public const string RoomName = "externalRoomName";

    /// <summary>Which instance of the external system the room belongs to (e.g. a controller's serial).</summary>
    public const string Scope = "externalScope";
}
