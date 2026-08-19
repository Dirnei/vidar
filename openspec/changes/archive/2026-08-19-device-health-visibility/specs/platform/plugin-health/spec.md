# Plugin Health

## Purpose

Ensures every integration worker detects and reports the real health of its connection to the outside world, so the platform never mistakes a silently broken integration for a running one.

## ADDED Requirements

### Requirement: Semantic plugin status

Each integration SHALL report its status as one of `starting`, `running`, `degraded`, `error`, or `stopped`, with an optional human-readable reason. The status SHALL reflect the integration's actual ability to exchange data with its devices, not merely that its process is alive. The current status and reason of every integration SHALL be queryable through the applications API.

#### Scenario: Healthy integration reports running

- **WHEN** an integration is connected and exchanging data with its devices
- **THEN** its status is `running` with no error reason

#### Scenario: Broken connection reports error with reason

- **WHEN** an integration's connection to its device or backend fails and cannot be re-established
- **THEN** its status becomes `error` with a reason describing the failure (e.g. "no data received for 6d")

### Requirement: Data-freshness watchdog

An integration that produces device data on a known cadence SHALL declare its expected data interval. When no device data has been produced for 3× the declared interval, the integration SHALL be reported as `error` with a reason stating how long data has been missing. When data resumes, the status SHALL recover automatically without a restart.

#### Scenario: Silent poller flagged

- **WHEN** an integration declares a 5-second data interval and produces no device data for more than 15 seconds
- **THEN** its status becomes `error` with a reason indicating no data has been received

#### Scenario: Automatic recovery on data resume

- **WHEN** a watchdog-flagged integration produces device data again
- **THEN** its status returns to `running` without operator intervention

### Requirement: Heartbeat-timeout liveness

The host SHALL track the last time each integration announced its status. When an integration has not announced for 45 seconds (three missed 15-second heartbeats), the host SHALL treat that integration as unreachable — equivalent to `error` — with a reason indicating the worker is not responding. A subsequent announcement SHALL restore the integration's reported status.

#### Scenario: Crashed worker flagged without bridge code

- **WHEN** an integration worker's container crashes or is stopped
- **THEN** within 45 seconds the host reports that integration as unreachable, and all of its devices as unhealthy per the device-health capability

#### Scenario: Worker restart restores status

- **WHEN** a previously unreachable worker announces its status again
- **THEN** the host reports the announced status and the unreachable flag is cleared

### Requirement: Transport-appropriate health detection in every integration

Every integration SHALL detect connection failures using a mechanism appropriate to its transport: data-freshness for polling transports, connection/availability events for MQTT-based transports, connection failures for per-device local TCP/WebSocket transports, and authentication/webhook failures for cloud transports. An integration SHALL NOT report `running` while its transport is demonstrably unable to deliver device data.

#### Scenario: Stream-internal failures surface

- **WHEN** an integration's underlying connection fails repeatedly inside a self-restarting stream or retry loop
- **THEN** the integration's reported status still becomes `error` — internal retry machinery does not mask the failure

#### Scenario: MQTT broker connection lost

- **WHEN** an MQTT-based integration loses its broker connection or its sidecar publishes an offline availability state
- **THEN** the integration (or the affected devices) are reported unhealthy
