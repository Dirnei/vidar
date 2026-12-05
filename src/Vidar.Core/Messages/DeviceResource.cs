using Vidar.Core.Wire;
namespace Vidar.Core.Messages;

/// <summary>
/// Host → plugin: a request for the named resource <paramref name="Path"/> of one of the plugin's
/// devices: data that does not fit capability state or commands (an image, a list that is not
/// stored, an upload). <paramref name="Method"/> is <c>GET</c> (read), <c>POST</c> (add, with
/// <paramref name="Body"/>) or <c>DELETE</c> (remove). What a path means is the plugin's business;
/// the host only relays. The plugin answers the sender with a <see cref="DeviceResourceResult"/>.
/// A body travels as base64 inside one remoting frame, so the host caps it (see
/// DeviceResourceController.MaxBodyBytes).
/// </summary>
public sealed record DeviceResourceRequest(
    string NativeId,
    string Method,
    string Path,
    byte[]? Body = null,
    string? ContentType = null) : IVidarWire;

/// <summary>
/// A plugin's answer to a <see cref="DeviceResourceRequest"/>. <paramref name="Status"/> is the
/// HTTP status the host passes on (200, 201, 204, 404, …). <paramref name="Body"/> with its
/// <paramref name="ContentType"/> is the content; without a body <paramref name="Message"/> is
/// returned as text. <paramref name="MaxAgeSeconds"/> above zero lets the browser keep the
/// answer that long; zero means it is never kept.
/// </summary>
public sealed record DeviceResourceResult(
    int Status,
    byte[]? Body = null,
    string? ContentType = null,
    string? Message = null,
    int MaxAgeSeconds = 0) : IVidarWire
{
    public static DeviceResourceResult Error(int status, string message) => new(status, Message: message);

    public static DeviceResourceResult Json(string json, int status = 200) =>
        new(status, System.Text.Encoding.UTF8.GetBytes(json), "application/json");
}
