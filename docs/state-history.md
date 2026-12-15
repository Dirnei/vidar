# State history

Which reported values become history entries, how an integration tunes that for its capabilities,
how long entries are kept, and the one-time cleanup of the data recorded before these rules.

## What is recorded

A device's current state follows every report. The state history is a different thing: it holds
**changes**. A value becomes a history entry only when it differs from the value last recorded for
that capability of that device. Numbers compare by value, an object of fields field by field. The
first value of a capability is always recorded, and a host restart records nothing for a value that
did not change (the persisted current state is the starting point).

A reader of the history therefore has to carry the last value forward: no entry between two points
in time means "unchanged", not "no data". The energy dashboard's curve of today does this
(`EnergyCurve`): each value counts for as long as it stood, and the day starts with the last value
recorded before midnight (`IHistoryRepository.GetLastStateBeforeAsync`).

Values and health reports for an id that is no accepted device are discarded: not stored, not
recorded, not sent to browsers. A device that is accepted after it already reported is picked up
within 30 seconds, without a restart.

## Declaring it per capability (integrations)

`CapabilityDescriptor.History` is optional. Without it the rule above applies, which is right for
most capabilities. Declare it for a value that is fixed, noisy or precious:

| Member | Effect | Default |
|---|---|---|
| `Record` | `false`: no history entries for this capability. The current value stays available. | `true` |
| `Tolerance` | A number is recorded only when it differs from the last *recorded* value by at least this much, so slow drift still adds up to an entry. No effect on a value that is not a number. | none |
| `MinIntervalSeconds` | At most one entry per interval. A change inside the interval is held back; when the interval ends the latest held value is recorded with the time it was reported, unless it is back at the recorded value by then. | none |
| `KeepForever` | Entries of this capability are never removed because of their age. | `false` |

`Tolerance` and `MinIntervalSeconds` can be combined; both then apply.

```csharp
new CapabilityDescriptor
{
    Key = "nozzle_temp", Label = "Nozzle Temp", Unit = UnitType.Celsius,
    History = new CapabilityHistory { Tolerance = 2, MinIntervalSeconds = 30 },
}
```

None of this touches the current state, the event stream or the device's health: a value that is
held back or not recorded is still shown at once.

The declaration travels with the descriptor: in `DeviceDiscovered`, into the stored device, and to
the device's twin. When a worker announces a changed declaration for a device that is already
accepted, the stored device is updated and its twin applies the new rule at once. Two things are
accepted as they are: a value held back at the moment the host stops is lost (the next report is
compared against the current state), and with a tolerance the first comparison after a restart is
against the last reported value.

Who declares what today: the Bambu worker (`BambuStateMapper.HistoryOf`) and the Ecowitt worker
(everything `KeepForever`).

## Retention (deployment)

| Setting | Meaning | Default |
|---|---|---|
| `VIDAR_STATE_HISTORY_RETENTION_DAYS` | State history older than this many days is removed. `0` keeps everything. | `30` |

Set on the `vidar-host` service in `docker-compose.yml`; override it in `.env`.

The host keeps a TTL index on `stateHistory.Timestamp` in step with the setting at every start
(`StateHistoryRetention`). The index is partial: it only sees entries with `Expires: true`, which
every entry carries except those of a `KeepForever` capability. Because the index is on the report
time, a changed setting also applies to the entries already there. MongoDB removes expired entries
by itself, about once a minute. The command history is not affected.

The host does not build the index on a collection of 10 million entries or more (it logs a warning
instead): that takes time and disk space. It is created once the collection has been replaced, see
below.

## Where recorded values go

`DeviceTwinActor` asks `HistoryPolicy` for every update and hands what is to be recorded to every
registered `IStateHistorySink`. Today that is `MongoStateHistorySink`. A further destination (a
long-term store, for example) is one more `AddSingleton<IStateHistorySink>` in `Program.cs`; a
`RecordedValue` carries the capability's type and unit for it. A sink that fails is logged and does
not affect the others. Reading stays on `IHistoryRepository`.

## One-time cleanup of the old history

`tools/Vidar.Tools.HistoryCleanup` replaces the history recorded before these rules instead of
deleting from it: dropping a collection returns its disk space at once, deleting rows does not.

```
dotnet run --project tools/Vidar.Tools.HistoryCleanup -- <command> [--connection mongodb://localhost:5281] [--database vidar] [--retention-days 30]
```

1. Deploy the new host and workers (full stack). Recording by the new rules starts on the existing
   collection. Wait until the workers have announced their devices, so that the stored devices
   carry the `KeepForever` declarations.
2. `dry-run`: prints, per device, the entries in the source, how many would be copied and how many
   are left behind; the capabilities kept forever with their entry counts and oldest entry; and the
   number of orphaned state documents. It reads everything the copy would read and writes nothing.
3. Stop the host. `rename --yes` (`stateHistory` becomes `stateHistory_old`). Start the host: it
   creates the new `stateHistory` with both indexes and records into it.
4. `copy`: copies from `stateHistory_old` into `stateHistory`, device by device. Capabilities kept
   forever: every entry from the first, unfiltered, without the expiry marker. Everything else: the
   retention period, only entries whose value differs from the previous one, with the marker.
   Entries of ids that are no device are not copied. The copy can be stopped (Ctrl+C) and started
   again; it continues per device after the newest copied entry, and an entry is never copied
   twice because it keeps its id. It refuses to start when no capability is declared as kept
   forever or less than 3 GB of disk space is free, and stops when the free space falls below that.
   To get exactly the selection of a dry run, pass the dry run's reference time as `--now`.
5. Check the result: the counts per device the copy prints, the weather station's oldest entry,
   the history list of a few devices.
6. `remove-orphans --yes` deletes the `deviceState` documents that belong to no device.
   `drop-old --yes` drops `stateHistory_old`.

Steps 3 and 6 hide or delete data. Until `drop-old`, the rename can be reversed by hand.

The copy only applies "changed"; tolerances and intervals are not replayed, so it keeps rather
more than the live rules would have.

Tests that need a MongoDB (`[MongoFact]` in `Vidar.Host.Tests` and
`Vidar.Tools.HistoryCleanup.Tests`) use a database of their own on the server in `VIDAR_TEST_MONGO`
(default `mongodb://localhost:5281`, the development stack) and drop it afterwards. They are
skipped when no server answers.
