using System.Text.Json;
using Vidar.Communication.Samsung;

namespace Vidar.Communication.Samsung.Tests;

// The frames below are what a 2023 Frame (art API 5.0.0.0) answered, shortened.
public class SamsungArtContentTests
{
    /// <summary>An art-channel frame as the TV sends it: the payload is a JSON string in "data".</summary>
    internal static string Frame(string innerJson) =>
        JsonSerializer.Serialize(new { @event = "d2d_service_message", data = innerJson });

    private static JsonElement Inner(string requestFrame)
    {
        using var doc = JsonDocument.Parse(requestFrame);
        var root = doc.RootElement;
        Assert.Equal("ms.channel.emit", root.GetProperty("method").GetString());
        var p = root.GetProperty("params");
        Assert.Equal("art_app_request", p.GetProperty("event").GetString());
        Assert.Equal("host", p.GetProperty("to").GetString());
        return JsonDocument.Parse(p.GetProperty("data").GetString()!).RootElement.Clone();
    }

    // ── Requests ────────────────────────────────────────────────────────────

    [Fact]
    public void Requests_carry_the_same_uuid_as_id_and_request_id()
    {
        var inner = Inner(SamsungArtContent.ContentListRequest("r-1"));

        Assert.Equal("get_content_list", inner.GetProperty("request").GetString());
        Assert.Equal("r-1", inner.GetProperty("id").GetString());
        Assert.Equal("r-1", inner.GetProperty("request_id").GetString());
        Assert.Equal(JsonValueKind.Null, inner.GetProperty("category").ValueKind);
    }

    [Fact]
    public void SelectRequest_shows_the_picture()
    {
        var inner = Inner(SamsungArtContent.SelectRequest("r-2", "MY_F0010"));

        Assert.Equal("select_image", inner.GetProperty("request").GetString());
        Assert.Equal("MY_F0010", inner.GetProperty("content_id").GetString());
        Assert.True(inner.GetProperty("show").GetBoolean());
    }

    [Fact]
    public void ThumbnailsRequest_lists_ids_and_asks_for_a_socket()
    {
        var inner = Inner(SamsungArtContent.ThumbnailsRequest("r-3", ["MY_F0010", "SAM-F0222"], 42));

        Assert.Equal("get_thumbnail_list", inner.GetProperty("request").GetString());
        Assert.Equal(["MY_F0010", "SAM-F0222"],
            inner.GetProperty("content_id_list").EnumerateArray().Select(e => e.GetProperty("content_id").GetString()));
        var conn = inner.GetProperty("conn_info");
        Assert.Equal("socket", conn.GetProperty("d2d_mode").GetString());
        Assert.Equal(42, conn.GetProperty("connection_id").GetInt64());
        Assert.Equal("r-3", conn.GetProperty("id").GetString());
    }

    [Fact]
    public void UploadRequest_describes_the_file()
    {
        var inner = Inner(SamsungArtContent.UploadRequest("r-4", "jpg", 48433, new DateTime(2026, 12, 5, 9, 3, 7), 7));

        Assert.Equal("send_image", inner.GetProperty("request").GetString());
        Assert.Equal("jpg", inner.GetProperty("file_type").GetString());
        Assert.Equal(48433, inner.GetProperty("file_size").GetInt32());
        Assert.Equal("2026:12:05 09:03:07", inner.GetProperty("image_date").GetString());
        Assert.Equal("none", inner.GetProperty("matte_id").GetString());
        Assert.Equal("none", inner.GetProperty("portrait_matte_id").GetString());
        Assert.Equal("socket", inner.GetProperty("conn_info").GetProperty("d2d_mode").GetString());
    }

    [Fact]
    public void DeleteRequest_lists_the_ids()
    {
        var inner = Inner(SamsungArtContent.DeleteRequest("r-5", ["MY_F0013"]));

        Assert.Equal("delete_image_list", inner.GetProperty("request").GetString());
        Assert.Equal("MY_F0013", inner.GetProperty("content_id_list")[0].GetProperty("content_id").GetString());
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00 }, "jpg")]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 }, "png")]
    [InlineData(new byte[] { 0x47, 0x49, 0x46, 0x38 }, null)]
    [InlineData(new byte[] { }, null)]
    public void FileTypeOf_knows_jpeg_and_png_only(byte[] data, string? expected) =>
        Assert.Equal(expected, SamsungArtContent.FileTypeOf(data));

    // ── Answers ─────────────────────────────────────────────────────────────

    internal const string ContentListAnswer = """
        {"event":"get_content_list","request_id":"r-1","content_list":"[{\"content_id\":\"MY_F0010\",\"category_id\":\"MY-C0008\",\"matte_id\":\"none\",\"width\":1920,\"height\":1080,\"image_date\":\"2026:11:02 10:00:00\",\"content_type\":\"mobile\"},{\"content_id\":\"SAM-F0222\",\"category_id\":\"MY-C0008\",\"width\":1920,\"height\":1080,\"image_date\":\"\",\"content_type\":\"preinstall\"},{\"content_id\":\"MY_F0010\",\"category_id\":\"MY-C0002\",\"width\":1920,\"height\":1080,\"image_date\":\"2026:11:02 10:00:00\",\"content_type\":\"mobile\"},{\"content_id\":\"MY_F0002\",\"category_id\":\"MY-C0002\",\"width\":1920,\"height\":1440,\"image_date\":\"2026:08:14 12:38:0\",\"content_type\":\"mobile\"},{\"content_id\":\"SAM-S10000039\",\"category_id\":\"MY-C0004\",\"width\":3840,\"height\":2160,\"image_date\":\"\",\"content_type\":\"server\"},{\"content_id\":\"SAM-F0222\",\"category_id\":\"MY-C0004\",\"width\":1920,\"height\":1080,\"image_date\":\"\",\"content_type\":\"preinstall\"}]"}
        """;

    [Fact]
    public void ContentList_has_one_entry_per_picture_in_order_of_first_appearance()
    {
        var list = Assert.IsType<ArtContentList>(SamsungArtContent.Parse(Frame(ContentListAnswer)));

        Assert.Equal("r-1", list.RequestId);
        Assert.Equal(["MY_F0010", "SAM-F0222", "MY_F0002", "SAM-S10000039"], list.Pictures.Select(p => p.Id));
        Assert.Equal(new ArtPicture("MY_F0010", 1920, 1080, "2026:11:02 10:00:00", Uploaded: true, Favourite: false),
            list.Pictures[0]);
        // Listed again under favourites: one entry, marked.
        Assert.Equal(new ArtPicture("SAM-F0222", 1920, 1080, "", Uploaded: false, Favourite: true), list.Pictures[1]);
        Assert.Equal((1920, 1440), (list.Pictures[2].Width, list.Pictures[2].Height));
        Assert.True(list.Pictures[3].Favourite);
    }

    [Theory]
    [InlineData("""{"event":"get_current_artwork","request_id":"r","content_id":"MY_F0010","category_id":"MY-C0002","content_type":"myphoto"}""")]
    [InlineData("""{"event":"select_image","request_id":"r","content_id":"MY_F0010","category_id":"","is_shown":"Yes"}""")]
    [InlineData("""{"event":"image_selected","content_id":"MY_F0010","matte_id":"none","is_shown":"Yes"}""")]
    public void Shown_picture_is_read_from_answer_and_push(string inner) =>
        Assert.Equal(new ArtCurrent("MY_F0010"), SamsungArtContent.Parse(Frame(inner)));

    [Theory]
    [InlineData("get_thumbnail_list")]
    [InlineData("ready_to_use")]
    public void Transfer_socket_is_read_from_the_embedded_connection_info(string @event)
    {
        var inner = "{\"event\":\"" + @event + "\",\"request_id\":\"r-3\",\"conn_info\":\"{\\\"event\\\":\\\"get_d2d_connection\\\",\\\"ip\\\":\\\"192.0.2.7\\\",\\\"port\\\":\\\"57030\\\",\\\"key\\\":\\\"4kxkuorr\\\",\\\"stat\\\":\\\"ok\\\",\\\"mode\\\":\\\"socket\\\",\\\"secured\\\":true}\"}";

        var ready = Assert.IsType<ArtTransferReady>(SamsungArtContent.Parse(Frame(inner)));

        Assert.Equal("r-3", ready.RequestId);
        Assert.Equal(new ArtConnection(57030, "4kxkuorr", Secured: true), ready.Connection);
    }

    [Fact]
    public void Upload_answer_carries_our_request_id_and_the_push_does_not()
    {
        var answer = """{"event":"send_image","request_id":"r-4","content_id":"MY_F0013","matte_id":"none","width":"1920","height":"1080"}""";
        var push = """{"event":"image_added","content_id":"MY_F0013","category_id":"MY-C0002","width":"1920","height":"1080"}""";

        Assert.Equal(new ArtImageAdded("r-4", "MY_F0013"), SamsungArtContent.Parse(Frame(answer)));
        Assert.Equal(new ArtImageAdded(null, "MY_F0013"), SamsungArtContent.Parse(Frame(push)));
    }

    [Fact]
    public void Delete_answer_and_push_name_the_removed_pictures()
    {
        var answer = """{"event":"delete_image_list","request_id":"r-5","content_id_list":"[\n  {\n    \"content_id\": \"MY_F0013\"\n  }\n]"}""";
        var push = """{"event":"image_deleted","content_id":"MY_F0013"}""";

        var deleted = Assert.IsType<ArtImagesDeleted>(SamsungArtContent.Parse(Frame(answer)));
        Assert.Equal("r-5", deleted.RequestId);
        Assert.Equal(["MY_F0013"], deleted.ContentIds);

        var pushed = Assert.IsType<ArtImagesDeleted>(SamsungArtContent.Parse(Frame(push)));
        Assert.Null(pushed.RequestId);
        Assert.Equal(["MY_F0013"], pushed.ContentIds);
    }

    [Fact]
    public void Error_names_the_request_and_the_code()
    {
        var inner = """{"event":"error","request_id":"r-9","error_code":"-1","request_data":"{}"}""";

        Assert.Equal(new ArtError("r-9", "-1"), SamsungArtContent.Parse(Frame(inner)));
    }

    [Theory]
    [InlineData("""{"event":"ms.channel.ready"}""")]
    [InlineData("""{"event":"d2d_service_message","data":"{\"event\":\"artmode_status\",\"value\":\"on\"}"}""")]
    [InlineData("""{"event":"d2d_service_message","data":"not json"}""")]
    [InlineData("""{"event":"d2d_service_message","data":"{\"event\":\"get_content_list\",\"content_list\":\"oops\"}"}""")]
    [InlineData("""{"event":"d2d_service_message","data":"{\"event\":\"ready_to_use\",\"conn_info\":\"{\\\"port\\\":\\\"0\\\"}\"}"}""")]
    [InlineData("garbage")]
    public void Anything_else_is_not_a_picture_event(string frame) =>
        Assert.Null(SamsungArtContent.Parse(frame));

    [Fact]
    public void Art_mode_parsing_is_untouched_by_picture_frames()
    {
        // The device actor hands every frame to both parsers.
        Assert.Null(SamsungArtMode.ParseArtMode(Frame(ContentListAnswer)));
        Assert.Null(SamsungArtMode.ParseArtMode(Frame("""{"event":"image_selected","content_id":"MY_F0010","is_shown":"Yes"}""")));
    }
}
