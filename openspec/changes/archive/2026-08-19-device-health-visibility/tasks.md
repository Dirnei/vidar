# Tasks — Device Health Visibility

## 1. Core health contract (Vidar.Core)

- [x] 1.1 Add `PluginStatus` closed set (`starting | running | degraded | error | stopped`) to Vidar.Core; keep the wire field on `ApplicationStatusUpdate` a string with defensive parsing (unknown → `running` + warning)
- [x] 1.2 Add `ReportPluginHealthy()` / `ReportPluginUnhealthy(reason)` helpers to `PluginActorBase` (wrappers over `PublishStatus` that preserve device count)
- [x] 1.3 Implement `ExpectDataEvery(TimeSpan)` freshness watchdog in `PluginActorBase`: fed by `ReportState()` and an explicit `DataReceived()` tick, flips to `error("no data received for …")` after 3× interval, restores the last explicitly-set status on data resume; re-armable on config change — with TestKit tests for flag, recover, and restore-last-status
- [x] 1.4 Add `DeviceUnhealthy(deviceId, reason)` / `DeviceHealthy(deviceId)` twin messages plus `ReportDeviceUnhealthy` / `ReportDeviceHealthy` base helpers; keep `DeviceOffline` as alias; add `HealthReason` to `DeviceState`

## 2. Host aggregation and API

- [x] 2.1 Host application-status actor: track `lastSeen` per plugin, 15 s sweep timer, synthesize unreachable after 45 s silence, restore announced status on next heartbeat — with tests
- [x] 2.2 `DeviceTwinActor`: handle `DeviceUnhealthy`/`DeviceHealthy` (persist `Online` + `HealthReason`); `DeviceStateUpdate` clears the reason; keep `LastUpdated` in the in-memory twin so reads don't need Mongo
- [x] 2.3 Device read path: expose `health` (`online | unreachable`), `healthReason`, `lastUpdated` on device list + detail responses, joined at read time with the owning plugin's health (worst wins) — with tests for the join
- [x] 2.4 SignalR: emit `PluginHealthChanged` on plugin transitions and `DeviceHealthChanged` on device-level transitions; applications API returns semantic status + reason (including synthesized unreachable)

## 3. Bridge wiring — polling transports

- [x] 3.1 E3DC: `ExpectDataEvery(pollInterval)` from settings; verify against the live broken unit that status shows `error` with elapsed time
- [ ] 3.2 Tesla: watchdog on the Fleet API poll cadence; poll failure handler reports plugin unhealthy with the API error
- [x] 3.3 UniFi: watchdog on `pollIntervalSeconds`; HTTP poll failures report unhealthy
- [x] 3.4 Spotify: on-demand/gated polling — report unhealthy on auth/API failure (watchdog only while polling is active)
- [x] 3.5 Dreo: watchdog on its poll/event cadence; cloud auth failures report unhealthy

## 4. Bridge wiring — MQTT transports

- [x] 4.1 Zigbee2MQTT: broker connection events → plugin health; `bridge/state` + per-device availability topics → device health
- [x] 4.2 Ecowitt: broker connection events → plugin health; watchdog on the station's report interval
- [x] 4.3 Dyson, Roborock, Loxone (sidecar bridges): broker connection events → plugin health; sidecar availability/LWT topics → plugin or device health where published
- [x] 4.4 Bambu: per-printer direct MQTT connection state → device health

## 5. Bridge wiring — local and cloud transports

- [x] 5.1 Samsung: connect/command failures → `ReportDeviceUnhealthy`, success paths → `ReportDeviceHealthy` (closes the known stale-power gap)
- [x] 5.2 Shelly: per-device reachability failures → device health
- [x] 5.3 HomeConnect: token-refresh/webhook-registration failures → plugin `error` with reason

## 6. Frontend

- [x] 6.1 Client health model: store plugin-health map from `PluginHealthChanged`, selector computing effective device health (device ∧ plugin, worst wins), re-sync on SignalR reconnect
- [x] 6.2 Device cards + detail page (use frontend-design skill): dimmed values, offline/error badge, relative "last updated", reason; live recovery without reload
- [x] 6.3 Applications page: semantic status + reason, error styling for `error`/unreachable
- [x] 6.4 Global header indicator: "N devices unreachable" chip from the selector, hidden when zero, click → filtered unreachable-devices list

## 7. Verification

- [x] 7.1 Full solution build + all tests green (`/p:NuGetAudit=false` locally), frontend `npm run build` green
- [x] 7.2 Full Docker stack rebuild; live E2E: E3DC device shows unreachable with reason and dimmed 6-day-old values; stop one worker container → its devices flip unreachable within 45 s and the global indicator appears; restart → recovery without reload
