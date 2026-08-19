# Design — Device Health Visibility

## Context

See proposal.md — Why. Current mechanics that shape the design:

- `PluginActorBase.PublishStatus(status, deviceCount, error)` already publishes `ApplicationStatusUpdate` on the `application-status` pubsub topic and re-announces it on a 15 s heartbeat timer (added for the pubsub subscription race). Status is a free-form string; bridges publish `"running"` unconditionally on a timer.
- `DeviceTwinActor` sets `Online = true` on every `DeviceStateUpdate` and `Online = false` only on an explicit `DeviceOffline` message. There is no recovery message, no reason, and no staleness logic. `DeviceState.LastUpdated` exists but is not exposed by the API.
- The E3DC incident showed that bridge-internal retry machinery (`RestartWithBackoffFlow` in the `E3dc.Net` client) can hide connection failures from the bridge actor entirely — the bridge cannot rely on being told about failures; it must observe the absence of data.
- 16 provider bridges exist across four transport shapes: polling (e3dc, unifi, spotify, dreo, tesla), MQTT via broker/sidecar (zigbee2mqtt, ecowitt, dyson, roborock, loxone, bambu), local per-device TCP/WS (samsung, shelly), cloud webhook/OAuth (homeconnect).

## Goals / Non-Goals

**Goals:**
- A single, small health contract that every bridge uses; bridges own the semantics, the platform owns aggregation and presentation.
- Zero-bridge-code coverage for the two most common failure modes: dead worker (heartbeat timeout) and silent poller (freshness watchdog).
- Health readable at any time by joining two existing sources — no new persistence, no fan-out writes.

**Non-Goals:**
- Health-change notifications/automation events (layer on later via the existing pubsub events).
- Historical health/uptime tracking.
- Host-side generic staleness heuristics for event-driven devices — silence from a device without a declared cadence is judged only via its integration's health.

## Decisions

### 1. Join-at-read effective health (over cascade-into-twins)

Effective device health = worst of (twin's own health, owning plugin's health), computed in the device read path and when emitting SignalR events. Alternative — writing `Online=false` into every twin when a plugin goes unhealthy — was rejected: N persisted writes per flap, and a missed recovery write leaves permanently wrong state. The join is recomputed on every read and cannot desync. Host already knows each device's `CommunicationType`, so the join is a dictionary lookup.

### 2. Reuse the `application-status` channel (over a new health channel)

Plugin health rides the existing `ApplicationStatusUpdate` heartbeat — same topic, same re-announce machinery, same host-side actor. Status becomes a closed set (`starting | running | degraded | error | stopped`) plus the existing free-form `Error` reason. A new `PluginStatus` enum lives in `Vidar.Core`; the wire message keeps the string field for compatibility and parses defensively (unknown → `running` + log warning), so old workers and the new host can coexist mid-rollout.

### 3. Freshness watchdog in `PluginActorBase` (over per-bridge timers)

`ExpectDataEvery(TimeSpan interval)` arms a base-class timer; every `ReportState()` call feeds it. If no data lands within 3× the interval, the base publishes `error` with "no data received for {elapsed}"; the next `ReportState` publishes recovery. Rationale: the E3DC failure proved bridges can't be trusted to notice silence themselves, and the base class already intercepts `ReportState`. Bridges with a config-driven poll interval call it once with the configured value (and again on `OnConfigChanged`). The watchdog only ever *degrades* status — a bridge that explicitly reported `error` is not flipped to `running` by mere data arrival for a *different* concern; recovery restores the bridge's last explicitly-set status.

### 4. Heartbeat-timeout liveness in the host status actor

The host actor that consumes `application-status` records `lastSeen` per plugin and runs a 15 s sweep timer; `now - lastSeen > 45 s` ⇒ synthesized unreachable state (kept separate from the last announced status so a late heartbeat restores it exactly). This piggybacks on the heartbeat that already exists for the pubsub race — no new worker-side code.

### 5. Per-device health messages extend the `DeviceOffline` pattern

New twin messages `DeviceUnhealthy(deviceId, reason)` and `DeviceHealthy(deviceId)`; `DeviceOffline` is kept as a thin alias (or migrated) for source compatibility. Twin persists `Online` + new `HealthReason` in `DeviceState`. `DeviceStateUpdate` continues to imply `Online = true` and clears the reason — arriving data is the strongest health evidence.

### 6. SignalR: plugin-health events, client-side join for the indicator

On plugin health transitions the host emits one `PluginHealthChanged(pluginId, health, reason)` event; per-device `DeviceHealthChanged` events are emitted only for device-level transitions. The frontend holds the device list (with each device's integration id) and the plugin-health map, computes effective health in one selector, and derives the global "N devices unreachable" counter from it. This avoids emitting N device events per plugin flap while keeping every surface live.

### Per-bridge detection matrix

| Bridge | Mechanism |
|---|---|
| e3dc, tesla, unifi, spotify, dreo | `ExpectDataEvery(pollInterval)`; poll/HTTP failure handlers additionally `ReportPluginUnhealthy` with the concrete error |
| zigbee2mqtt, ecowitt, dyson, roborock, loxone | MQTT client connection lost/restored → plugin health; sidecar availability topics (z2m `bridge/state` + per-device availability) → device health where published |
| bambu | direct MQTT connection state per printer → device health |
| samsung, shelly | per-device connect/command failure → `ReportDeviceUnhealthy`; success path reports healthy (closes the known Samsung stale-power gap) |
| homeconnect | token-refresh or webhook-registration failure → plugin `error`; event stream silence handled by watchdog if a cadence exists |

## Risks / Trade-offs

- [Watchdog false positives on legitimately quiet pollers (e.g. cloud API returning unchanged data that a bridge dedupes before `ReportState`)] → the freshness feed counts *received* data, not *changed* state: bridges feed the watchdog on every successful poll cycle (`ReportState` or an explicit `DataReceived()` tick), so dedup doesn't starve it.
- [Health flapping on jittery connections spamming status transitions] → transitions are edge-triggered off the heartbeat state machine; 3× interval and 3-missed-heartbeat thresholds give inherent hysteresis. No extra damping until observed necessary.
- [Mid-rollout mixed versions (old worker, new host)] → status parsing is defensive (Decision 2); missing declaration of a data interval simply means no watchdog, never a crash.
- [Per-bridge wiring errors across 16 bridges] → each bridge change is small and testable in isolation; the heartbeat timeout is the safety net that catches a bridge whose own detection is wrong but whose worker dies.
- [Frontend join drift (device list stale w.r.t. plugin map)] → both come from the same store and re-sync on SignalR reconnect; worst case is a briefly wrong counter, corrected on next event.

## Migration Plan

Additive, single deploy of the full stack (per project convention). No data migration: existing `DeviceState` documents lack `HealthReason` (null = none), `Online` semantics unchanged. Rollback = redeploy previous images; new fields are ignored by old code.

## Open Questions

None — remaining choices (exact badge styling, indicator placement in the header) are implementation-level and resolved during frontend work with the frontend-design skill.
