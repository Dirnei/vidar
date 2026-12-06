# Spec Delta

## Purpose

Defines which values reported by devices become state-history entries, what an integration can
declare about that for each capability, how long entries are kept, and how the platform treats
values reported for ids that are no device.

## ADDED Requirements

### Requirement: A value is recorded only when it changed

The platform SHALL add a state-history entry for a reported capability value only when the value
differs from the value last recorded for that capability of that device. Composite values SHALL be
compared field by field. The first value ever reported for a capability SHALL be recorded. This
SHALL apply to every integration without any declaration.

#### Scenario: Unchanged value is not recorded

- **WHEN** a device reports `temperature` 21.5 and the last recorded `temperature` is 21.5
- **THEN** no history entry is added

#### Scenario: Changed value is recorded

- **WHEN** a device reports `temperature` 21.6 and the last recorded `temperature` is 21.5
- **THEN** one history entry with 21.6 and the time of the report is added

#### Scenario: Composite value with one changed field

- **WHEN** a light reports on = true, brightness = 40 and the last recorded value is on = true,
  brightness = 60
- **THEN** one history entry with the whole new value is added

#### Scenario: Restart does not duplicate the last value

- **WHEN** the platform restarts and a device then reports the same value it reported last before
  the restart
- **THEN** no history entry is added

### Requirement: An integration can declare a tolerance for a numeric capability

An integration SHALL be able to declare a tolerance for a capability with a numeric value. With a
tolerance declared, the platform SHALL record a value only when it differs from the last recorded
value by at least the tolerance. A tolerance declared for a capability whose value is not numeric
SHALL have no effect.

#### Scenario: Movement below the tolerance

- **WHEN** a capability has a tolerance of 0.5, the last recorded value is 20.0 and 20.3 is reported
- **THEN** no history entry is added

#### Scenario: Slow drift adds up

- **WHEN** a capability has a tolerance of 0.5, the last recorded value is 20.0 and the values 20.2,
  20.4, 20.6 are reported one after the other
- **THEN** only 20.6 is recorded

### Requirement: An integration can declare a minimum interval between entries

An integration SHALL be able to declare a minimum interval for a capability. The platform SHALL
then add at most one history entry per interval for it. A changed value that arrives before the
interval since the last entry has passed SHALL be held back, and when the interval ends the latest
held value SHALL be recorded with the time it was reported, unless it equals the last recorded
value by then. A tolerance and a minimum interval declared together SHALL both apply.

#### Scenario: Burst within the interval

- **WHEN** a capability has a minimum interval of 60 seconds, a value was recorded at 12:00:00 and
  changed values arrive at 12:00:10, 12:00:20 and 12:00:30
- **THEN** no entry is added before 12:01:00 and at 12:01:00 one entry with the value of 12:00:30
  is added

#### Scenario: Value returns before the interval ends

- **WHEN** a held value is followed, before the interval ends, by the value that was last recorded
- **THEN** no entry is added when the interval ends

#### Scenario: Change after a quiet period

- **WHEN** the last entry is older than the minimum interval and a changed value arrives
- **THEN** it is recorded at once

### Requirement: An integration can exclude a capability from the history

An integration SHALL be able to declare that a capability has no history. The platform SHALL then
add no history entries for it, while its current value stays available like any other.

#### Scenario: Excluded capability

- **WHEN** a capability declared as having no history reports a new value
- **THEN** the device's current state shows the new value and no history entry is added

### Requirement: Recording rules do not affect the current state

The recording rules SHALL decide only about history entries. Every reported value SHALL still
become the device's current state, reach connected browsers, and count as evidence that the device
is reachable, whether or not it is recorded.

#### Scenario: Value held back by an interval

- **WHEN** a value is held back because of a minimum interval
- **THEN** the device's current state and connected browsers show it immediately

### Requirement: Values for ids that are no device are discarded

The platform SHALL discard a reported value or health report whose device id belongs to no accepted
device: it SHALL NOT be stored as state, recorded as history, or sent to browsers. Once a device
with that id is accepted, values reported for it SHALL be handled normally within one minute,
without a restart.

#### Scenario: Value for an unknown id

- **WHEN** an integration reports a value for an id that is no accepted device
- **THEN** nothing is stored for that id and no browser receives the value

#### Scenario: Device accepted after it already reported values

- **WHEN** a device is accepted whose id reported values while it was only discovered
- **THEN** values reported from one minute after the acceptance on are stored, recorded and sent
  to browsers

### Requirement: State history is kept for a retention period

The platform SHALL remove state-history entries older than a retention period on its own. The
period SHALL be one platform setting in days with a default of 30. A value of 0 SHALL keep entries
forever. An integration SHALL be able to declare that a capability's entries are kept forever; the
platform SHALL never remove such entries because of their age, whatever the retention period. The
command history SHALL NOT be affected.

#### Scenario: Entry past the retention period

- **WHEN** the retention period is 30 days and an entry is 31 days old
- **THEN** the entry is removed without anybody asking for it

#### Scenario: Capability declared as kept forever

- **WHEN** the retention period is 30 days and an entry of a capability declared as kept forever
  is two years old
- **THEN** the entry is still there

#### Scenario: Retention switched off

- **WHEN** the retention period is 0
- **THEN** no entry is removed because of its age

### Requirement: The history can be read as before

The state history of a device SHALL remain readable newest first, in pages, optionally limited to a
time range, with each entry carrying the capability, the value and the time it was reported.

#### Scenario: Reading a device's history

- **WHEN** a client asks for the first page of a device's state history
- **THEN** it gets the newest recorded entries of that device, each with capability, value and time
