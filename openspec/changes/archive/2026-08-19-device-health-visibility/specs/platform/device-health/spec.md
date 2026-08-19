# Device Health

## Purpose

Defines how the health of an individual device is determined and exposed, so that a device whose data source is broken is always visibly unhealthy instead of silently showing stale values.

## ADDED Requirements

### Requirement: Per-device health reports

An integration SHALL be able to report an individual device as unhealthy with a reason, and later as healthy again. Both transitions SHALL be persisted with the device's state so they survive restarts.

#### Scenario: Device-level failure with healthy plugin

- **WHEN** an integration is running but one of its devices becomes unreachable (e.g. a TV that no longer answers on its local address)
- **THEN** that device is reported unhealthy with a reason while the integration's other devices remain healthy

#### Scenario: Device recovery

- **WHEN** a previously unhealthy device becomes reachable again and the integration reports it healthy
- **THEN** the device's health returns to `online`

### Requirement: Effective device health is the worst of device and plugin health

A device's effective health SHALL be computed at read time as the worst of (a) its own reported health and (b) the health of the integration that owns it. A device SHALL be `unreachable` when its integration is in `error`, unreachable, or `stopped` state, regardless of the device's own last-reported health. The computation SHALL NOT require per-device writes when an integration's health changes.

#### Scenario: Unhealthy plugin cascades to all devices

- **WHEN** an integration is reported as `error` or its worker is unreachable
- **THEN** every device owned by that integration reads as `unreachable`, with the integration's reason as the device's health reason

#### Scenario: Plugin recovery restores devices at once

- **WHEN** a previously unhealthy integration returns to `running`
- **THEN** its devices immediately read as healthy again (unless individually reported unhealthy), with no per-device migration or backfill

### Requirement: Health and freshness exposed through the device API

Every device read (list and detail) SHALL include the device's effective health (`online` or `unreachable`), the health reason when unhealthy, and the timestamp of the last received state update. Health transitions SHALL be pushed to connected clients as real-time events so open pages update without polling.

#### Scenario: Device API reflects broken integration

- **WHEN** a client fetches a device whose integration has been in `error` for six days
- **THEN** the response shows `health: unreachable`, the integration's failure reason, and a `lastUpdated` timestamp six days in the past

#### Scenario: Live update on health change

- **WHEN** a device's effective health changes while a client is viewing it
- **THEN** the client receives an event carrying the new health state without re-fetching

### Requirement: Received data implies device health

Receiving a state update for a device SHALL mark that device's own health as `online` and refresh its last-updated timestamp. Stale persisted health SHALL never override the evidence of freshly arriving data.

#### Scenario: Data arrival clears device-level unhealth

- **WHEN** a state update arrives for a device previously reported unhealthy
- **THEN** the device's own health becomes `online` (its effective health still honors the owning integration's health)
