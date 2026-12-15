# Design

## Context

See proposal.md for the motivation and the measured numbers.

How it works today (read in the code on 2026-12-06):

- Persistence is hand-written MongoDB access. Akka.Persistence is not used anywhere.
- `DeviceTwinActor.HandleStateUpdate` is the only writer of state history. For every
  `DeviceStateUpdate` it replaces the device's `deviceState` document, inserts one `stateHistory`
  document (fire-and-forget), and publishes `DeviceStateChanged`.
- A twin is created for any id a value is sent to. It loads its `DeviceConfiguration` once at
  start (`_config`) and never again; `_config` is null for an id that is no device.
- `stateHistory` has one index besides `_id`: `DeviceId` + `Timestamp` descending. `_id` is an
  ObjectId, so it is ordered by insertion time.
- `IHistoryRepository` serves the history API. Its only reader in the front end is the paged list
  in the device page's expert mode. No chart reads the history.
- `CapabilityDescriptor` crosses the cluster in wire messages; a new member with a default needs a
  golden-sample update but no new protocol version (docs/plugin-wire-contract.md).
- The host already has one retention setting read from the environment
  (`VIDAR_WEBHOOK_RETENTION_HOURS` in `Program.cs`).

Constraint: the disk has under 10 GB free. Anything that needs a large temporary copy or a big
index build on the existing collection is out.

## Goals / Non-Goals

**Goals:**

- One place that decides whether a value is recorded, used for every integration.
- Declarations travel with the capability, so an integration tunes its own values and the host
  holds no per-integration list.
- The existing data shrinks to what the new rules would have kept, and the disk space comes back.
- A later long-term store can be added as one more destination.

**Non-Goals:**

- A general persistence framework (journals, snapshots, pluggable serializers).
- Writing the current state document less often. It is replaced on every report today and stays
  that way; it is one small document per device.
- User-editable recording rules in the UI.

## Decisions

### D1: The declaration is an optional object on the capability descriptor

`CapabilityDescriptor.History`, null by default:

| Member | Meaning | Default |
|---|---|---|
| `Record` | false = no history for this capability | true |
| `Tolerance` | minimum movement of a numeric value | none |
| `MinIntervalSeconds` | at most one entry per interval | none |
| `KeepForever` | entries never expire | false |

Null means "record on change". A separate object keeps the descriptor readable and gives the later
long-term store a place for its own member (for example which values go there) without another
round of descriptor changes.

Alternative considered: a host-side table keyed by capability type. Rejected: the integration
knows which of its values are fixed or noisy, and the host would again hold integration knowledge.

Alternative considered: three flat members on the descriptor. Rejected: the descriptor already has
many members, and they belong together.

### D2: A policy object per twin, pure and synchronous

`HistoryPolicy` (host, no I/O) holds, per capability key, the last recorded value and time and at
most one held value. The twin asks it for each update:

```
Decide(key, descriptor, storedValue, now) -> Record | Skip | Hold(until)
```

- **Changed** is structural equality of the stored value (the plain value kept in the state
  document; composites compared field by field).
- **Tolerance** applies only when both values are numbers.
- **Hold**: the twin starts one timer per capability key for the end of the interval. When it
  fires, the policy hands back the latest held value, which is recorded with its own report time
  unless it equals the last recorded value.

The baseline after a twin start is the persisted current state, so a restart writes nothing for
values that did not change. Two accepted consequences: a value held at the moment the host stops
is lost, and with a tolerance the first comparison after a restart is against the last reported
value instead of the last recorded one.

The descriptor comes from the twin's `DeviceConfiguration.Capabilities`. A value for a key the
device does not declare gets the default rule.

Alternative considered: deciding inside `MongoHistoryRepository`. Rejected: the repository would
need the previous value and timers, and every later destination would have to repeat it.

### D3: Recorded values go to a list of sinks

```
IStateHistorySink.Record(RecordedValue)   // device id, capability key, type, unit, value, time
```

`MongoStateHistorySink` wraps today's insert. The twin gets `IEnumerable<IStateHistorySink>` and
tells each one; a failing sink is logged and does not affect the others. This is the whole seam for
a later InfluxDB sink: it would register a second implementation and read the capability's type
and unit from the `RecordedValue`. Reading stays on `IHistoryRepository`, unchanged.

Alternative considered: publishing recorded values on a pub/sub topic. Rejected for now: one
in-process consumer does not need it, and a sink can still publish later.

### D4: A twin without a device configuration discards what it gets

When `_config` is null, the twin drops `DeviceStateUpdate`, `DeviceUnhealthy`, `DeviceHealthy` and
`DeviceOffline`: nothing is stored, recorded or published. So that a device accepted later starts
working without a restart, such a twin reads its configuration again when a message arrives and
the last attempt is at least 30 seconds old. That bounds the extra reads to two per minute per
unknown id and meets the one-minute requirement in the spec.

This also covers ids that are discovered but not accepted. Their state is not shown anywhere
today (the discovered list shows capabilities and metadata), so nothing is lost.

Alternative considered: making integrations stop reporting for ids that were not accepted.
Still worth doing per integration, but the host must not depend on it.

### D5: Retention is a TTL index, created on a fresh collection

`VIDAR_STATE_HISTORY_RETENTION_DAYS`, default 30, 0 = off. At start the host ensures a TTL index
on `Timestamp` with that period (creating, changing or dropping it to match the setting).

The index is partial: it covers only entries carrying `Expires: true`, which the Mongo sink sets
on every entry except those of a capability declared `KeepForever`. Entries without the marker
are invisible to the index and never expire. Because the index is still on `Timestamp`, changing
the retention setting applies to existing entries too.

Alternative considered: an `ExpireAt` date per entry. Rejected: a changed retention setting would
not reach entries already written.

Alternative considered: a second collection for kept entries. Rejected: the history API would have
to merge two collections for paging.

Building that index on 288 million documents needs time and disk space that is not there. So the
existing data is not indexed; it is replaced (D6), and the index is created on the new, small
collection.

### D6: The old history is replaced, not deleted row by row

Deleting about 250 million documents one by one is slow and returns no disk space without a
compaction that itself needs room. Dropping a collection returns its files at once. So:

1. Stop the host. Rename `stateHistory` to `stateHistory_old`.
2. Start the new host: it creates an empty `stateHistory` with both indexes.
3. A one-time tool copies from `stateHistory_old` into `stateHistory`, device by device over the
   existing index. For capabilities declared `KeepForever` (read from the stored device
   configurations, so the new workers must have announced first) it copies every entry from the
   very first one, unfiltered and without the expiry marker. For everything else it copies the
   retention period, keeping only entries whose value differs from the previous one of the same
   capability, with the marker. It can be stopped and started again (it continues after
   the newest copied time per device).
4. After the owner has looked at the result: drop `stateHistory_old`.

The copy applies only "changed"; tolerances and intervals are not replayed, which keeps the tool
simple and errs on the side of keeping data.

The tool is a small console project in the repository (`tools/`), run once against the database
from the host machine. It also removes the orphaned `deviceState` documents (ids that are neither
a device nor referenced otherwise), listing the count first.

Steps 1, 4 and the orphan removal delete or hide data and need the owner's go-ahead at the time.

Alternative considered: keep nothing, start empty. Simplest, and viable if the owner prefers it;
then step 3 is skipped.

### D7: Bambu declares its capabilities first

The printer is 86 % of the volume. Fixed or descriptive values (nozzle diameter, tray type and
colour, job name, speed profile) get `Record = false` only where a history has no use; values that
are worth a history but noisy (temperatures, fan speeds, progress, remaining time, Wi-Fi signal)
get a tolerance or a minimum interval. The exact list is decided against the worker's capability
table during implementation and written into this file under "As built".

### D8: Ecowitt keeps everything

The owner's decision (2026-12-06): weather station data is not removed. The Ecowitt worker
declares `KeepForever` on all its capabilities. Its existing entries are copied in full (about
4 % of the volume, roughly 120,000 entries a day since June). New values still follow "only on
change"; no tolerance or interval is declared for them, so no measurement that differs from the
previous one is ever dropped.

Other integrations need nothing: "only on change" already removes their repeats.

## Risks / Trade-offs

- [A reader expects a row for every report] → Only the expert-mode list reads the history, and it
  shows rows as they are. A future chart must draw the last value forward; noted in the spec's
  purpose by defining entries as changes.
- [Held value lost on host stop] → At most one value per capability with a declared interval;
  the next report after the start is compared against the current state and recorded if it
  differs.
- [A device is accepted and its first values are dropped for up to 30 s] → The twin re-reads on
  the next message after 30 s; the integration's next poll delivers the state.
- [The copy tool runs long or is interrupted] → It is resumable, and the system runs normally on
  the new collection meanwhile.
- [Disk fills during the copy] → The copy writes far less than it reads (repeats are dropped); the
  tool reports the free space before it starts and stops below 3 GB free.
- [The copy runs before the Ecowitt worker announced `KeepForever`, and its old entries are cut
  to 30 days] → The tool's dry run lists the kept-forever capabilities it found and their entry
  counts; the copy refuses to start when it finds none. `stateHistory_old` stays until the owner
  has checked the weather station's oldest entry in the new collection.
- [Wrong retention setting deletes more than intended] → The default applies only to the new
  collection; `stateHistory_old` is untouched until the owner drops it.

## Migration Plan

1. Deploy the new host and workers together (full stack build). Recording by policy starts at once
   on the existing collection; no index is built yet (the host creates the TTL index only when the
   collection holds fewer than 10 million documents and logs a line otherwise).
2. With the owner's go-ahead: stop the host, rename the collection, start the host (D6 steps 1–2).
3. Run the copy tool; check counts and a few devices in the UI.
4. With the owner's go-ahead: remove orphaned state documents, drop `stateHistory_old`.

Rollback: before step 4 the rename can be reversed. The code change itself is reversible by
deploying the previous build; entries not written in between are not recoverable.

## As built

### Bambu declarations (D7)

Declared in `BambuStateMapper.HistoryOf`:

| Capability | Declaration | Why |
|---|---|---|
| `nozzle_diameter` | no history | fixed until the hardware is changed |
| `ams_tray_<n>_type`, `ams_tray_<n>_color` | no history | describes what is loaded, not a measurement |
| `nozzle_temp` | tolerance 2 °C, interval 30 s | wobbles around its target |
| `bed_temp` | tolerance 1 °C, interval 30 s | same |
| `chamber_temp` | tolerance 1 °C, interval 60 s | same, slower |
| `fan_cooling`, `fan_aux`, `fan_chamber` | interval 30 s | switched back and forth within a layer |
| `layer_current` | interval 60 s | ticks while a job runs |
| `time_remaining` | interval 300 s | ticks while a job runs |
| `wifi_signal` | interval 300 s | text ("-52dBm") that changes with every report; a tolerance cannot apply |

Not declared, so recorded on every change: `state`, `progress` (whole percent, at most about 100
entries per job), `layer_total`, `job_name`, `print_speed_profile`, `nozzle_target`, `bed_target`,
`light_chamber`, `has_error`, `hms_error`, `print_error`, `ams_active_tray`, `ams_tray_<n>_remain`.
Of the values D7 names as candidates for "no history", job name and speed profile keep one: they
change a few times a day at most and say what was printed when.

### Differences from the decisions above

- **A running twin learns about a changed declaration (not in D2).** A twin reads its device
  configuration once. Without more, a declaration a worker announces after the host started would
  only apply after the next host restart, and until then the Mongo sink would mark the weather
  station's entries as expiring. When the discovery manager syncs changed capabilities to an
  accepted device it now sends the twin a host-local `ReloadDeviceConfiguration`. The capability
  signature that detects "changed" includes the history declaration.
- **`RecordedValue` carries `KeepForever`** besides device id, capability key, type, unit, value
  and time (D3), so the Mongo sink can leave the marker off without knowing the device.
- **The marker is written by a document type of the sink** (`StateHistoryDocument`), not added to
  `StateHistoryEntry`: what the history API returns is unchanged. `Expires` is `true` or absent.
- **`IHistoryRepository.AddStateEntryAsync` is gone.** The sink is the only writer; the repository
  reads state history and still writes command history.
- **A changed retention period is applied with `collMod`**, which changes the index in place.
- **The copy keeps each entry's `_id` (D6).** Resuming re-reads from the newest copied time of a
  device inclusively and ignores duplicate ids, so entries that share that millisecond are not
  lost and nothing is copied twice. "Copied" entries are told from the host's new ones by time:
  everything in `stateHistory_old` is older than anything recorded after the rename.
- **The tool has the commands `dry-run`, `rename`, `copy`, `remove-orphans`, `drop-old`.** Before
  the rename, `dry-run` reads the live collection. `--now` repeats a dry run's selection exactly.
  Free disk space is the database server's (`dbStats`).
- **Orphaned state documents are all whose id is not in `devices`**, including ids of devices
  that are only discovered: accepting one creates a new id, so their state is never read.
- **Documentation** is `docs/state-history.md` (declaration, retention setting, sink seam, the
  cleanup steps); there was no integration or deployment document to extend.
- **Tests against a database** use a throwaway database on the server in `VIDAR_TEST_MONGO`
  (default the development stack's MongoDB) and are skipped when none answers.

### The energy dashboard reads the history

"No chart reads the history" (Context, Risks) was true on 2026-12-06; `GET /api/energy/today` has
since been added and averaged the recorded samples per 15 minutes. With "only on change" an
interval in which a value did not change has no sample (solar at 0 W overnight), and a plain
average weights changes, not time. Decided with the owner on 2026-12-15 and done in this change:

- `EnergyCurve` treats an entry as the value from its report time until the next entry. An
  interval's average is weighted by how long each value stood, a value is carried through
  intervals without an entry, and the energy produced is power times the time it stood.
- The value in effect at midnight is the last one recorded before it
  (`IHistoryRepository.GetLastStateBeforeAsync`, looked for up to three days back).
- A point is null only before the first known value. Carrying forward cannot tell "unchanged"
  from "the energy system was unreachable"; the curve shows the last value in both cases.

## Open Questions

- Which destination a later long-term store should get for which values (all recorded values, or
  only those an integration marks). Belongs to the InfluxDB change; the sink seam and the
  declaration object allow either.
