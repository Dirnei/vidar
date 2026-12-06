# Proposal

## Why

Every value a device reports is written to the state history, changed or not, and nothing is ever
removed. Measured on 2026-12-06: 288.6 million entries (34 GB of data, 7.6 GB on disk plus 8.9 GB
of index) since June, growing by about 2.8 million a day. 86 % of the recent entries come from one
3D printer that reports each of its roughly 36 values once per second, most of which never change.
The host's disk is nearly full because of it.

The host also stores state for ids that are no device: 24,650 of the 24,700 stored state documents
belong to none of the 49 devices, and 200 to 500 more appear per day.

## What Changes

- A value is written to the history only when it differs from the last value recorded for that
  capability. This is the default for every integration, with nothing to declare.
- An integration can declare, per capability:
  - a **tolerance**: a number is recorded only when it moved at least that far,
  - a **minimum interval**: at most one entry per interval, the latest value winning,
  - **no history**: nothing is recorded for the capability,
  - **keep forever**: entries of the capability are never removed because of their age.
- The printer integration (Bambu) declares these for its fixed and noisy values.
- The weather station integration (Ecowitt) declares "keep forever" for all its capabilities: its
  measurements are not removed, neither by the retention period nor by the one-time cleanup.
- Values and health reports for an id that is no device are discarded: not stored, not recorded,
  not sent to browsers.
- State history older than a retention period is removed automatically, except for capabilities
  declared "keep forever". Default 30 days, one host setting.
- One-time cleanup of the existing data: the 288 million history entries are replaced by a
  de-duplicated copy of the retention period plus every existing entry of "keep forever"
  capabilities, unfiltered and from the very first one; the orphaned state documents are deleted. Both
  delete data and are run only on the owner's explicit go-ahead.
- Recorded values leave the host through one internal seam with a list of destinations, so a later
  change can add a long-term store (InfluxDB is being considered) without touching the recording
  rules.

Not part of this change: InfluxDB or any other second store, charts, down-sampling, the command
history, and how often the current state document is written.

Already done outside this change (performance fix of 2026-12-06): the device, room and group
endpoints read only the states of real devices, and the browser no longer reloads the device list
for every value of an unknown id.

## Capabilities

### New Capabilities

- `platform/state-history`: which reported values become history entries, what an integration can
  declare about that per capability, how long entries are kept, and what happens to values for ids
  that are no device.

### Modified Capabilities

None.

## Impact

- `src/Vidar.Core/Capabilities/CapabilityDescriptor.cs`: new optional history declaration. It
  travels in wire messages that carry descriptors, so their golden samples change; the member has
  a default, so no new protocol version (docs/plugin-wire-contract.md, "Adding a member").
- `src/Vidar.Host/Actors/DeviceTwinActor.cs`: recording goes through the new policy; values for
  ids without a device configuration are dropped.
- `src/Vidar.Host/Persistence`: history sink seam, retention index, startup setting.
- `src/Vidar.Communication.Bambu`: history declarations on its capabilities.
- `src/Vidar.Communication.Ecowitt`: "keep forever" on its capabilities.
- `docker-compose.yml`: the retention setting.
- MongoDB data: `stateHistory` rebuilt once, orphaned `deviceState` documents removed once.
- The history list in the device page (expert mode) shows fewer, meaningful rows. No chart reads
  the history today, so nothing has to carry values forward.
