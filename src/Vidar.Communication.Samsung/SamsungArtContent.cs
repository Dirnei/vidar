using System.Globalization;
using System.Text.Json;

namespace Vidar.Communication.Samsung;

/// <summary>One picture stored on a Frame. <paramref name="Uploaded"/> pictures are the user's
/// own (ids <c>MY_F…</c>) and the only ones that may be deleted.</summary>
public sealed record ArtPicture(string Id, int Width, int Height, string Date, bool Uploaded, bool Favourite);

/// <summary>Where the TV expects (or offers) a file: a one-off socket on the TV itself. The
/// address the TV names is deliberately not kept: the socket is opened to the configured host.</summary>
public sealed record ArtConnection(int Port, string Key, bool Secured);

public abstract record ArtEvent;
/// <summary>Answer to <c>get_content_list</c>, one entry per picture.</summary>
public sealed record ArtContentList(string? RequestId, IReadOnlyList<ArtPicture> Pictures) : ArtEvent;
/// <summary>The picture being shown: answer to <c>get_current_artwork</c> or <c>select_image</c>,
/// or the <c>image_selected</c> push.</summary>
public sealed record ArtCurrent(string ContentId) : ArtEvent;
/// <summary>The TV opened a file socket for a thumbnail request or an upload.</summary>
public sealed record ArtTransferReady(string? RequestId, ArtConnection Connection) : ArtEvent;
/// <summary>A picture was stored. With a request id it is the answer to our own upload.</summary>
public sealed record ArtImageAdded(string? RequestId, string ContentId) : ArtEvent;
/// <summary>Pictures were removed. With a request id it is the answer to our own request.</summary>
public sealed record ArtImagesDeleted(string? RequestId, IReadOnlyList<string> ContentIds) : ArtEvent;
public sealed record ArtError(string? RequestId, string Code) : ArtEvent;

/// <summary>
/// The picture part of the Frame's art channel (art API 4 and later; verified on 5.0.0.0): the
/// request frames and the parsing of what the TV answers and pushes. Pure and unit-tested; the
/// sockets live elsewhere. Art mode on/off stays in <see cref="SamsungArtMode"/>.
/// </summary>
public static class SamsungArtContent
{
    /// <summary>Ids of pictures a user uploaded. Everything else (preinstalled, art store) is
    /// not ours to delete.</summary>
    public const string UploadedPrefix = "MY_F";
    private const string FavouriteCategory = "MY-C0004";

    public static bool IsUploaded(string contentId) =>
        contentId.StartsWith(UploadedPrefix, StringComparison.Ordinal);

    // ── Requests ────────────────────────────────────────────────────────────

    /// <summary>An art-channel request. The TV correlates by <c>request_id</c> and echoes it;
    /// <c>id</c> carries the same value because older answers echo that one instead.</summary>
    public static string Request(string request, string requestId, Dictionary<string, object?>? extra = null)
    {
        var inner = new Dictionary<string, object?>
        {
            ["request"] = request,
            ["id"] = requestId,
            ["request_id"] = requestId,
        };
        if (extra is not null)
            foreach (var (key, value) in extra) inner[key] = value;

        return JsonSerializer.Serialize(new
        {
            method = "ms.channel.emit",
            @params = new { @event = "art_app_request", to = "host", data = JsonSerializer.Serialize(inner) },
        });
    }

    public static string ContentListRequest(string requestId) =>
        Request("get_content_list", requestId, new() { ["category"] = null });

    public static string CurrentRequest(string requestId) => Request("get_current_artwork", requestId);

    public static string SelectRequest(string requestId, string contentId) =>
        Request("select_image", requestId, new() { ["category_id"] = null, ["content_id"] = contentId, ["show"] = true });

    public static string ThumbnailsRequest(string requestId, IEnumerable<string> contentIds, long connectionId) =>
        Request("get_thumbnail_list", requestId, new()
        {
            ["content_id_list"] = IdList(contentIds),
            ["conn_info"] = ConnInfo(requestId, connectionId),
        });

    /// <param name="fileType"><c>jpg</c> or <c>png</c>.</param>
    public static string UploadRequest(string requestId, string fileType, int fileSize, DateTime now, long connectionId) =>
        Request("send_image", requestId, new()
        {
            ["file_type"] = fileType,
            ["file_size"] = fileSize,
            ["image_date"] = now.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture),
            ["matte_id"] = "none",
            ["portrait_matte_id"] = "none",
            ["conn_info"] = ConnInfo(requestId, connectionId),
        });

    public static string DeleteRequest(string requestId, IEnumerable<string> contentIds) =>
        Request("delete_image_list", requestId, new() { ["content_id_list"] = IdList(contentIds) });

    private static List<Dictionary<string, string>> IdList(IEnumerable<string> contentIds) =>
        contentIds.Select(id => new Dictionary<string, string> { ["content_id"] = id }).ToList();

    private static Dictionary<string, object?> ConnInfo(string requestId, long connectionId) => new()
    {
        ["d2d_mode"] = "socket",
        ["connection_id"] = connectionId,
        ["id"] = requestId,
    };

    /// <summary>What picture a file starts as, judged by its first bytes: <c>jpg</c>, <c>png</c>
    /// or null for anything else.</summary>
    public static string? FileTypeOf(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return "jpg";
        if (data.Length >= 8 && data[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
            return "png";
        return null;
    }

    // ── Answers and pushes ──────────────────────────────────────────────────

    /// <summary>Reads one frame of the art channel. Null for anything that is not about pictures
    /// (art mode status, channel events, malformed frames).</summary>
    public static ArtEvent? Parse(string frameJson)
    {
        try
        {
            using var frame = JsonDocument.Parse(frameJson);
            var root = frame.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("event", out var ev) || ev.GetString() != "d2d_service_message"
                || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.String)
                return null;

            using var inner = JsonDocument.Parse(data.GetString()!);
            var p = inner.RootElement;
            if (p.ValueKind != JsonValueKind.Object) return null;

            var requestId = Str(p, "request_id");
            switch (Str(p, "event"))
            {
                case "get_content_list":
                    return Embedded(p, "content_list") is { } list
                        ? new ArtContentList(requestId, MergePictures(list))
                        : null;

                case "get_current_artwork":
                case "select_image":
                case "image_selected":
                    return Str(p, "content_id") is { Length: > 0 } shown ? new ArtCurrent(shown) : null;

                case "get_thumbnail_list":
                case "ready_to_use":
                    return Connection(p) is { } connection ? new ArtTransferReady(requestId, connection) : null;

                case "send_image":
                    return Str(p, "content_id") is { Length: > 0 } stored ? new ArtImageAdded(requestId, stored) : null;
                case "image_added":
                    return Str(p, "content_id") is { Length: > 0 } added ? new ArtImageAdded(null, added) : null;

                case "delete_image_list":
                    return new ArtImagesDeleted(requestId, Embedded(p, "content_id_list") is { } ids ? Ids(ids) : []);
                case "image_deleted":
                    return Str(p, "content_id") is { Length: > 0 } gone ? new ArtImagesDeleted(null, [gone]) : null;

                case "error":
                    return new ArtError(requestId, Str(p, "error_code") ?? "unknown");

                default:
                    return null;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    // The TV lists a picture once per category it is in (my photos, favourites, recent). One
    // entry per picture, in the order of first appearance.
    private static List<ArtPicture> MergePictures(JsonElement list)
    {
        var order = new List<string>();
        var byId = new Dictionary<string, ArtPicture>();
        if (list.ValueKind != JsonValueKind.Array) return [];
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Str(item, "content_id") is not { Length: > 0 } id) continue;
            var favourite = Str(item, "category_id") == FavouriteCategory;
            if (byId.TryGetValue(id, out var known))
            {
                if (favourite && !known.Favourite) byId[id] = known with { Favourite = true };
                continue;
            }
            order.Add(id);
            byId[id] = new ArtPicture(id, Int(item, "width"), Int(item, "height"),
                Str(item, "image_date") ?? "", IsUploaded(id), favourite);
        }
        return order.Select(id => byId[id]).ToList();
    }

    private static List<string> Ids(JsonElement list) =>
        list.ValueKind != JsonValueKind.Array
            ? []
            : list.EnumerateArray()
                .Select(e => e.ValueKind == JsonValueKind.Object ? Str(e, "content_id") : null)
                .Where(id => !string.IsNullOrEmpty(id)).Select(id => id!).ToList();

    private static ArtConnection? Connection(JsonElement p)
    {
        if (Embedded(p, "conn_info") is not { ValueKind: JsonValueKind.Object } c) return null;
        var port = Int(c, "port");
        if (port is <= 0 or > 65535) return null;
        var secured = c.TryGetProperty("secured", out var s)
            && (s.ValueKind == JsonValueKind.True
                || (s.ValueKind == JsonValueKind.String && string.Equals(s.GetString(), "true", StringComparison.OrdinalIgnoreCase)));
        return new ArtConnection(port, Str(c, "key") ?? "", secured);
    }

    // Several members are JSON documents written as a string; some firmwares send them inline.
    private static JsonElement? Embedded(JsonElement p, string name)
    {
        if (!p.TryGetProperty(name, out var e)) return null;
        if (e.ValueKind != JsonValueKind.String) return e.Clone();
        using var doc = JsonDocument.Parse(e.GetString()!);
        return doc.RootElement.Clone();
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // Numbers arrive as numbers in the content list and as strings elsewhere.
    private static int Int(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)) return n;
        return v.ValueKind == JsonValueKind.String
            && int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0;
    }
}
