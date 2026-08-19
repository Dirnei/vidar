# Device Health Visibility

## Why

When an integration's connection to a device dies silently, Vidar today keeps showing the last-known values as if they were live: `Online` stays `true`, the worker heartbeat keeps reporting `running`, and nothing anywhere indicates the data is stale. This is the worst failure mode for a smart home platform — wrong data that looks right. It happened in production: the E3DC worker failed RSCP authentication every 35 seconds for six days (12,450+ retries) while the device page showed plausible, frozen energy values and status `running`, because the Akka.Streams `RestartWithBackoffFlow` swallowed every failure and no layer above it noticed.

## What Changes

- **Plugin health contract** in `PluginActorBase`: semantic status (`starting | running | degraded | error | stopped`) carried on the existing `ApplicationStatusUpdate` heartbeat, plus `ReportPluginHealthy()` / `ReportPluginUnhealthy(reason)` helpers.
- **Data-freshness watchdog** in `PluginActorBase`: `ExpectDataEvery(TimeSpan)` auto-flips the plugin to `error` when no `ReportState()` lands within ~3× the declared window, and auto-recovers on the next data. One line of code gives any polling bridge real health.
- **Heartbeat-timeout liveness** in the host: a plugin whose 15 s status heartbeat goes silent for ~45 s is marked unreachable — a crashed or stopped worker container flags all its devices with zero bridge code.
- **Per-device health reporting**: `ReportDeviceUnhealthy(deviceId, reason)` / `ReportDeviceHealthy(deviceId)` twin messages (extends today's one-way `DeviceOffline`, which has no recovery message and no reason).
- **Join-at-read device health**: the device read model computes `health` (`online | unreachable`), `healthReason`, and `lastUpdated` by joining twin-level health with plugin-level health (worst wins). No fan-out writes into twins when a plugin flaps.
- **Frontend visibility**: unhealthy devices show greyed/dimmed last-known values with a clear Offline/Error badge and relative "last updated" time on device cards and the detail page; the Applications page shows real worker health; a global header indicator shows "N devices unreachable".
- **Real connection-health detection in all 16 existing bridges**, using the mechanism that fits each transport (freshness watchdog for pollers, MQTT connection/availability events, per-device connect failures for local TCP/WS devices, token/webhook failures for cloud).

## Capabilities

### New Capabilities

- `platform/plugin-health`: plugin-level health — semantic status values, health-report helpers, data-freshness watchdog, host-side heartbeat-timeout liveness, and the requirement that every bridge detects and reports its real connection health.
- `platform/device-health`: device-level health — per-device health reports with reason and recovery, the join-at-read health model, and `health` / `healthReason` / `lastUpdated` exposure through the device API and SignalR events.
- `frontend/device-health-ui`: presentation — stale-value styling and badges on device cards and the detail page, real worker status on the Applications page, and the global unreachable-devices indicator.

### Modified Capabilities

_None — there are no main specs yet; all three capabilities are new._

## Impact

- **`src/Vidar.Core`**: `PluginActorBase` (status enum, health helpers, watchdog), new/extended twin messages (`DeviceUnhealthy`, `DeviceHealthy` with reason), `DeviceState` (`healthReason`).
- **`src/Vidar.Host`**: application-status actor (last-seen tracking + timeout sweep), `DeviceTwinActor` (health messages), device API read model (`health`, `healthReason`, `lastUpdated`), SignalR plugin-health-changed event.
- **All 16 `src/Vidar.Communication.*` workers**: wire transport-appropriate health detection (e3dc, unifi, spotify, dreo, tesla, zigbee2mqtt, ecowitt, dyson, roborock, loxone, bambu, samsung, shelly, homeconnect — plus any bridge merged before implementation starts).
- **`frontend/`**: device cards, device detail page, Applications page, global header indicator.
- **Tests**: `tests/` for watchdog, heartbeat sweep, read-model join, and per-bridge connection-loss paths where simulable.
- **No breaking API changes**: new fields are additive; existing `online` semantics are preserved and refined by the join.
