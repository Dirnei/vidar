using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Akka.Actor;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using Vidar.Communication.Samsung;
using Vidar.Core.Messages;
using static Vidar.Communication.Samsung.Tests.SamsungArtContentTests;

namespace Vidar.Communication.Samsung.Tests;

// The pictures of a Frame against a stand-in for the TV: a channel that records what is sent
// and a file transfer that delivers what the test says.
public sealed class SamsungArtLibraryActorTests : TestKit
{
    private sealed class FakeChannel : ISamsungArtChannel
    {
        public BlockingCollection<JsonElement> Sent { get; } = new();
        public bool IsOpen { get; set; } = true;

        public Task SendAsync(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var inner = doc.RootElement.GetProperty("params").GetProperty("data").GetString()!;
            Sent.Add(JsonDocument.Parse(inner).RootElement.Clone());
            return Task.CompletedTask;
        }

        /// <summary>The next request of that name the actor sent (others before it are skipped).</summary>
        public JsonElement Next(string request)
        {
            while (Sent.TryTake(out var sent, TimeSpan.FromSeconds(3)))
                if (sent.GetProperty("request").GetString() == request) return sent;
            throw new Xunit.Sdk.XunitException($"No '{request}' request was sent");
        }

        public void ExpectNone(string request)
        {
            while (Sent.TryTake(out var sent, TimeSpan.FromMilliseconds(300)))
                Assert.NotEqual(request, sent.GetProperty("request").GetString());
        }
    }

    private sealed class FakeTransfer : ISamsungArtTransfer
    {
        public Dictionary<string, byte[]> Files { get; set; } = new();
        public Exception? Failure { get; set; }
        public BlockingCollection<(string Host, ArtConnection Connection, byte[] Data, string FileType)> Uploads { get; } = new();
        public BlockingCollection<(string Host, ArtConnection Connection)> Reads { get; } = new();

        public Task<Dictionary<string, byte[]>> ReadFilesAsync(string host, ArtConnection connection, CancellationToken ct)
        {
            Reads.Add((host, connection));
            return Failure is null ? Task.FromResult(Files) : Task.FromException<Dictionary<string, byte[]>>(Failure);
        }

        public Task SendFileAsync(string host, ArtConnection connection, byte[] data, string fileType, CancellationToken ct)
        {
            Uploads.Add((host, connection, data, fileType));
            return Failure is null ? Task.CompletedTask : Task.FromException(Failure);
        }
    }

    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
    private readonly Guid _deviceId = Guid.NewGuid();
    private readonly FakeChannel _channel = new();
    private readonly FakeTransfer _transfer = new();
    private readonly TestProbe _twin;
    private readonly IActorRef _sut;

    public SamsungArtLibraryActorTests()
    {
        _twin = CreateTestProbe();
        _sut = Sys.ActorOf(SamsungArtLibraryActor.Props("Frame", "192.0.2.10", _deviceId, _twin, _transfer));
    }

    private void Open()
    {
        _sut.Tell(new SamsungArtLibraryActor.ChannelOpened(_channel));
        _channel.Next("get_current_artwork");
    }

    private void Tv(string innerJson) => _sut.Tell(new SamsungArtLibraryActor.Frame(Frame(innerJson)));

    private static string Id(JsonElement request) => request.GetProperty("request_id").GetString()!;

    private static string ReadyFrame(string @event, string requestId) =>
        "{\"event\":\"" + @event + "\",\"request_id\":\"" + requestId
        + "\",\"conn_info\":\"{\\\"ip\\\":\\\"203.0.113.9\\\",\\\"port\\\":\\\"57030\\\",\\\"key\\\":\\\"k3y\\\",\\\"secured\\\":true}\"}";

    private DeviceResourceRequest Get(string path) => new("dev1", "GET", path);

    // ── Shown picture ───────────────────────────────────────────────────────

    [Fact]
    public void Shown_picture_is_reported_when_it_changes_and_not_on_every_poll()
    {
        Open();
        Tv("""{"event":"get_current_artwork","request_id":"x","content_id":"MY_F0010"}""");

        var update = _twin.ExpectMsg<DeviceStateUpdate>();
        Assert.Equal((_deviceId, "art_picture"), (update.DeviceId, update.CapabilityKey));
        Assert.True(update.Value.TryGetText(out var shown));
        Assert.Equal("MY_F0010", shown);

        _sut.Tell(SamsungArtLibraryActor.Poll.Instance);
        _channel.Next("get_current_artwork");
        Tv("""{"event":"get_current_artwork","request_id":"y","content_id":"MY_F0010"}""");
        _twin.ExpectNoMsg(TimeSpan.FromMilliseconds(300));

        // Someone picked another picture on the TV: pushed without being asked.
        Tv("""{"event":"image_selected","content_id":"SAM-F0222","is_shown":"Yes"}""");
        Assert.True(_twin.ExpectMsg<DeviceStateUpdate>().Value.TryGetText(out shown));
        Assert.Equal("SAM-F0222", shown);
    }

    [Fact]
    public void Command_selects_and_shows_the_picture()
    {
        Open();

        _sut.Tell(new DeviceCommand(_deviceId, "samsung", "dev1", "art_picture", "MY_F0011"));

        var sent = _channel.Next("select_image");
        Assert.Equal("MY_F0011", sent.GetProperty("content_id").GetString());
        Assert.True(sent.GetProperty("show").GetBoolean());
    }

    [Fact]
    public void Command_without_a_picture_id_sends_nothing()
    {
        Open();

        _sut.Tell(new DeviceCommand(_deviceId, "samsung", "dev1", "art_picture", true));
        _sut.Tell(new DeviceCommand(_deviceId, "samsung", "dev1", "art_picture", " "));

        _channel.ExpectNone("select_image");
    }

    // ── Picture list ────────────────────────────────────────────────────────

    [Fact]
    public void List_is_asked_from_the_tv_and_answered_as_json_with_shown_picture_and_resolution()
    {
        Open();
        _sut.Tell(new SamsungArtLibraryActor.PanelResolution(1920, 1080));
        Tv("""{"event":"get_current_artwork","request_id":"x","content_id":"MY_F0010"}""");

        _sut.Tell(Get("art/pictures"), TestActor);
        var asked = _channel.Next("get_content_list");
        Tv(ContentListAnswer.Replace("r-1", Id(asked)));

        var result = ExpectMsg<DeviceResourceResult>();
        Assert.Equal((200, "application/json"), (result.Status, result.ContentType));
        using var doc = JsonDocument.Parse(result.Body!);
        var root = doc.RootElement;
        Assert.Equal("MY_F0010", root.GetProperty("current").GetString());
        Assert.Equal((1920, 1080), (root.GetProperty("width").GetInt32(), root.GetProperty("height").GetInt32()));
        var pictures = root.GetProperty("pictures").EnumerateArray().ToList();
        Assert.Equal(["MY_F0010", "SAM-F0222", "MY_F0002", "SAM-S10000039"], pictures.Select(p => p.GetProperty("id").GetString()));
        Assert.True(pictures[0].GetProperty("uploaded").GetBoolean());
        Assert.False(pictures[1].GetProperty("uploaded").GetBoolean());
        Assert.True(pictures[1].GetProperty("favourite").GetBoolean());
    }

    [Fact]
    public void Without_an_open_channel_resources_are_unavailable()
    {
        _sut.Tell(Get("art/pictures"), TestActor);
        Assert.Equal(503, ExpectMsg<DeviceResourceResult>().Status);

        _sut.Tell(Get("art/thumbnails/MY_F0010"), TestActor);
        Assert.Equal(503, ExpectMsg<DeviceResourceResult>().Status);

        _sut.Tell(new DeviceResourceRequest("dev1", "POST", "art/pictures", Jpeg), TestActor);
        Assert.Equal(503, ExpectMsg<DeviceResourceResult>().Status);

        _sut.Tell(new DeviceResourceRequest("dev1", "DELETE", "art/pictures/MY_F0013"), TestActor);
        Assert.Equal(503, ExpectMsg<DeviceResourceResult>().Status);
    }

    [Fact]
    public void Channel_closing_answers_whoever_is_waiting()
    {
        Open();
        _sut.Tell(Get("art/pictures"), TestActor);
        _channel.Next("get_content_list");

        _sut.Tell(SamsungArtLibraryActor.ChannelClosed.Instance);

        Assert.Equal(503, ExpectMsg<DeviceResourceResult>().Status);
    }

    [Fact]
    public void Tv_error_answers_the_request_it_belongs_to()
    {
        Open();
        _sut.Tell(Get("art/pictures"), TestActor);
        var asked = _channel.Next("get_content_list");

        Tv("{\"event\":\"error\",\"request_id\":\"" + Id(asked) + "\",\"error_code\":\"-9\"}");

        var result = ExpectMsg<DeviceResourceResult>();
        Assert.Equal(502, result.Status);
        Assert.Contains("-9", result.Message);
    }

    [Theory]
    [InlineData("GET", "art")]
    [InlineData("GET", "art/unknown")]
    [InlineData("GET", "camera/1")]
    [InlineData("GET", "art/pictures/MY_F0010/extra")]
    public void Unknown_resources_are_not_found(string method, string path)
    {
        Open();
        _sut.Tell(new DeviceResourceRequest("dev1", method, path), TestActor);
        Assert.Equal(404, ExpectMsg<DeviceResourceResult>().Status);
    }

    [Theory]
    [InlineData("DELETE", "art/pictures")]
    [InlineData("POST", "art/thumbnails/MY_F0010")]
    [InlineData("GET", "art/pictures/MY_F0010")]
    public void Wrong_method_is_refused(string method, string path)
    {
        Open();
        _sut.Tell(new DeviceResourceRequest("dev1", method, path, Jpeg), TestActor);
        Assert.Equal(405, ExpectMsg<DeviceResourceResult>().Status);
    }

    // ── Thumbnails ──────────────────────────────────────────────────────────

    [Fact]
    public void Listing_fetches_all_thumbnails_in_one_request_and_serves_them_from_memory()
    {
        Open();
        var a = new byte[] { 0xFF, 0xD8, 1 };
        _transfer.Files = new() { ["MY_F0010"] = a, ["SAM-F0222"] = [0xFF, 0xD8, 2], ["MY_F0002"] = [0xFF, 0xD8, 3] };

        _sut.Tell(Get("art/pictures"), TestActor);
        Tv(ContentListAnswer.Replace("r-1", Id(_channel.Next("get_content_list"))));
        ExpectMsg<DeviceResourceResult>();

        var asked = _channel.Next("get_thumbnail_list");
        Assert.Equal(["MY_F0010", "SAM-F0222", "MY_F0002", "SAM-S10000039"],
            asked.GetProperty("content_id_list").EnumerateArray().Select(e => e.GetProperty("content_id").GetString()));

        // A thumbnail asked for while the fetch runs waits for it.
        _sut.Tell(Get("art/thumbnails/MY_F0010"), TestActor);
        ExpectNoMsg(TimeSpan.FromMilliseconds(200));

        Tv(ReadyFrame("get_thumbnail_list", Id(asked)));

        var thumbnail = ExpectMsg<DeviceResourceResult>();
        Assert.Equal((200, "image/jpeg"), (thumbnail.Status, thumbnail.ContentType));
        Assert.Equal(a, thumbnail.Body);
        Assert.True(thumbnail.MaxAgeSeconds > 0);

        // The socket goes to the configured TV, never to the address in the answer.
        var read = _transfer.Reads.Take();
        Assert.Equal("192.0.2.10", read.Host);
        Assert.Equal(new ArtConnection(57030, "k3y", true), read.Connection);

        // Cached now; and the one the TV delivered nothing for is known to have none.
        _sut.Tell(Get("art/thumbnails/SAM-F0222"), TestActor);
        Assert.Equal(200, ExpectMsg<DeviceResourceResult>().Status);
        _sut.Tell(Get("art/thumbnails/SAM-S10000039"), TestActor);
        Assert.Equal(404, ExpectMsg<DeviceResourceResult>().Status);
        _channel.ExpectNone("get_thumbnail_list");
    }

    [Fact]
    public void A_single_thumbnail_is_fetched_on_demand()
    {
        Open();
        _transfer.Files = new() { ["MY_F0011"] = Jpeg };

        _sut.Tell(Get("art/thumbnails/MY_F0011"), TestActor);
        var asked = _channel.Next("get_thumbnail_list");
        Assert.Equal("MY_F0011", asked.GetProperty("content_id_list")[0].GetProperty("content_id").GetString());
        Tv(ReadyFrame("get_thumbnail_list", Id(asked)));

        Assert.Equal(Jpeg, ExpectMsg<DeviceResourceResult>().Body);
    }

    [Fact]
    public void A_failed_thumbnail_transfer_is_retried_once_before_the_waiters_are_told()
    {
        Open();
        _transfer.Failure = new IOException("connection reset");

        _sut.Tell(Get("art/thumbnails/MY_F0011"), TestActor);
        Tv(ReadyFrame("get_thumbnail_list", Id(_channel.Next("get_thumbnail_list"))));
        // First failure: asked again, nobody told yet.
        var again = _channel.Next("get_thumbnail_list");
        ExpectNoMsg(TimeSpan.FromMilliseconds(200));
        Tv(ReadyFrame("get_thumbnail_list", Id(again)));
        Assert.Equal(502, ExpectMsg<DeviceResourceResult>().Status);
        _channel.ExpectNone("get_thumbnail_list");

        _transfer.Failure = null;
        _transfer.Files = new() { ["MY_F0011"] = Jpeg };
        _sut.Tell(Get("art/thumbnails/MY_F0011"), TestActor);
        Tv(ReadyFrame("get_thumbnail_list", Id(_channel.Next("get_thumbnail_list"))));
        Assert.Equal(200, ExpectMsg<DeviceResourceResult>().Status);
    }

    [Fact]
    public void A_thumbnail_transfer_that_fails_once_still_serves_the_waiter()
    {
        Open();
        _transfer.Failure = new IOException("unexpected EOF");
        _sut.Tell(Get("art/thumbnails/MY_F0011"), TestActor);
        Tv(ReadyFrame("get_thumbnail_list", Id(_channel.Next("get_thumbnail_list"))));
        var again = _channel.Next("get_thumbnail_list");

        _transfer.Failure = null;
        _transfer.Files = new() { ["MY_F0011"] = Jpeg };
        Tv(ReadyFrame("get_thumbnail_list", Id(again)));

        Assert.Equal(Jpeg, ExpectMsg<DeviceResourceResult>().Body);
    }

    // ── Upload ──────────────────────────────────────────────────────────────

    [Fact]
    public void Upload_sends_the_file_to_the_socket_the_tv_opens_and_answers_with_the_new_id()
    {
        Open();

        _sut.Tell(new DeviceResourceRequest("dev1", "POST", "art/pictures", Jpeg, "image/jpeg"), TestActor);
        var asked = _channel.Next("send_image");
        Assert.Equal("jpg", asked.GetProperty("file_type").GetString());
        Assert.Equal(Jpeg.Length, asked.GetProperty("file_size").GetInt32());

        Tv(ReadyFrame("ready_to_use", Id(asked)));
        var upload = _transfer.Uploads.Take();
        Assert.Equal(("192.0.2.10", "jpg"), (upload.Host, upload.FileType));
        Assert.Equal("k3y", upload.Connection.Key);
        Assert.Equal(Jpeg, upload.Data);
        ExpectNoMsg(TimeSpan.FromMilliseconds(200)); // sent is not stored yet

        Tv("{\"event\":\"send_image\",\"request_id\":\"" + Id(asked) + "\",\"content_id\":\"MY_F0013\"}");

        var result = ExpectMsg<DeviceResourceResult>();
        Assert.Equal(201, result.Status);
        Assert.Equal("{\"id\":\"MY_F0013\"}", Encoding.UTF8.GetString(result.Body!));

        // The uncorrelated push that follows answers nobody.
        Tv("""{"event":"image_added","content_id":"MY_F0013"}""");
        ExpectNoMsg(TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public void Upload_is_confirmed_by_the_push_alone_on_firmware_without_a_correlated_answer()
    {
        Open();
        _sut.Tell(new DeviceResourceRequest("dev1", "POST", "art/pictures", Jpeg), TestActor);
        Tv(ReadyFrame("ready_to_use", Id(_channel.Next("send_image"))));
        _transfer.Uploads.Take();

        Tv("""{"event":"image_added","content_id":"MY_F0014"}""");

        Assert.Equal(201, ExpectMsg<DeviceResourceResult>().Status);
    }

    [Fact]
    public void Upload_of_something_that_is_no_picture_is_refused_without_asking_the_tv()
    {
        Open();

        _sut.Tell(new DeviceResourceRequest("dev1", "POST", "art/pictures", "<html>"u8.ToArray()), TestActor);
        Assert.Equal(415, ExpectMsg<DeviceResourceResult>().Status);
        _sut.Tell(new DeviceResourceRequest("dev1", "POST", "art/pictures"), TestActor);
        Assert.Equal(415, ExpectMsg<DeviceResourceResult>().Status);

        _channel.ExpectNone("send_image");
    }

    [Fact]
    public void One_upload_at_a_time_and_a_failed_one_frees_the_slot()
    {
        Open();
        _transfer.Failure = new IOException("broken pipe");
        var first = CreateTestProbe();

        _sut.Tell(new DeviceResourceRequest("dev1", "POST", "art/pictures", Jpeg), first);
        var asked = _channel.Next("send_image");
        _sut.Tell(new DeviceResourceRequest("dev1", "POST", "art/pictures", Jpeg), TestActor);
        Assert.Equal(409, ExpectMsg<DeviceResourceResult>().Status);

        Tv(ReadyFrame("ready_to_use", Id(asked)));
        Assert.Equal(502, first.ExpectMsg<DeviceResourceResult>().Status);

        _transfer.Failure = null;
        _sut.Tell(new DeviceResourceRequest("dev1", "POST", "art/pictures", Jpeg), TestActor);
        _channel.Next("send_image");
        ExpectNoMsg(TimeSpan.FromMilliseconds(200)); // accepted, in flight
    }

    // ── Delete ──────────────────────────────────────────────────────────────

    [Fact]
    public void Delete_removes_an_uploaded_picture()
    {
        Open();

        _sut.Tell(new DeviceResourceRequest("dev1", "DELETE", "art/pictures/MY_F0013"), TestActor);
        var asked = _channel.Next("delete_image_list");
        Assert.Equal("MY_F0013", asked.GetProperty("content_id_list")[0].GetProperty("content_id").GetString());
        Tv("{\"event\":\"delete_image_list\",\"request_id\":\"" + Id(asked)
           + "\",\"content_id_list\":\"[{\\\"content_id\\\":\\\"MY_F0013\\\"}]\"}");

        Assert.Equal(204, ExpectMsg<DeviceResourceResult>().Status);
    }

    [Theory]
    [InlineData("SAM-F0222")]
    [InlineData("SAM-S10000039")]
    [InlineData("anything")]
    public void Delete_of_a_picture_that_was_not_uploaded_is_refused_without_asking_the_tv(string contentId)
    {
        Open();

        _sut.Tell(new DeviceResourceRequest("dev1", "DELETE", $"art/pictures/{contentId}"), TestActor);

        Assert.Equal(403, ExpectMsg<DeviceResourceResult>().Status);
        _channel.ExpectNone("delete_image_list");
    }

    [Fact]
    public void Delete_the_tv_did_not_carry_out_is_an_error()
    {
        Open();
        _sut.Tell(new DeviceResourceRequest("dev1", "DELETE", "art/pictures/MY_F0013"), TestActor);
        var asked = _channel.Next("delete_image_list");

        Tv("{\"event\":\"delete_image_list\",\"request_id\":\"" + Id(asked) + "\",\"content_id_list\":\"[]\"}");

        Assert.Equal(502, ExpectMsg<DeviceResourceResult>().Status);
    }
}
