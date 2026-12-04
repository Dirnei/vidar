# SmartThings Integration — Spec & Plan

**Status:** Draft for approval (2026-07-12). No code until signed off.
**Scope decision:** Generic SmartThings → Vidar integration (TV, fridge, anything in the account).
**Transport:** Push via SmartApp webhook. **Auth:** Durable SmartApp OAuth (install `authToken` + `refreshToken`, auto-refresh).
**Topology:** `smartthings2mqtt` sidecar runs on the public VPS (reuses the existing `lksn` network + `hub.leberkas.org` registry); it publishes to Vidar's **local EMQX** over `lksn`. The Vidar worker + host stay local.

Reuses the prototype in `C:\code\fridge` (`Fridge.SmartThings.Bridge`, `Fridge.Shared/SmartThingsClient.cs`, models) as the starting point.

---

## 1. Why

The existing `Vidar.Communication.Samsung` integration is control-rich but **state-poor**: with the TV off it can't read power, can't onboard (add-by-IP needs the TV on for the Allow prompt), and can only fire an unconfirmed WoL packet. SmartThings is cloud-side, so it reports power/volume/input/playback and accepts commands regardless of local reachability or power. Going generic makes it a reusable SmartThings→Vidar bridge (the fridge is already in the account).

## 2. Architecture

```
SmartThings Cloud
   │  (HTTPS webhook: PING/CONFIRMATION/CONFIGURATION/INSTALL/UPDATE/EVENT)
   ▼
┌──────────────────────────── VPS (public, lksn network) ────────────────────────────┐
│  smartthings2mqtt  (ASP.NET minimal API, from Fridge.SmartThings.Bridge)            │
│   • webhook lifecycle + wildcard capability subscription on INSTALL                 │
│   • durable OAuth token store (authToken/refreshToken, auto-refresh) ── NEW         │
│   • inbound:  DEVICE_EVENT  → publish smartthings2mqtt/<deviceId>/<cap>/<attr>       │
│   • outbound: subscribe smartthings2mqtt/<deviceId>/set → ST REST SendCommand ── NEW │
│   • device catalog: GetDevices → publish smartthings2mqtt/<deviceId>/$manifest ── NEW│
└─────────────────────────────────────────┬───────────────────────────────────────────┘
                                           │  MQTT over lksn
                                           ▼
┌──────────────────────────── Local (Vidar stack) ─────────────────────────────────────┐
│  EMQX  ◄──►  Vidar.Communication.SmartThings  (native Akka worker, port 4069)          │
│                • PluginActorBase; Discover → DiscoveryManager → accept → child actor    │
│                • capability mapper (ST capability → Vidar capability)                   │
│                • command builder (Vidar command → smartthings2mqtt/<id>/set)            │
│  Vidar.Host  ── nothing integration-specific (generic applications/actions API)        │
│  frontend    ── nothing integration-specific (manifest-driven card + action dialog)     │
└────────────────────────────────────────────────────────────────────────────────────────┘
```

## 3. Components

### 3.1 `smartthings2mqtt` sidecar (VPS)
Port of `Fridge.SmartThings.Bridge`, with additions:
- **Keep:** webhook lifecycle (`PING`, `CONFIRMATION`, `CONFIGURATION`, `INSTALL`/`UPDATE`, `EVENT`), `CreateSubscriptionAsync` (wildcard `attribute=*`), `SmartThingsClient` REST surface, event→MQTT publish (retained, QoS1).
- **NEW — durable OAuth:** persist per-install `authToken`+`refreshToken` to a volume-backed token store; refresh against the ST OAuth token endpoint using SmartApp `clientId`/`clientSecret` before expiry; use the install token (not a PAT) for all REST.
- **NEW — outbound commands:** subscribe `smartthings2mqtt/<deviceId>/set`; translate to `SendCommandAsync`.
- **NEW — device manifest:** on install/refresh, `GetDevices` + `GetDeviceStatus`, publish a retained `smartthings2mqtt/<deviceId>/$manifest` (label, manufacturer, components→capabilities) so the worker can discover without ST API access.
- Config via env (matches fridge): `SmartThings__*`, `Mqtt__*`, plus new `SmartThings__ClientId/ClientSecret`, `SmartThings__TokenStorePath`.

### 3.2 `Vidar.Communication.SmartThings` worker (local, Akka port **4069**)
Follows the integration-onboarding convention:
- `Program.cs` (role `communication-smartthings`, `VIDAR_AKKA_PORT` default 4069).
- `SmartThingsBridgeActor` : `PluginActorBase` — subscribes to `smartthings2mqtt/#`, parses `$manifest` → `DiscoverSmartThingsDevice`, routes state to device actors, status heartbeat.
- `DiscoverSmartThingsDevice` message + host `DiscoveryManager` acceptance → child `SmartThingsDeviceActor` per accepted device.
- `SmartThingsCapabilities` — map ST capabilities → Vidar capabilities:
  | ST capability | Vidar capability |
  |---|---|
  | `switch` | `switch`/`power` (bool) |
  | `audioVolume` | `volume` (0–100) |
  | `mediaInputSource` | `input` (Options dropdown) |
  | `tvChannel` | `channel` |
  | `mediaPlayback` | `playback` (play/pause/stop) |
  | `switchLevel` | `brightness` |
  | `temperatureMeasurement` | `temperature` (sensor) |
  | `contactSensor`/`refrigeration`… | mapped per device as encountered |
  Unmapped capabilities are ignored in v1 (logged).
- `SmartThingsCommandBuilder` — Vidar command → `smartthings2mqtt/<id>/set` payload `{capability, command, arguments}`. Reuse the `long`-boxing fix pattern (see Dreo/Spotify volume bug).

### 3.3 Host
> Updated by `host-vendor-extraction`: an integration no longer gets a host-side onboarding
> controller. The host holds no per-integration endpoint, client or settings handling.

- No SmartThings code in the host. The worker's manifest declares its settings fields (bridge topic base, …) and any actions; the generic applications API renders and relays them.
- Discovered ST devices are listed and accepted through the generic discovered-devices pipeline. To get room mapping on accept, the worker labels its discovery metadata with `externalRoomId` / `externalRoomName` / `externalScope`; the generic `/api/room-mappings` endpoints and the accept path do the rest.
- The Applications entry (status, enable/disable, status detail line) comes from the manifest and the worker's status announcements.

### 3.4 Frontend
> Updated by `host-vendor-extraction`: there are no per-integration onboarding wizards any more.

- No SmartThings wizard. Anything the user has to enter is a manifest settings field or the input of a manifest action; a multi-step flow is a `General` action whose result names a `Step` follow-up, run by the generic action dialog. The SmartApp registration steps (register app in ST developer workspace, set webhook URL to the VPS bridge, enter `clientId`/`clientSecret`) go into the manifest description / field help and `docs/smartthings-deployment.md`.
- Prefer existing generic device cards; only add a custom card if a device type needs it (defer).

## 4. OAuth token lifecycle (the new durable part)
1. User registers a **WebHook SmartApp** in the SmartThings developer workspace, target URL = VPS bridge `/webhook`, scopes `r:devices:*`, `x:devices:*`, `r:locations:*`, `r:installedapps:*`.
2. On `INSTALL`/`UPDATE`, bridge stores `authToken`+`refreshToken` (per `installedAppId`) in the token store.
3. Before REST calls, bridge checks expiry; if near, refreshes via `POST https://auth-global.api.smartthings.com/oauth/token` (`grant_type=refresh_token`, `client_id`/`client_secret`), persists the rotated tokens.
4. PAT path retained only as a dev fallback (env-gated).

## 5. MQTT contract
- `smartthings2mqtt/<deviceId>/$manifest` (retained) — device metadata + capability list.
- `smartthings2mqtt/<deviceId>/<capability>/<attribute>` (retained) — state, payload `{value, unit, timestamp}`.
- `smartthings2mqtt/<deviceId>/set` — command in, payload `{capability, command, arguments}`.
- `smartthings2mqtt/$bridge/status` — bridge online/offline (LWT).

## 6. Decisions & deferred
- **TV local-key hybrid — DECIDED (a):** keep `Vidar.Communication.Samsung` (local WebSocket) as a **separate** device for low-latency remote-key presses when the TV is on, alongside the SmartThings device. No merge in v1. The Samsung work already on master stays as-is.
- **Broker topology — DEFERRED to post-implementation infra (owner):** owner will stand up an **EMQX on the VPS** and sort how the local Vidar stack consumes it (worker connects to VPS broker, or MQTT-bridge VPS↔local EMQX). The MQTT contract below is broker-agnostic, so implementation is unblocked.
- **Token store — DECIDED:** bridge-local volume on the VPS (file, like Vidar's `spotify-token.json`).
- **Port 4069** reserved for this worker (after Samsung 4068; Onkyo 4066 + Teams 4067 are still unmerged/planned).

## 7. Task plan (ordered, TDD where it applies)
1. ✅ Scaffold `smartthings2mqtt` sidecar from `Fridge.SmartThings.Bridge` (webhook + client + models).
2. ✅ Durable OAuth token store + refresh (`Auth/TokenStore`, `TokenRefresher`, `TokenProvider`, `SmartThingsAuthHandler`).
3. ✅ Outbound command subscribe (`smartthings2mqtt/+/set`) → `SendCommand`.
4. ✅ Device-manifest publish + state seed (`DeviceManifestPublisher`).
5. ✅ `Vidar.Communication.SmartThings` worker (port 4069, role, Dockerfile, compose, MQTT creds).
6. ✅ `SmartThingsCapabilities` mapper (TDD).
7. ✅ `SmartThingsBridgeActor` — subscribe `smartthings2mqtt/#`, parse `$manifest` → discover, route state, pre-accept state cache flush.
8. ✅ (Folded into the bridge — no per-device child actor needed; single MQTT projection.)
9. ✅ `SmartThingsCommandBuilder` (TDD, incl. **long-boxing guard** with a volume=0 regression test).
10. ✅ Discovery is automatic (push manifests via MQTT); host is generic — no `DiscoverSmartThings` message/controller needed.
11. ✅ Host: **no code** — generic ApplicationsController. Compose service entry only.
12. ✅ Frontend: one `INTEGRATIONS` entry (no wizard — discovery is automatic).
13. ✅ Full solution build + full test suite (36 new SmartThings tests) green; both Docker images build; frontend builds.
14. ⏳ **Live E2E (owner, morning):** register SmartApp, install, verify TV + fridge state/commands. Needs VPS EMQX + SmartApp (see `docs/smartthings-deployment.md`).

## 8. Non-goals (v1)
- Custom per-device frontend cards (reuse generic).
- SmartThings scenes/automations/rules.
- Merging the local Samsung WebSocket and the SmartThings TV into a single device.
