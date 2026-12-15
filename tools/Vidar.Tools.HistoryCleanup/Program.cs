using System.Globalization;
using MongoDB.Driver;
using Vidar.Tools.HistoryCleanup;

// One-time cleanup of the state history. See docs/state-history.md for the order of the steps.
const string usage = """
    history-cleanup <command> [options]

    Commands
      dry-run          Count what a copy would do and the orphaned state documents. Writes nothing.
      rename           stateHistory -> stateHistory_old. Stop the host first. Needs --yes.
      copy             Copy from stateHistory_old into stateHistory. Can be stopped and run again.
      remove-orphans   Delete deviceState documents that belong to no device. Needs --yes.
      drop-old         Drop stateHistory_old. Needs --yes.

    Options
      --connection <uri>      MongoDB to work on (default mongodb://localhost:5281)
      --database <name>       Database (default vidar)
      --retention-days <n>    Period copied for ordinary capabilities; 0 = everything (default 30)
      --now <ISO time>        Count the period back from this time instead of now
      --yes                   Confirms a command that deletes or hides data
    """;

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine(usage);
    return 0;
}

string? Option(string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

var connection = Option("--connection") ?? "mongodb://localhost:5281";
var databaseName = Option("--database") ?? "vidar";
var retentionDays = int.Parse(Option("--retention-days") ?? "30", CultureInfo.InvariantCulture);
DateTime? now = Option("--now") is { } text
    ? DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal)
    : null;
var confirmed = args.Contains("--yes");

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };

var database = new MongoClient(connection).GetDatabase(databaseName);
var cleanup = new HistoryCleanup(database, new CleanupOptions(retentionDays, now), Console.WriteLine);
Console.WriteLine($"Database {databaseName} at {MongoUrl.Create(connection).Server}");

bool Confirmed(string what)
{
    if (confirmed) return true;
    Console.WriteLine($"This {what}. Run it again with --yes to go ahead.");
    return false;
}

try
{
    switch (args[0])
    {
        case "dry-run":
            Print(await cleanup.DryRunAsync(stop.Token));
            return 0;

        case "copy":
        {
            var report = await cleanup.CopyAsync(stop.Token);
            Print(report);
            Console.WriteLine();
            Console.WriteLine("Entries per device now in stateHistory that came from stateHistory_old:");
            foreach (var (device, count) in await cleanup.CountCopiedAsync(stop.Token))
                Console.WriteLine($"  {device,-32} {count,14:N0}");
            return report.Completed ? 0 : 2;
        }

        case "rename":
            if (!Confirmed("renames stateHistory to stateHistory_old (the host must be stopped)")) return 1;
            await cleanup.RenameAsync(stop.Token);
            Console.WriteLine("Renamed. Start the host: it creates the new stateHistory with its indexes. Then run 'copy'.");
            return 0;

        case "remove-orphans":
        {
            var orphans = await cleanup.FindOrphanedStatesAsync(stop.Token);
            Console.WriteLine($"{orphans.Count:N0} state documents belong to no device " +
                $"({orphans.OfDiscoveredDevices:N0} of them to devices that are only discovered).");
            if (orphans.Count == 0 || !Confirmed("deletes them")) return orphans.Count == 0 ? 0 : 1;
            Console.WriteLine($"Deleted {await cleanup.RemoveOrphanedStatesAsync(stop.Token):N0}.");
            return 0;
        }

        case "drop-old":
        {
            if (!Confirmed("drops stateHistory_old for good")) return 1;
            var before = await cleanup.FreeBytesAsync();
            Console.WriteLine(await cleanup.DropOldAsync(stop.Token)
                ? $"Dropped. Free disk space {Format.Bytes(before)} -> {Format.Bytes(await cleanup.FreeBytesAsync())}."
                : "There is no stateHistory_old.");
            return 0;
        }

        default:
            Console.WriteLine(usage);
            return 1;
    }
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine("Refused: " + ex.Message);
    return 1;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Stopped. A copy continues where it left off when it is run again.");
    return 2;
}

static void Print(CleanupReport report)
{
    var verb = report.DryRun ? "to copy" : "copied";
    Console.WriteLine();
    Console.WriteLine($"{(report.DryRun ? "DRY RUN, nothing was written" : "COPY")}: source {report.Source}");
    Console.WriteLine($"Reference time   {report.ReferenceTime:O}   (pass as --now to repeat this selection)");
    Console.WriteLine($"Free disk space  {Format.Bytes(report.FreeBytes)}");
    Console.WriteLine();
    Console.WriteLine($"{"Device",-32} {"in source",14} {verb,14} {"kept forever",14} {"repeats",14} {"too old",14}");
    foreach (var d in report.Devices.Where(d => d.InSource > 0))
        Console.WriteLine($"{Cut(d.Name, 32),-32} {d.InSource,14:N0} {d.Selected,14:N0} {d.KeptForever,14:N0} {d.Repeats,14:N0} {d.OlderThanRetention,14:N0}");
    Console.WriteLine();
    Console.WriteLine($"Entries in source            {report.SourceEntries,14:N0}  (estimate)");
    Console.WriteLine($"  of ids that are no device  {report.OfNoDevice,14:N0}");
    Console.WriteLine($"Entries {verb,-20} {report.Selected,14:N0}");
    Console.WriteLine($"Entries left behind          {report.LeftBehind,14:N0}");
    Console.WriteLine();
    if (report.KeptForever.Count == 0)
        Console.WriteLine("NO capability is declared as kept forever. A copy refuses to start like this.");
    else
    {
        Console.WriteLine("Capabilities kept forever (every entry, from the first):");
        foreach (var k in report.KeptForever)
            Console.WriteLine($"  {Cut(k.Device, 24),-24} {k.Capability,-28} {k.Entries,12:N0}  oldest {k.Oldest?.ToString("yyyy-MM-dd HH:mm") ?? "-"}");
    }
    Console.WriteLine();
    Console.WriteLine($"Orphaned state documents     {report.OrphanedStates,14:N0}");
    if (!report.Completed)
        Console.WriteLine($"\nSTOPPED: {report.StoppedBecause}. Run the copy again to continue.");
}

static string Cut(string text, int length) => text.Length <= length ? text : text[..(length - 3)] + "...";
