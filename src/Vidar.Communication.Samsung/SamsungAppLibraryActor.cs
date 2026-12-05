using System.Text.Json;
using Akka.Actor;
using Akka.Event;
using Vidar.Core.Messages;

namespace Vidar.Communication.Samsung;

// The apps of one TV as its device page shows them: the list the TV reports and the apps' icons,
// served as resources of the device (see DeviceResourceRequest). A child of SamsungTvDeviceActor,
// which owns the remote-control socket and hands this actor the channel, every frame the TV sends
// on it and the result of the REST probe (the fallback for a TV that does not answer the list
// request). Launching is not here: it is a command, handled by the device actor.
//
// Icons are the app makers' trademarks. They are passed through from the TV at run time and kept
// in this actor's memory only - never written to a file, the database or device state.
//
// Resources:
//   GET apps                          the apps to offer, in the owner's order (see SamsungAppLayout)
//   GET apps/icons/{appId}            an app's icon, not kept by the browser
//   GET apps/icons/{appId}/{version}  the same; kept by the browser when the version is the icon's
public sealed class SamsungAppLibraryActor : ReceiveActor, IWithTimers
{
    public ITimerScheduler Timers { get; set; } = null!;

    // ── Messages from the device actor ──────────────────────────────────────
    public sealed record ChannelOpened(ISamsungArtChannel Channel);
    public sealed class ChannelClosed { public static readonly ChannelClosed Instance = new(); }
    public sealed record Frame(string Json);
    public sealed record Probed(IReadOnlyList<(int Index, string Name, string AppId)> Installed);
    /// <summary>How the owner arranged this TV's apps; sent by the bridge, which stores it.</summary>
    public sealed record LayoutChanged(SamsungAppLayout Layout);

    // ── Internal ────────────────────────────────────────────────────────────
    private sealed class ListTimedOut { public static readonly ListTimedOut Instance = new(); }
    private sealed record IconTimedOut(string IconPath);
    private sealed record CachedIcon(byte[] Data, string ContentType, string Version);

    public static readonly TimeSpan DefaultAnswerTimeout = TimeSpan.FromSeconds(10);
    // The list is read again when the page asks and it is older than this...
    private static readonly TimeSpan ListMaxAge = TimeSpan.FromMinutes(5);
    // ...and a TV that gave none is not asked more often than this.
    private static readonly TimeSpan ListRetryAfter = TimeSpan.FromSeconds(30);
    // An icon's address carries its content version, so the browser may keep it for long.
    private const int IconMaxAgeSeconds = 30 * 24 * 60 * 60;
    public const int MaxIcons = 300;
    public const int MaxIconBytes = 512 * 1024;
    private const int MaxIconRequestsInFlight = 4;

    private readonly ILoggingAdapter _log = Context.GetLogger();
    private readonly string _name;
    private readonly IReadOnlyList<SamsungApp> _extras;
    private readonly TimeSpan _answerTimeout;

    private ISamsungArtChannel? _channel;
    private bool _ready;         // the TV said ms.channel.connect on the current socket
    private bool _listPending;
    private long? _listAskedAt;  // Environment.TickCount64
    private long _listReadAt;
    private IReadOnlyList<SamsungInstalledApp>? _tvList;
    private IReadOnlyList<(int Index, string Name, string AppId)>? _probed;
    private SamsungAppLayout _layout = SamsungAppLayout.Empty;

    private readonly Dictionary<string, CachedIcon> _icons = new();           // by icon path
    private readonly HashSet<string> _withoutIcon = new();
    private readonly Dictionary<string, List<(IActorRef ReplyTo, string? Version)>> _iconWaiters = new();
    private readonly Queue<string> _iconQueue = new();
    private readonly HashSet<string> _iconsInFlight = new();

    public static Props Props(string name, string? extraApps, TimeSpan? answerTimeout = null) =>
        Akka.Actor.Props.Create(() => new SamsungAppLibraryActor(name, extraApps, answerTimeout));

    public SamsungAppLibraryActor(string name, string? extraApps, TimeSpan? answerTimeout)
    {
        _name = name;
        _extras = SamsungAppCatalog.ParseExtra(extraApps);
        _answerTimeout = answerTimeout ?? DefaultAnswerTimeout;

        Receive<ChannelOpened>(m =>
        {
            DropRequests(503, "The connection to the TV was reopened");
            _channel = m.Channel;
            // The TV's greeting may have been handed over before the channel itself.
            if (_ready) AskList();
        });

        Receive<ChannelClosed>(_ =>
        {
            _channel = null;
            _ready = false;
            DropRequests(503, "The connection to the TV was lost");
        });

        Receive<Probed>(m => _probed = m.Installed);
        Receive<LayoutChanged>(m => _layout = m.Layout);

        Receive<Frame>(m =>
        {
            switch (SamsungInstalledApps.Parse(m.Json))
            {
                case SamsungChannelReady:
                    _ready = true;
                    AskList();
                    break;
                case SamsungAppList list:
                    OnList(list.Apps);
                    break;
                case SamsungAppIcon icon:
                    OnIcon(icon);
                    break;
            }
        });

        Receive<ListTimedOut>(_ =>
        {
            if (!_listPending) return;
            _listPending = false;
            _log.Info("Samsung TV {Name} did not answer the installed-app request; offering {Fallback}",
                _name, _tvList is not null ? "the last list it gave" : "the built-in and extra apps");
        });

        Receive<IconTimedOut>(m =>
        {
            if (!_iconsInFlight.Remove(m.IconPath)) return;
            AnswerWaiters(m.IconPath, DeviceResourceResult.Error(504, "The TV did not deliver the icon in time"));
            PumpIcons();
        });

        Receive<DeviceResourceRequest>(OnResource);
    }

    // ── Resources ───────────────────────────────────────────────────────────

    private void OnResource(DeviceResourceRequest request)
    {
        var segments = request.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments[0] != "apps"
            || (segments.Length > 1 && (segments[1] != "icons" || segments.Length is < 3 or > 4)))
        {
            Sender.Tell(DeviceResourceResult.Error(404, "This device has no such resource"));
            return;
        }
        if (!string.Equals(request.Method, "GET", StringComparison.OrdinalIgnoreCase))
        {
            Sender.Tell(DeviceResourceResult.Error(405, $"{request.Method.ToUpperInvariant()} is not possible here"));
            return;
        }

        if (segments.Length == 1) ListApps();
        else Icon(segments[2], segments.Length == 4 ? segments[3] : null);
    }

    private void ListApps()
    {
        var now = Environment.TickCount64;
        var due = _tvList is null
            ? _listAskedAt is not { } asked || now - asked > ListRetryAfter.TotalMilliseconds
            : now - _listReadAt > ListMaxAge.TotalMilliseconds;
        if (due) AskList();

        Sender.Tell(DeviceResourceResult.Json(JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["source"] = _tvList is not null ? "tv" : _probed is not null ? "probe" : "builtin",
            // Without a list yet, an answer may be seconds away: the page reads again.
            ["refreshing"] = _listPending && _tvList is null,
            ["apps"] = _layout.Arrange(Entries()).Select(a => (e: a.Entry, a.UserHidden)).Select(a => new Dictionary<string, object?>
            {
                ["id"] = a.e.Id,
                ["name"] = a.e.Name,
                ["option"] = a.e.Option,
                ["hidden"] = a.e.Hidden,          // the TV cannot launch it from here
                ["userHidden"] = a.UserHidden,    // the owner does not want to see it
                // The icon's version once it is known, "" while it still has to be fetched.
                ["icon"] = a.e.IconPath is null || _withoutIcon.Contains(a.e.IconPath) ? null
                    : _icons.TryGetValue(a.e.IconPath, out var cached) ? cached.Version : "",
            }).ToList(),
        })));
    }

    private void Icon(string appId, string? version)
    {
        // The asker names an app, never a path: the path is the one the TV itself listed.
        var path = _tvList?.FirstOrDefault(a => a.AppId == appId)?.IconPath;
        if (path is null || _withoutIcon.Contains(path))
        {
            Sender.Tell(DeviceResourceResult.Error(404, "The TV has no icon for this app"));
            return;
        }
        if (_icons.TryGetValue(path, out var cached))
        {
            Sender.Tell(IconResult(cached, version));
            return;
        }
        if (_channel is not { IsOpen: true })
        {
            Sender.Tell(DeviceResourceResult.Error(503, "The TV cannot be reached right now"));
            return;
        }

        if (!_iconWaiters.TryGetValue(path, out var waiters)) _iconWaiters[path] = waiters = new();
        waiters.Add((Sender, version));
        if (!_iconsInFlight.Contains(path) && !_iconQueue.Contains(path)) _iconQueue.Enqueue(path);
        PumpIcons();
    }

    // Kept by the browser only under the address that names this very content.
    private static DeviceResourceResult IconResult(CachedIcon icon, string? askedVersion) =>
        new(200, icon.Data, icon.ContentType,
            MaxAgeSeconds: askedVersion == icon.Version ? IconMaxAgeSeconds : 0);

    // ── What the TV says ────────────────────────────────────────────────────

    private void AskList()
    {
        if (_listPending) return;
        if (!Send(SamsungInstalledApps.ListRequest(), "installed-app request")) return;
        _listPending = true;
        _listAskedAt = Environment.TickCount64;
        Timers.StartSingleTimer("list", ListTimedOut.Instance, _answerTimeout);
    }

    // Taken whenever it arrives, also after the timeout: a late list is still the TV's list.
    private void OnList(IReadOnlyList<SamsungInstalledApp> apps)
    {
        _listPending = false;
        Timers.Cancel("list");
        if (apps.Count == 0) return; // no list is not "no apps": the fallback stays

        if (_tvList is null || _tvList.Count != apps.Count)
            _log.Info("Samsung TV {Name} lists {Count} installed apps", _name, apps.Count);
        _tvList = apps;
        _listReadAt = Environment.TickCount64;

        var paths = apps.Where(a => a.IconPath is not null).Select(a => a.IconPath!).ToHashSet();
        foreach (var gone in _icons.Keys.Where(p => !paths.Contains(p)).ToList()) _icons.Remove(gone);
        _withoutIcon.RemoveWhere(p => !paths.Contains(p));
    }

    private void OnIcon(SamsungAppIcon icon)
    {
        if (!_iconsInFlight.Remove(icon.IconPath)) return; // not asked for (any more)
        Timers.Cancel(TimerKey(icon.IconPath));

        var type = icon.Image.Length <= MaxIconBytes ? SamsungInstalledApps.ImageType(icon.Image) : null;
        if (type is null)
        {
            _withoutIcon.Add(icon.IconPath);
            AnswerWaiters(icon.IconPath, DeviceResourceResult.Error(502, "The TV delivered no usable icon"));
        }
        else
        {
            if (_icons.Count >= MaxIcons) _icons.Remove(_icons.Keys.First());
            var cached = new CachedIcon(icon.Image, type, SamsungInstalledApps.ContentVersion(icon.Image));
            _icons[icon.IconPath] = cached;
            if (_iconWaiters.Remove(icon.IconPath, out var waiters))
                foreach (var (replyTo, version) in waiters) replyTo.Tell(IconResult(cached, version));
        }
        PumpIcons();
    }

    // A few at a time: a page asks for every icon at once and the TV is a small computer.
    private void PumpIcons()
    {
        while (_iconsInFlight.Count < MaxIconRequestsInFlight && _iconQueue.TryDequeue(out var path))
        {
            if (!Send(SamsungInstalledApps.IconRequest(path), "icon request"))
            {
                AnswerWaiters(path, DeviceResourceResult.Error(503, "The TV cannot be reached right now"));
                continue;
            }
            _iconsInFlight.Add(path);
            Timers.StartSingleTimer(TimerKey(path), new IconTimedOut(path), _answerTimeout);
        }
    }

    // ── Plumbing ────────────────────────────────────────────────────────────

    private IReadOnlyList<SamsungAppEntry> Entries() => SamsungInstalledApps.Merge(_tvList, _probed, _extras);

    private static string TimerKey(string iconPath) => "icon:" + iconPath;

    private void AnswerWaiters(string iconPath, DeviceResourceResult result)
    {
        if (!_iconWaiters.Remove(iconPath, out var waiters)) return;
        foreach (var (replyTo, _) in waiters) replyTo.Tell(result);
    }

    // Nothing asked on a socket is answered on the next one.
    private void DropRequests(int status, string message)
    {
        _listPending = false;
        Timers.Cancel("list");
        foreach (var path in _iconsInFlight) Timers.Cancel(TimerKey(path));
        _iconsInFlight.Clear();
        _iconQueue.Clear();
        var result = DeviceResourceResult.Error(status, message);
        foreach (var waiters in _iconWaiters.Values)
            foreach (var (replyTo, _) in waiters) replyTo.Tell(result);
        _iconWaiters.Clear();
    }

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
}
