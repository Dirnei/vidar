using Akka.Actor;
using Akka.Event;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;

namespace Vidar.Communication.CalDav;

/// <summary>The bridge's intervals; tests shorten them.</summary>
public sealed record CalDavBridgeTimings(
    TimeSpan AnnounceDelay,
    TimeSpan DiscoveryInterval,
    TimeSpan RetryInterval,
    TimeSpan PollInterval)
{
    public static readonly CalDavBridgeTimings Default = new(
        // See RepeatAnnouncements: well past cluster settling.
        AnnounceDelay: TimeSpan.FromSeconds(20),
        DiscoveryInterval: TimeSpan.FromHours(1),
        RetryInterval: TimeSpan.FromMinutes(5),
        PollInterval: TimeSpan.FromMinutes(5));
}

// Any number of CalDAV accounts. "Add account" checks an address, a user name and a password
// against the server and stores them; every stored account can be edited and removed through
// actions of its own, which the manifest lists per account. Each account's event calendars are
// offered as discovered devices, again every hour so that a calendar added on the server turns up
// by itself. One CalDavCalendarActor per accepted calendar reads its events with the credentials
// of the account it was offered by.
//
// Read-only: nothing here writes to the server.
public sealed class CalDavBridgeActor : PluginActorBase
{
    protected override string PluginId => "caldav";

    // Plugin-owned setting: the accounts as a JSON array of { id, server, username, password }.
    // No manifest settings field describes it; it only changes through the account actions.
    public const string AccountsSetting = "accounts";

    // The single account of the first version, read once and replaced by AccountsSetting on the
    // next change. Also the keys of the account actions' inputs.
    public const string ServerSetting = "server";
    public const string UserSetting = "username";
    public const string PasswordSetting = "password";
    private const string LegacyAccountId = "first";

    public const string AddAccountAction = "add-account";
    public const string EditAccountPrefix = "edit-account-";
    public const string RemoveAccountPrefix = "remove-account-";

    /// <summary>Discovery metadata and device setting: the calendar's colour as <c>#RRGGBB</c>.</summary>
    public const string ColorMetadata = "color";
    /// <summary>Discovery metadata and device setting: the id of the account the calendar belongs to.</summary>
    public const string AccountMetadata = "account";

    private const int AnnounceRepeats = 3;

    private const string Description =
        "Calendars of CalDAV accounts (Nextcloud, iCloud, Fastmail, all-inkl, Radicale, Synology, …). Add an account to connect it; its calendars then appear in Setup.";
    private const string PasswordHelp =
        "Many providers (iCloud, Fastmail, Nextcloud with two-factor sign-in) need an app password instead of the account's password.";
    private const string ServerHelp =
        "The server's address, or the CalDAV address the provider names. Plain http is only accepted for a server in the home network.";

    /// <summary>The manifest for a set of stored accounts: one action to add, and per account one to
    /// edit (its address and user name filled in) and one to remove, shown as the account's row.</summary>
    // Lists are built with `new List<T> { ... }` on purpose: never a collection expression in a
    // cluster message (see PluginManifest).
    public static PluginManifest ManifestFor(IEnumerable<StoredCalDavAccount> accounts)
    {
        var actions = new List<PluginAction>
        {
            new(AddAccountAction, "Add account", PluginActionKind.General,
                new List<PluginField>
                {
                    new(ServerSetting, "Server address", Placeholder: "https://cloud.example.com", Required: true, Help: ServerHelp),
                    new(UserSetting, "User name", Placeholder: "User name or email", Required: true),
                    new(PasswordSetting, "Password", PluginFieldType.Password, Required: true, Help: PasswordHelp),
                },
                "Sign in to a CalDAV account. Vidar only reads the calendars. Many providers need an app password created in the account's security settings."),
        };
        foreach (var stored in accounts)
        {
            actions.Add(new PluginAction(EditAccountPrefix + stored.Id, "Edit", PluginActionKind.General,
                new List<PluginField>
                {
                    new(ServerSetting, "Server address", DefaultValue: stored.Account.Server.AbsoluteUri, Required: true, Help: ServerHelp),
                    new(UserSetting, "User name", DefaultValue: stored.Account.User, Required: true),
                    new(PasswordSetting, "Password", PluginFieldType.Password,
                        Help: "Leave empty to keep the stored password. " + PasswordHelp),
                },
                "Change this account's address, user name or password. The new data is checked against the server before it is stored.",
                Item: stored.Account.Label));
            actions.Add(new PluginAction(RemoveAccountPrefix + stored.Id, "Remove", PluginActionKind.General,
                new List<PluginField>(),
                "Forget this account. Its calendars stay as devices until they are deleted, but are no longer read.",
                Item: stored.Account.Label));
        }
        return new PluginManifest("CalDAV", "\U0001F4C5", Description, new List<PluginField>(), actions);
    }

    public static readonly PluginManifest ManifestDefinition = ManifestFor(new List<StoredCalDavAccount>());

    protected override PluginManifest Manifest => ManifestFor(_accounts.Select(a => a.Stored));

    public static Props Props(ICalDavClient client, TimeProvider clock, CalDavBridgeTimings? timings = null) =>
        Akka.Actor.Props.Create(() => new CalDavBridgeActor(client, clock, timings));

    private sealed record DiscoverTick(string AccountId);
    private sealed class AnnounceTick { public static readonly AnnounceTick Instance = new(); }
    private sealed record Discovered(StoredCalDavAccount Stored, IReadOnlyList<CalDavCalendar> Calendars);
    private sealed record DiscoveryFailed(StoredCalDavAccount Stored, CalDavException Error);
    // ReplacesId: the account an edit replaces, or null when one is added.
    private sealed record AccountChecked(StoredCalDavAccount Stored, string? ReplacesId,
        IReadOnlyList<CalDavCalendar>? Calendars, CalDavException? Error, IActorRef ReplyTo);

    private sealed class Accepted(Guid deviceId, IActorRef child, string? accountId)
    {
        public Guid DeviceId { get; } = deviceId;
        public IActorRef Child { get; } = child;
        /// <summary>The account named when the calendar was accepted, or null for one that names none.</summary>
        public string? AccountId { get; } = accountId;
        /// <summary>What the calendar's actor was last told to read with.</summary>
        public CalDavAccount? Configured { get; set; }
        public bool Told { get; set; }
    }

    private sealed class AccountState(StoredCalDavAccount stored)
    {
        public StoredCalDavAccount Stored { get; } = stored;
        public string Id => Stored.Id;
        public int? CalendarsOnServer { get; set; }
        public bool Discovering { get; set; }
        // Why the server is not answering as it should, or null. Set by whoever asked last (the
        // hourly discovery, a calendar's read), cleared by the first good answer.
        public (CalDavError Error, string Message)? Problem { get; set; }
    }

    private readonly ICalDavClient _client;
    private readonly TimeProvider _clock;
    private readonly CalDavBridgeTimings _timings;

    private readonly List<AccountState> _accounts = new();
    private readonly Dictionary<string, Accepted> _calendars = new();
    // Calendars announced as discovered: the id each was announced under, what was announced and
    // for which account, so an unchanged calendar is not published again every hour.
    private readonly Dictionary<string, (Guid Id, CalDavCalendar Calendar, string AccountId)> _announced = new();
    private int _announceRepeats;
    private int _childCounter;

    private bool _enabled = true;
    private bool _configured;
    private bool _checking;
    private (string Status, int Count, string? Error)? _publishedStatus;

    public CalDavBridgeActor(ICalDavClient client, TimeProvider clock, CalDavBridgeTimings? timings = null)
    {
        _client = client;
        _clock = clock;
        _timings = timings ?? CalDavBridgeTimings.Default;

        Receive<AccountChecked>(OnAccountChecked);
        Receive<DiscoverTick>(m => { if (Find(m.AccountId) is { } account) DiscoverCalendars(account); });
        Receive<Discovered>(OnDiscovered);
        Receive<DiscoveryFailed>(OnDiscoveryFailed);
        Receive<AnnounceTick>(_ => RepeatAnnouncements());

        Receive<CalDavCalendarActor.CalendarRead>(m =>
        {
            if (AccountOf(m.Url) is not { Problem: not null } account) return;
            ServerAnswers(account);
            UpdateStatus();
        });
        Receive<CalDavCalendarActor.CalendarFailed>(m =>
        {
            // One calendar that is gone from the server is that device's problem, not the account's.
            if (m.Error is not (CalDavError.Rejected or CalDavError.Unreachable)) return;
            if (AccountOf(m.Url) is not { } account) return;
            ServerFails(account, m.Error, m.Message);
            UpdateStatus();
        });

        // Calendars are read-only: there is nothing to command.
        Receive<DeviceCommand>(cmd => Log.Warning("A calendar takes no commands ({Key})", cmd.CapabilityKey));
    }

    protected override void PreStart()
    {
        base.PreStart();
        Timers.StartPeriodicTimer("announce", AnnounceTick.Instance, _timings.AnnounceDelay, _timings.AnnounceDelay);
    }

    // ── PluginActorBase overrides ───────────────────────────────────────────

    protected override void OnPluginRegistered(bool enabled, Dictionary<string, string> settings,
        List<RegisterDeviceForPolling> registrations) => ApplySettings(enabled, settings);

    protected override void OnConfigChanged(bool enabled, Dictionary<string, string> settings) =>
        ApplySettings(enabled, settings);

    private void ApplySettings(bool enabled, IReadOnlyDictionary<string, string> settings)
    {
        var first = !_configured || enabled != _enabled;
        _enabled = enabled;
        _configured = true;

        var stored = CalDavAccounts.From(settings, LegacyAccountId);
        if (first || !stored.SequenceEqual(_accounts.Select(a => a.Stored))) UseAccounts(stored, restart: first);
        UpdateStatus();
    }

    // Replaces the set of accounts. An account that is unchanged keeps what is known about it,
    // unless everything starts over (the first settings, or the integration switched on or off).
    private void UseAccounts(IReadOnlyList<StoredCalDavAccount> stored, bool restart = false)
    {
        var before = _accounts.ToDictionary(a => a.Id);
        var shown = _accounts.Select(a => (a.Id, a.Stored.Account.Server, a.Stored.Account.User)).ToList();

        _accounts.Clear();
        foreach (var account in stored)
        {
            var unchanged = before.Remove(account.Id, out var known) && known.Stored == account && !restart;
            var state = unchanged ? known! : new AccountState(account);
            _accounts.Add(state);
            if (unchanged) continue;
            Timers.Cancel(TimerOf(state.Id));
            if (!_enabled) continue;
            DiscoverCalendars(state);
            Timers.StartPeriodicTimer(TimerOf(state.Id), new DiscoverTick(state.Id), _timings.DiscoveryInterval, _timings.DiscoveryInterval);
        }
        foreach (var removed in before.Keys)
        {
            Timers.Cancel(TimerOf(removed));
            foreach (var url in _announced.Where(a => a.Value.AccountId == removed).Select(a => a.Key).ToList())
                _announced.Remove(url);
        }

        foreach (var (url, calendar) in _calendars) Configure(url, calendar);
        if (!shown.SequenceEqual(_accounts.Select(a => (a.Id, a.Stored.Account.Server, a.Stored.Account.User))))
            AnnounceManifest();
    }

    private static string TimerOf(string accountId) => $"discover-{accountId}";

    private AccountState? Find(string? accountId) => _accounts.FirstOrDefault(a => a.Id == accountId);

    // The account a calendar is read with: the one it was offered by, or, for a calendar that
    // names none or names one that is gone, the first account on the calendar's server.
    private AccountState? AccountOf(string url) =>
        _calendars.TryGetValue(url, out var calendar) ? AccountOf(url, calendar.AccountId) : null;

    private AccountState? AccountOf(string url, string? accountId)
    {
        if (Find(accountId) is { } named) return named;
        return Uri.TryCreate(url, UriKind.Absolute, out var address)
            ? _accounts.FirstOrDefault(a => a.Stored.Account.Server.Host.Equals(address.Host, StringComparison.OrdinalIgnoreCase))
            : null;
    }

    private void Configure(string url, Accepted calendar)
    {
        var account = _enabled ? AccountOf(url, calendar.AccountId)?.Stored.Account : null;
        if (calendar.Told && calendar.Configured == account) return;
        calendar.Told = true;
        calendar.Configured = account;
        calendar.Child.Tell(new CalDavCalendarActor.Configure(account));
    }

    protected override void OnDeviceRegistered(Guid deviceId, string nativeId, RegisterDeviceForPolling registration)
    {
        if (_calendars.TryGetValue(nativeId, out var known))
        {
            if (known.DeviceId == deviceId) return;
            Context.Stop(known.Child);
        }
        var name = registration.Settings.GetValueOrDefault("name", nativeId);
        var child = Context.ActorOf(
            CalDavCalendarActor.Props(new CalDavCalendarConfig(nativeId, deviceId, name), _client, _clock, _timings.PollInterval),
            $"calendar-{++_childCounter}");
        var accepted = new Accepted(deviceId, child, registration.Settings.GetValueOrDefault(AccountMetadata));
        _calendars[nativeId] = accepted;
        _announced.Remove(nativeId);
        // At a start the registrations arrive before the settings; ApplySettings then tells the
        // calendars their account.
        if (!_configured) return;
        Configure(nativeId, accepted);
        UpdateStatus();
    }

    protected override void OnAction(InvokePluginAction action)
    {
        if (action.ActionId == AddAccountAction) CheckAccount(action, replaces: null);
        else if (action.ActionId.StartsWith(EditAccountPrefix, StringComparison.Ordinal))
            WithAccount(action.ActionId[EditAccountPrefix.Length..], account => CheckAccount(action, account));
        else if (action.ActionId.StartsWith(RemoveAccountPrefix, StringComparison.Ordinal))
            WithAccount(action.ActionId[RemoveAccountPrefix.Length..], RemoveAccount);
        else base.OnAction(action);
    }

    private void WithAccount(string accountId, Action<AccountState> then)
    {
        if (Find(accountId) is { } account) then(account);
        else Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "This account does not exist any more. Reload the page."));
    }

    // A calendar's resources are served by its own actor, which answers the asker directly.
    protected override void OnDeviceResource(DeviceResourceRequest request)
    {
        if (_calendars.TryGetValue(request.NativeId, out var calendar)) calendar.Child.Forward(request);
        else Sender.Tell(DeviceResourceResult.Error(404, "This calendar is not set up"));
    }

    // ── Adding, editing and removing an account ─────────────────────────────

    private static bool Same(CalDavAccount account, Uri server, string user) =>
        account.Server == server && account.User.Equals(user, StringComparison.OrdinalIgnoreCase);

    // The whole chain to the calendars is walked before anything is stored, so the asker gets the
    // real outcome. Input values are never logged.
    private void CheckAccount(InvokePluginAction action, AccountState? replaces)
    {
        if (!CalDavAddress.TryParse(action.Values.GetValueOrDefault(ServerSetting), out var server, out var addressError))
        {
            Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, addressError));
            return;
        }
        var user = action.Values.GetValueOrDefault(UserSetting, "").Trim();
        var password = action.Values.GetValueOrDefault(PasswordSetting, "");
        // An edit that leaves the password empty keeps the stored one.
        if (password.Length == 0 && replaces is not null) password = replaces.Stored.Account.Password;
        if (user.Length == 0 || password.Length == 0)
        {
            Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "The user name and the password are required"));
            return;
        }
        if (_checking)
        {
            Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, "Another account is being checked right now"));
            return;
        }

        var account = new CalDavAccount(server, user, password);
        // Adding an account that is stored already (same server and user) updates that one.
        replaces ??= _accounts.FirstOrDefault(a => Same(a.Stored.Account, server, user));
        if (_accounts.Any(a => a != replaces && Same(a.Stored.Account, server, user)))
        {
            Sender.Tell(new PluginActionResult(PluginActionOutcome.Error, $"{account.Label} is stored as another account already"));
            return;
        }

        _checking = true;
        var stored = new StoredCalDavAccount(replaces?.Id ?? CalDavAccounts.NewId(_accounts.Select(a => a.Id)), account);
        var replacesId = replaces?.Id;
        var replyTo = Sender;
        _client.DiscoverAsync(account).PipeTo(Self,
            success: calendars => new AccountChecked(stored, replacesId, calendars, null, replyTo),
            failure: ex => new AccountChecked(stored, replacesId, null, AsCalDavError(ex), replyTo));
    }

    private void OnAccountChecked(AccountChecked m)
    {
        _checking = false;
        if (m.Calendars is not { } calendars)
        {
            Log.Warning("CalDAV sign-in failed: {Reason}", m.Error!.Message);
            m.ReplyTo.Tell(new PluginActionResult(PluginActionOutcome.Error, m.Error.Error switch
            {
                CalDavError.Rejected =>
                    "The server rejected the sign-in. Check the user name and the password; many providers need an app password.",
                CalDavError.NoCalendars => "No calendars were found at that address.",
                CalDavError.Unreachable => $"The server could not be reached: {m.Error.Message}.",
                _ => $"The sign-in could not be checked: {m.Error.Message}.",
            }));
            return;
        }

        var accounts = _accounts.Select(a => a.Stored).ToList();
        var at = accounts.FindIndex(a => a.Id == m.Stored.Id);
        if (at >= 0) accounts[at] = m.Stored;
        else if (m.ReplacesId is null) accounts.Add(m.Stored);
        else
        {
            // Removed while its edit was being checked.
            m.ReplyTo.Tell(new PluginActionResult(PluginActionOutcome.Error, "This account does not exist any more. Reload the page."));
            return;
        }

        // Stored by the host, which answers with the new settings; they are the ones in use
        // already, so that answer changes nothing, unless the integration was switched off:
        // an account that was just entered is meant to be used, so it is switched on.
        Save(accounts, switchOn: true);
        UseAccounts(accounts);
        if (_enabled) OnDiscovered(new Discovered(m.Stored, calendars));
        else UpdateStatus();
        Log.Info("Signed in to the CalDAV account {Account}: {Count} calendars", m.Stored.Account.Label, calendars.Count);

        m.ReplyTo.Tell(new PluginActionResult(PluginActionOutcome.Ok,
            $"Signed in as {m.Stored.Account.Label}. {Count(calendars.Count)} found; new ones are in the discovered devices list.",
            new List<string>(calendars.Select(c => c.Name))));
    }

    private void RemoveAccount(AccountState account)
    {
        var accounts = _accounts.Where(a => a != account).Select(a => a.Stored).ToList();
        var devices = _calendars.Count(c => AccountOf(c.Key, c.Value.AccountId) == account);
        Save(accounts);
        UseAccounts(accounts);
        UpdateStatus();
        Log.Info("Removed the CalDAV account {Account}", account.Stored.Account.Label);
        Sender.Tell(new PluginActionResult(PluginActionOutcome.Ok, devices == 0
            ? $"Removed {account.Stored.Account.Label}."
            : $"Removed {account.Stored.Account.Label}. {Count(devices)} of it {(devices == 1 ? "is" : "are")} still a device and no longer read; delete {(devices == 1 ? "it" : "them")} under All devices."));
    }

    private void Save(IReadOnlyList<StoredCalDavAccount> accounts, bool switchOn = false) =>
        SaveSettings(
            new Dictionary<string, string> { [AccountsSetting] = CalDavAccounts.ToJson(accounts) },
            new List<string> { ServerSetting, UserSetting, PasswordSetting },
            enabled: switchOn ? true : null);

    // ── Discovery ───────────────────────────────────────────────────────────

    private void DiscoverCalendars(AccountState account)
    {
        if (account.Discovering) return;
        account.Discovering = true;
        var stored = account.Stored;
        _client.DiscoverAsync(stored.Account).PipeTo(Self,
            success: calendars => new Discovered(stored, calendars),
            failure: ex => new DiscoveryFailed(stored, AsCalDavError(ex)));
    }

    // The account an answer is for, unless it was changed or removed while the server was asked.
    private AccountState? Current(StoredCalDavAccount stored) =>
        Find(stored.Id) is { } account && account.Stored == stored ? account : null;

    private void OnDiscovered(Discovered m)
    {
        if (Current(m.Stored) is not { } account) return;
        account.Discovering = false;
        account.CalendarsOnServer = m.Calendars.Count;
        foreach (var calendar in m.Calendars) Announce(calendar, account.Id);
        if (account.Problem is not null) ServerAnswers(account);
        UpdateStatus();
    }

    private void OnDiscoveryFailed(DiscoveryFailed m)
    {
        if (Current(m.Stored) is not { } account) return;
        account.Discovering = false;
        Log.Warning("The calendars of the CalDAV account {Account} could not be read: {Reason}",
            account.Stored.Account.Label, m.Error.Message);
        // An account whose calendars were all removed still signs in: that is no server problem.
        if (m.Error.Error == CalDavError.NoCalendars)
        {
            account.CalendarsOnServer = 0;
            if (account.Problem is not null) ServerAnswers(account);
        }
        else ServerFails(account, m.Error.Error, m.Error.Message);
        UpdateStatus();
    }

    private void ServerFails(AccountState account, CalDavError error, string message)
    {
        if (account.Problem is null)
            // While there is a problem the account is asked every few minutes instead of every
            // hour: that is what notices the server coming back, also for calendars that wait.
            Timers.StartPeriodicTimer(TimerOf(account.Id), new DiscoverTick(account.Id), _timings.RetryInterval, _timings.RetryInterval);
        account.Problem = (error, message);
    }

    private void ServerAnswers(AccountState account)
    {
        account.Problem = null;
        Timers.StartPeriodicTimer(TimerOf(account.Id), new DiscoverTick(account.Id), _timings.DiscoveryInterval, _timings.DiscoveryInterval);
        foreach (var (url, calendar) in _calendars)
            if (AccountOf(url, calendar.AccountId) == account) calendar.Child.Tell(CalDavCalendarActor.Resume.Instance);
    }

    private static CalDavException AsCalDavError(Exception ex)
    {
        var inner = ex is AggregateException { InnerException: { } first } ? first : ex;
        return inner as CalDavException ?? new CalDavException(CalDavError.Failed, inner.Message);
    }

    // ── Announcing ──────────────────────────────────────────────────────────

    // Offers a calendar that is not a device yet. The metadata becomes the device's settings on
    // accept: the name it is listed under, its colour and the account it is read with.
    private void Announce(CalDavCalendar calendar, string accountId, bool force = false)
    {
        if (_calendars.ContainsKey(calendar.Url)) return;
        var known = _announced.TryGetValue(calendar.Url, out var before);
        // A calendar two accounts can see is offered by the one that saw it first.
        if (known && before.AccountId != accountId && Find(before.AccountId) is not null) return;
        // The tag changes with every edit in the calendar and is nothing to announce.
        var announced = calendar with { CTag = null };
        if (!force && known && before.Calendar == announced && before.AccountId == accountId) return;

        var deviceId = known ? before.Id : Guid.NewGuid();
        _announced[calendar.Url] = (deviceId, announced, accountId);

        var metadata = new Dictionary<string, string> { ["name"] = calendar.Name, [AccountMetadata] = accountId };
        if (calendar.Color is not null) metadata[ColorMetadata] = calendar.Color;
        Discover(deviceId, calendar.Url, CalendarValuesDerivation.Capabilities(), metadata, DeviceClasses.Calendar);
    }

    // A discovery published right after this node joined can reach nobody: the host's
    // subscription to the topic has to gossip here first, and a publish without a subscriber is
    // dropped silently. There is no acknowledgement either, so everything announced so far is
    // published again a few times, well past cluster settling. The host upserts; repeats are free.
    private void RepeatAnnouncements()
    {
        if (++_announceRepeats >= AnnounceRepeats) Timers.Cancel("announce");
        foreach (var (_, calendar, accountId) in _announced.Values.ToList()) Announce(calendar, accountId, force: true);
    }

    // ── Status ──────────────────────────────────────────────────────────────

    private static string Count(int calendars) => calendars == 1 ? "1 calendar" : $"{calendars} calendars";

    private void UpdateStatus()
    {
        var onServer = _accounts.All(a => a.CalendarsOnServer is not null)
            ? _accounts.Sum(a => a.CalendarsOnServer!.Value)
            : (int?)null;
        SetStatusDetail(_accounts.Count switch
        {
            0 => "Not signed in",
            1 when onServer is { } n => $"Signed in as {_accounts[0].Stored.Account.Label} · {Count(n)}",
            1 => $"Signed in as {_accounts[0].Stored.Account.Label}",
            _ when onServer is { } n => $"{_accounts.Count} accounts · {Count(n)}",
            _ => $"{_accounts.Count} accounts",
        });

        // With several accounts the message says which one it is about.
        var failing = _accounts.FirstOrDefault(a => a.Problem is not null);
        var who = failing is not null && _accounts.Count > 1 ? $"{failing.Stored.Account.Label}: " : "";
        var (status, error) = failing?.Problem switch
        {
            _ when !_enabled => (PluginStatus.Stopped, null),
            null => (PluginStatus.Running, (string?)null),
            { Error: CalDavError.Rejected } =>
                (PluginStatus.Degraded, $"{who}The server no longer accepts the sign-in. Edit the account to enter the new password."),
            { } problem =>
                (PluginStatus.Degraded, $"{who}The CalDAV server cannot be reached: {problem.Message}. The calendars show what was read last."),
        };

        // PublishStatus restarts the heartbeat; only a change is worth that.
        (string Status, int Count, string? Error) published = (status.ToWire(), _calendars.Count, error);
        if (published == _publishedStatus) return;
        _publishedStatus = published;
        PublishStatus(published.Status, published.Count, published.Error);
    }
}
