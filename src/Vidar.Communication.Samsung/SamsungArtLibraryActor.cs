using System.Text.Json;
using Akka.Actor;
using Akka.Event;
using Vidar.Core.Messages;

namespace Vidar.Communication.Samsung;

/// <summary>What the picture actor needs of the art-channel socket: whether it is usable, and
/// a way to put a frame on it. The device actor owns the socket itself.</summary>
public interface ISamsungArtChannel
{
    bool IsOpen { get; }
    Task SendAsync(string json);
}

// The pictures of one Frame: which one is shown (capability art_picture) and the device's art
// resources - the picture list, thumbnails, upload, delete (see DeviceResourceRequest). A child of
// SamsungTvDeviceActor, which owns the art-channel socket and hands this actor the channel, every
// frame the TV sends on it and a tick per poll. Nothing here touches a socket on the actor thread:
// sends and file transfers run detached and come back as messages.
//
// Resources:
//   GET    art/pictures          the pictures on the TV, the shown one and the panel resolution
//   GET    art/thumbnails/{id}   a picture's thumbnail (JPEG)
//   POST   art/pictures          store a JPEG or PNG; answers 201 { "id" }
//   DELETE art/pictures/{id}     remove an uploaded picture
public sealed class SamsungArtLibraryActor : ReceiveActor, IWithTimers
{
    public ITimerScheduler Timers { get; set; } = null!;

    public const string PictureCapability = "art_picture";

    // ── Messages from the device actor ──────────────────────────────────────
    public sealed record ChannelOpened(ISamsungArtChannel Channel);
    public sealed class ChannelClosed { public static readonly ChannelClosed Instance = new(); }
    public sealed record Frame(string Json);
    public sealed class Poll { public static readonly Poll Instance = new(); }
    public sealed record PanelResolution(int Width, int Height);

    // ── Internal ────────────────────────────────────────────────────────────
    private sealed record RequestTimedOut(string RequestId);
    private sealed record ThumbnailsRead(string RequestId, Dictionary<string, byte[]> Files);
    private sealed record TransferFailed(string RequestId, string Reason);
    private sealed class FileSent { public static readonly FileSent Instance = new(); }

    private abstract record Pending;
    private sealed record PendingList(IActorRef ReplyTo) : Pending;
    private sealed record PendingThumbnails(IReadOnlyList<string> Ids, bool Retried = false) : Pending;
    private sealed record PendingUpload(IActorRef ReplyTo, byte[] Data, string FileType) : Pending;
    private sealed record PendingDelete(IActorRef ReplyTo, string ContentId) : Pending;

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ThumbnailTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan TransferTimeout = TimeSpan.FromSeconds(45);
    // A picture's thumbnail never changes while the picture exists.
    private const int ThumbnailMaxAgeSeconds = 24 * 60 * 60;
    // The shown picture is reported when it changes, and again after this many polls so a state
    // the platform lost comes back without writing a history entry every ten seconds.
    private const int RepeatAfterPolls = 30;
    private const int MaxThumbnailBatch = 60;

    private readonly ILoggingAdapter _log = Context.GetLogger();
    private readonly string _name;
    private readonly string _host;
    private readonly Guid _deviceId;
    private readonly IActorRef? _shardProxy;
    private readonly ISamsungArtTransfer _transfer;

    private ISamsungArtChannel? _channel;
    private readonly Dictionary<string, Pending> _pending = new();
    private string? _current;
    private int _pollsSinceReport;
    private (int Width, int Height) _resolution;

    private readonly Dictionary<string, byte[]> _thumbnails = new();
    private readonly HashSet<string> _withoutThumbnail = new();
    private readonly HashSet<string> _known = new();
    private readonly List<(string Id, IActorRef ReplyTo)> _thumbnailWaiters = new();
    private string? _thumbnailRequest;
    private string? _uploadRequest;

    public static Props Props(string name, string host, Guid deviceId, IActorRef? shardProxy,
        ISamsungArtTransfer? transfer = null) =>
        Akka.Actor.Props.Create(() => new SamsungArtLibraryActor(name, host, deviceId, shardProxy, transfer));

    public SamsungArtLibraryActor(string name, string host, Guid deviceId, IActorRef? shardProxy,
        ISamsungArtTransfer? transfer)
    {
        _name = name;
        _host = host;
        _deviceId = deviceId;
        _shardProxy = shardProxy;
        _transfer = transfer ?? SamsungArtTransfer.Instance;

        Receive<ChannelOpened>(m =>
        {
            FailAll(503, "The connection to the TV was reopened");
            _channel = m.Channel;
            _pollsSinceReport = RepeatAfterPolls; // report the shown picture afresh
            AskCurrent();
        });

        Receive<ChannelClosed>(_ =>
        {
            _channel = null;
            FailAll(503, "The connection to the TV's art mode was lost");
        });

        Receive<PanelResolution>(m => _resolution = (m.Width, m.Height));

        Receive<Poll>(_ =>
        {
            _pollsSinceReport++;
            AskCurrent();
        });

        Receive<Frame>(m =>
        {
            if (SamsungArtContent.Parse(m.Json) is { } e) OnArtEvent(e);
        });

        Receive<DeviceCommand>(cmd =>
        {
            if (cmd.CapabilityKey != PictureCapability) return;
            if (!cmd.Value.TryGetText(out var contentId) || string.IsNullOrWhiteSpace(contentId)) return;
            if (!Send(SamsungArtContent.SelectRequest(NewId(), contentId.Trim()), "select picture"))
                _log.Warning("Samsung TV {Name}: picture requested but the art channel is closed", _name);
        });

        Receive<DeviceResourceRequest>(OnResource);

        Receive<RequestTimedOut>(m =>
        {
            if (!_pending.Remove(m.RequestId, out var pending)) return;
            _log.Warning("Samsung TV {Name}: no answer to an art request ({Kind})", _name, pending.GetType().Name);
            Fail(m.RequestId, pending, 504, "The TV did not answer in time");
        });

        Receive<ThumbnailsRead>(m =>
        {
            if (!_pending.Remove(m.RequestId, out var pending) || pending is not PendingThumbnails asked) return;
            Timers.Cancel(m.RequestId);
            _thumbnailRequest = null;
            foreach (var (id, data) in m.Files)
                if (data.Length > 0) _thumbnails[id] = data;
            // Asked for and not delivered: the TV has none. Remembered until the list changes.
            foreach (var id in asked.Ids)
                if (!_thumbnails.ContainsKey(id)) _withoutThumbnail.Add(id);
            AnswerThumbnailWaiters();
            FetchMissingThumbnails();
        });

        Receive<TransferFailed>(m =>
        {
            if (!_pending.Remove(m.RequestId, out var pending)) return;
            Timers.Cancel(m.RequestId);
            _log.Warning("Samsung TV {Name}: file transfer failed ({Reason})", _name, m.Reason);
            // The TV now and then drops a thumbnail socket while it is being opened (seen right
            // after an upload). Asking again gets a new socket; whoever waits keeps waiting.
            if (pending is PendingThumbnails { Retried: false })
            {
                _thumbnailRequest = null;
                if (FetchMissingThumbnails(retry: true)) return;
            }
            Fail(m.RequestId, pending, 502, "The file transfer with the TV failed");
        });

        Receive<FileSent>(_ => { }); // the TV confirms a stored picture on the channel
    }

    // ── Resources ───────────────────────────────────────────────────────────

    private void OnResource(DeviceResourceRequest request)
    {
        var segments = request.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2 || segments[0] != "art")
        {
            Sender.Tell(DeviceResourceResult.Error(404, "This device has no such resource"));
            return;
        }

        var method = request.Method.ToUpperInvariant();
        switch (segments[1], segments.Length, method)
        {
            case ("pictures", 2, "GET"): ListPictures(); break;
            case ("pictures", 2, "POST"): Upload(request.Body); break;
            case ("pictures", 3, "DELETE"): Delete(segments[2]); break;
            case ("thumbnails", 3, "GET"): Thumbnail(segments[2]); break;
            case ("pictures" or "thumbnails", 2 or 3, _):
                Sender.Tell(DeviceResourceResult.Error(405, $"{method} is not possible here"));
                break;
            default:
                Sender.Tell(DeviceResourceResult.Error(404, "This device has no such resource"));
                break;
        }
    }

    private void ListPictures()
    {
        var id = NewId();
        if (!SendOrRefuse(SamsungArtContent.ContentListRequest(id), "list pictures")) return;
        Expect(id, new PendingList(Sender), RequestTimeout);
    }

    private void Thumbnail(string contentId)
    {
        if (_thumbnails.TryGetValue(contentId, out var cached))
        {
            Sender.Tell(new DeviceResourceResult(200, cached, "image/jpeg", MaxAgeSeconds: ThumbnailMaxAgeSeconds));
            return;
        }
        if (_withoutThumbnail.Contains(contentId))
        {
            Sender.Tell(DeviceResourceResult.Error(404, "The TV has no thumbnail for this picture"));
            return;
        }
        if (_channel is not { IsOpen: true })
        {
            Sender.Tell(Unavailable());
            return;
        }
        _thumbnailWaiters.Add((contentId, Sender));
        FetchMissingThumbnails();
    }

    private void Upload(byte[]? body)
    {
        if (body is null || SamsungArtContent.FileTypeOf(body) is not { } fileType)
        {
            Sender.Tell(DeviceResourceResult.Error(415, "Only JPEG and PNG pictures can be stored on the TV"));
            return;
        }
        if (_uploadRequest is not null)
        {
            Sender.Tell(DeviceResourceResult.Error(409, "Another picture is being uploaded"));
            return;
        }
        var id = NewId();
        if (!SendOrRefuse(SamsungArtContent.UploadRequest(id, fileType, body.Length, DateTime.Now, NewConnectionId()),
                "upload picture")) return;
        _uploadRequest = id;
        Expect(id, new PendingUpload(Sender, body, fileType), TransferTimeout);
    }

    private void Delete(string contentId)
    {
        // Only what a user uploaded. Preinstalled and art-store pictures are not ours to remove.
        if (!SamsungArtContent.IsUploaded(contentId))
        {
            Sender.Tell(DeviceResourceResult.Error(403, "Only uploaded pictures can be deleted"));
            return;
        }
        var id = NewId();
        if (!SendOrRefuse(SamsungArtContent.DeleteRequest(id, [contentId]), "delete picture")) return;
        Expect(id, new PendingDelete(Sender, contentId), RequestTimeout);
    }

    // ── What the TV says ────────────────────────────────────────────────────

    private void OnArtEvent(ArtEvent e)
    {
        switch (e)
        {
            case ArtCurrent current:
                SetCurrent(current.ContentId);
                break;

            case ArtContentList list:
                RememberPictures(list.Pictures);
                // Older firmware answers without the request id: the answer then goes to whoever
                // has waited longest.
                var listId = list.RequestId is not null && _pending.ContainsKey(list.RequestId)
                    ? list.RequestId
                    : _pending.FirstOrDefault(kv => kv.Value is PendingList).Key;
                if (listId is not null && Take(listId) is PendingList asked)
                    asked.ReplyTo.Tell(DeviceResourceResult.Json(PicturesJson(list.Pictures)));
                FetchMissingThumbnails();
                break;

            case ArtTransferReady ready when ready.RequestId is not null
                && _pending.TryGetValue(ready.RequestId, out var waiting):
                StartTransfer(ready.RequestId, waiting, ready.Connection);
                break;

            case ArtImageAdded added:
                // Answered to us (request id), or - on firmware that only pushes - the next
                // picture added while our upload is the one in flight.
                var uploadId = added.RequestId is not null && _pending.ContainsKey(added.RequestId)
                    ? added.RequestId
                    : added.RequestId is null ? _uploadRequest : null;
                if (uploadId is not null && Take(uploadId) is PendingUpload upload)
                {
                    _uploadRequest = null;
                    _known.Add(added.ContentId);
                    _log.Info("Samsung TV {Name}: stored picture {ContentId}", _name, added.ContentId);
                    upload.ReplyTo.Tell(DeviceResourceResult.Json(
                        JsonSerializer.Serialize(new Dictionary<string, string> { ["id"] = added.ContentId }), 201));
                }
                break;

            case ArtImagesDeleted deleted:
                foreach (var id in deleted.ContentIds)
                {
                    _thumbnails.Remove(id);
                    _withoutThumbnail.Remove(id);
                    _known.Remove(id);
                }
                if (deleted.RequestId is not null && Take(deleted.RequestId) is PendingDelete removal)
                    removal.ReplyTo.Tell(deleted.ContentIds.Contains(removal.ContentId)
                        ? new DeviceResourceResult(204)
                        : DeviceResourceResult.Error(502, "The TV did not delete the picture"));
                break;

            case ArtError error when error.RequestId is not null:
                if (_pending.Remove(error.RequestId, out var failed))
                {
                    Timers.Cancel(error.RequestId);
                    _log.Warning("Samsung TV {Name}: art request refused (error {Code})", _name, error.Code);
                    Fail(error.RequestId, failed, 502, $"The TV refused the request (error {error.Code})");
                }
                break;
        }
    }

    private void StartTransfer(string requestId, Pending pending, ArtConnection connection)
    {
        var self = Self;
        var host = _host;
        var transfer = _transfer;
        switch (pending)
        {
            case PendingThumbnails:
                Detached(async () =>
                {
                    using var limit = new CancellationTokenSource(RequestTimeout);
                    return (object)new ThumbnailsRead(requestId, await transfer.ReadFilesAsync(host, connection, limit.Token));
                }, requestId, self);
                break;

            case PendingUpload upload:
                Detached(async () =>
                {
                    using var limit = new CancellationTokenSource(TransferTimeout);
                    await transfer.SendFileAsync(host, connection, upload.Data, upload.FileType, limit.Token);
                    return (object)FileSent.Instance;
                }, requestId, self);
                break;
        }
    }

    // Runs socket work off the actor thread; its outcome comes back as a message.
    private static void Detached(Func<Task<object>> work, string requestId, IActorRef self) =>
        Task.Run(work).PipeTo(self, failure: ex => new TransferFailed(requestId, ex.GetBaseException().Message));

    // ── Shown picture ───────────────────────────────────────────────────────

    private void AskCurrent() => Send(SamsungArtContent.CurrentRequest(NewId()), "current picture");

    private void SetCurrent(string contentId)
    {
        if (contentId == _current && _pollsSinceReport < RepeatAfterPolls) return;
        if (contentId != _current)
            _log.Info("Samsung TV {Name} shows picture {ContentId}", _name, contentId);
        _current = contentId;
        _pollsSinceReport = 0;
        _shardProxy?.Tell(new DeviceStateUpdate(_deviceId, PictureCapability, contentId));
    }

    // ── Thumbnails ──────────────────────────────────────────────────────────

    private void RememberPictures(IReadOnlyList<ArtPicture> pictures)
    {
        _known.Clear();
        foreach (var p in pictures) _known.Add(p.Id);
        foreach (var id in _thumbnails.Keys.Where(id => !_known.Contains(id)).ToList()) _thumbnails.Remove(id);
        _withoutThumbnail.RemoveWhere(id => !_known.Contains(id));
    }

    // One request for everything missing: the pictures of the last list and whatever is being
    // waited for. The TV delivers them over one socket.
    private bool FetchMissingThumbnails(bool retry = false)
    {
        if (_thumbnailRequest is not null || _channel is not { IsOpen: true }) return false;
        var missing = _thumbnailWaiters.Select(w => w.Id).Concat(_known)
            .Where(id => !_thumbnails.ContainsKey(id) && !_withoutThumbnail.Contains(id))
            .Distinct().Take(MaxThumbnailBatch).ToList();
        if (missing.Count == 0) return false;

        var id = NewId();
        if (!Send(SamsungArtContent.ThumbnailsRequest(id, missing, NewConnectionId()), "thumbnails")) return false;
        _thumbnailRequest = id;
        Expect(id, new PendingThumbnails(missing, retry), ThumbnailTimeout);
        return true;
    }

    private void AnswerThumbnailWaiters()
    {
        foreach (var waiter in _thumbnailWaiters.ToList())
        {
            if (_thumbnails.TryGetValue(waiter.Id, out var data))
                waiter.ReplyTo.Tell(new DeviceResourceResult(200, data, "image/jpeg", MaxAgeSeconds: ThumbnailMaxAgeSeconds));
            else if (_withoutThumbnail.Contains(waiter.Id))
                waiter.ReplyTo.Tell(DeviceResourceResult.Error(404, "The TV has no thumbnail for this picture"));
            else
                continue; // asked after the running request left: served by the next one
            _thumbnailWaiters.Remove(waiter);
        }
    }

    // ── Plumbing ────────────────────────────────────────────────────────────

    private string PicturesJson(IReadOnlyList<ArtPicture> pictures) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["current"] = _current,
            ["width"] = _resolution.Width,
            ["height"] = _resolution.Height,
            ["pictures"] = pictures.Select(p => new Dictionary<string, object>
            {
                ["id"] = p.Id,
                ["width"] = p.Width,
                ["height"] = p.Height,
                ["date"] = p.Date,
                ["uploaded"] = p.Uploaded,
                ["favourite"] = p.Favourite,
            }).ToList(),
        });

    private void Expect(string requestId, Pending pending, TimeSpan timeout)
    {
        _pending[requestId] = pending;
        Timers.StartSingleTimer(requestId, new RequestTimedOut(requestId), timeout);
    }

    private Pending? Take(string requestId)
    {
        if (!_pending.Remove(requestId, out var pending)) return null;
        Timers.Cancel(requestId);
        return pending;
    }

    // Tells whoever waits on a request that it will not be answered. The request is already
    // out of _pending.
    private void Fail(string requestId, Pending pending, int status, string message)
    {
        var result = DeviceResourceResult.Error(status, message);
        switch (pending)
        {
            case PendingList list: list.ReplyTo.Tell(result); break;
            case PendingDelete delete: delete.ReplyTo.Tell(result); break;
            case PendingUpload upload:
                if (_uploadRequest == requestId) _uploadRequest = null;
                upload.ReplyTo.Tell(result);
                break;
            case PendingThumbnails:
                if (_thumbnailRequest == requestId) _thumbnailRequest = null;
                foreach (var waiter in _thumbnailWaiters) waiter.ReplyTo.Tell(result);
                _thumbnailWaiters.Clear();
                break;
        }
    }

    private void FailAll(int status, string message)
    {
        foreach (var (requestId, pending) in _pending.ToList())
        {
            _pending.Remove(requestId);
            Timers.Cancel(requestId);
            Fail(requestId, pending, status, message);
        }
        var result = DeviceResourceResult.Error(status, message);
        foreach (var waiter in _thumbnailWaiters) waiter.ReplyTo.Tell(result);
        _thumbnailWaiters.Clear();
        _thumbnailRequest = null;
        _uploadRequest = null;
    }

    private bool SendOrRefuse(string json, string what)
    {
        if (Send(json, what)) return true;
        Sender.Tell(Unavailable());
        return false;
    }

    private static DeviceResourceResult Unavailable() =>
        DeviceResourceResult.Error(503, "The TV's art mode cannot be reached right now");

    private bool Send(string json, string what)
    {
        var channel = _channel;
        if (channel is not { IsOpen: true }) return false;
        var log = _log;
        var name = _name;
        Task sending;
        try { sending = channel.SendAsync(json); }
        catch (Exception ex) { sending = Task.FromException(ex); }
        sending.ContinueWith(t =>
        {
            if (t.IsFaulted)
                log.Warning(t.Exception!.GetBaseException(), "Samsung TV {Name}: {What} could not be sent", name, what);
        }, TaskScheduler.Default);
        return true;
    }

    private static string NewId() => Guid.NewGuid().ToString();

    // The TV wants a number per file socket; any will do.
    private static long NewConnectionId() => Random.Shared.NextInt64(0, 4L * 1024 * 1024 * 1024);
}
