using System.Text.Json;

namespace Vidar.Communication.CalDav;

/// <summary>An account as the integration keeps it: the id its actions and its calendars name it by.</summary>
public sealed record StoredCalDavAccount(string Id, CalDavAccount Account);

// The stored accounts as the setting "accounts": a JSON array of { id, server, username, password }.
public static class CalDavAccounts
{
    private sealed record Entry(string? Id, string? Server, string? Username, string? Password);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The accounts in the settings. Entries that are incomplete are left out; without the
    /// setting, the single account of the first version under <paramref name="legacyId"/>.</summary>
    public static IReadOnlyList<StoredCalDavAccount> From(IReadOnlyDictionary<string, string> settings, string legacyId)
    {
        if (settings.TryGetValue(CalDavBridgeActor.AccountsSetting, out var json))
        {
            List<Entry>? entries;
            try { entries = JsonSerializer.Deserialize<List<Entry>>(json, Json); }
            catch (JsonException) { entries = null; }
            var accounts = new List<StoredCalDavAccount>();
            foreach (var entry in entries ?? new List<Entry>())
            {
                if (string.IsNullOrWhiteSpace(entry.Id) || accounts.Any(a => a.Id == entry.Id)) continue;
                if (Account(entry.Server, entry.Username, entry.Password) is { } account)
                    accounts.Add(new StoredCalDavAccount(entry.Id, account));
            }
            return accounts;
        }
        return Account(settings.GetValueOrDefault(CalDavBridgeActor.ServerSetting),
                settings.GetValueOrDefault(CalDavBridgeActor.UserSetting),
                settings.GetValueOrDefault(CalDavBridgeActor.PasswordSetting)) is { } first
            ? new List<StoredCalDavAccount> { new(legacyId, first) }
            : new List<StoredCalDavAccount>();
    }

    public static string ToJson(IEnumerable<StoredCalDavAccount> accounts) =>
        JsonSerializer.Serialize(
            accounts.Select(a => new Entry(a.Id, a.Account.Server.AbsoluteUri, a.Account.User, a.Account.Password)), Json);

    /// <summary>A short id none of <paramref name="taken"/> has.</summary>
    public static string NewId(IEnumerable<string> taken)
    {
        var used = taken.ToHashSet();
        while (true)
        {
            var id = Guid.NewGuid().ToString("N")[..8];
            if (used.Add(id)) return id;
        }
    }

    private static CalDavAccount? Account(string? server, string? user, string? password)
    {
        user = user?.Trim() ?? "";
        if (user.Length == 0 || string.IsNullOrEmpty(password)) return null;
        return CalDavAddress.TryParse(server, out var address, out _) ? new CalDavAccount(address, user, password) : null;
    }
}
