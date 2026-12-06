# Tasks

## 1. Declaration on the capability

- [ ] 1.1 Add the optional history declaration (`Record`, `Tolerance`, `MinIntervalSeconds`, `KeepForever`) to `CapabilityDescriptor` with defaults that mean "record on change"; verify with unit tests for the defaults and with `dotnet test tests/Vidar.Core.Tests -p:NuGetAudit=false`
- [ ] 1.2 Add the member to the golden samples of every wire message that carries a descriptor, and confirm an old sample without it still reads; verify with the wire golden and serializer tests passing
- [ ] 1.3 Make sure the declaration survives the round trip through discovery, acceptance and the stored device configuration (BSON class map, capability sync on re-announce); verify with a host test that accepts a device and reads the declaration back
- [ ] 1.4 Describe the declaration in the integration documentation next to the other capability members; verify by reading the rendered section

## 2. Recording policy

- [ ] 2.1 Implement `HistoryPolicy` (per capability: last recorded value and time, one held value) with `Decide` returning record, skip or hold-until; verify with unit tests for every scenario of the "changed", tolerance, minimum-interval and excluded requirements, including composite values and tolerance on a non-numeric value
- [ ] 2.2 Seed the policy from the persisted current state when a twin starts; verify with a test that the same value after a restart is not recorded and a different one is
- [ ] 2.3 Introduce `IStateHistorySink` and `RecordedValue`, with `MongoStateHistorySink` doing today's insert, registered in `Program.cs`; verify with a test that a failing sink is logged and the other sink still receives the value
- [ ] 2.4 Route `DeviceTwinActor.HandleStateUpdate` through the policy and the sinks, with one timer per held capability; verify with twin tests that an unchanged value writes no entry, a held value is written when the interval ends with its report time, and state document and `DeviceStateChanged` are produced for every update regardless

## 3. Ids that are no device

- [ ] 3.1 Make a twin without a device configuration discard state updates and health messages, and re-read its configuration on a message when the last attempt is at least 30 seconds old; verify with twin tests: nothing stored, recorded or published for an unknown id, and normal handling after the configuration appears
- [ ] 3.2 Check the acceptance flow end to end against the running stack: accept a discovered device that was already reporting and confirm its state appears within a minute; verify by the device page showing values without a host restart

## 4. Retention

- [ ] 4.1 Read `VIDAR_STATE_HISTORY_RETENTION_DAYS` (default 30, 0 = off) and ensure the partial TTL index on `Timestamp` (entries marked as expiring only) matches it at start, skipping creation with a log line while the collection holds 10 million documents or more; verify with a test against a test database for create, change, drop and skip
- [ ] 4.3 Make the Mongo sink mark every entry as expiring except those of a capability declared `KeepForever`; verify with a test against a test database that an old marked entry is removed by the index and an old unmarked one stays
- [ ] 4.2 Add the setting to `docker-compose.yml` and to the deployment notes; verify with `docker compose config` showing it on the host service

## 5. Bambu declarations

- [ ] 5.1 Go through the Bambu worker's capability table and declare no-history, tolerance or minimum interval per capability as described in design D7; record the list under "As built" in design.md; verify with a worker test asserting the declarations of one capability of each kind
- [ ] 5.2 Deploy the full stack and measure new history entries per hour for the printer and overall; verify by comparing with the 2026-12-06 figures (about 2.4 million per day for the printer) and writing both numbers into design.md

## 6. Ecowitt declarations

- [ ] 6.1 Declare `KeepForever` on every capability the Ecowitt worker announces; verify with a worker test and, after deploying, by the stored device configuration of the weather station showing the declaration

## 7. Existing data

- [ ] 7.1 Build the one-time tool in `tools/`: copy from `stateHistory_old` into `stateHistory` per device, every entry of `KeepForever` capabilities unfiltered and unmarked, for all others the retention period with only changed values and the expiry marker; resumable, stopping below 3 GB free disk, refusing to copy when no `KeepForever` capability is found; and list, then remove, `deviceState` documents that belong to no device; verify with tests against a test database for de-duplication, the complete copy of kept-forever capabilities, resume and the orphan selection, and a dry-run mode that only prints counts
- [ ] 7.2 Run the tool in dry-run mode against the real database and show the owner the counts (entries to copy, entries left behind, the kept-forever capabilities found with their entry counts and oldest entry, orphaned state documents); verify by the printed report
- [ ] 7.3 With the owner's explicit go-ahead: stop the host, rename `stateHistory` to `stateHistory_old`, start the host, run the copy; verify by entry counts per device matching the dry run, the weather station's oldest entry in the new collection being its oldest in the old one, and the device page's history list showing recent entries
- [ ] 7.4 With the owner's explicit go-ahead: remove the orphaned state documents and drop `stateHistory_old`; verify by the collection sizes and the free disk space before and after

## Workflow follow-up

- Hold the commit until the owner confirms it works; then commit, archive this change and fast-forward master.
- A separate change can add InfluxDB as a second sink for long-term sensor values.
