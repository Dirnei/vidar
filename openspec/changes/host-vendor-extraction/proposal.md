# Proposal

## Why

After `plugin-manifest`, the host and frontend still contain four integrations by name. `DysonController`, `RoborockController`, `DreoController` and `LoxoneController` (plus `DysonCloudClient` and three sidecar clients wired in `Program.cs`) run each vendor's sign-in inside the host and write that vendor's settings; four hand-written wizards (about 1,870 lines) drive them. `OAuthController` has a hardcoded list of two integrations, `SnapshotController` branches on `bambu` and `unifi` and calls UniFi Protect itself, registration carries Shelly's `Host` and `Generation` as fields with `pluginId == "shelly"` checks in three places, and room mapping reads a `loxoneRoomUuid` key. Saving any of the four account-based cards from the generic form also sends empty settings and overwrites stored credentials. Second change of Track A; it finishes removing vendor knowledge from the host and the setup UI.

## What Changes

- **Multi-step actions.** An action result can carry detail lines and name a follow-up action with values to carry forward, so a sign-in with a code, or "sign in, then list what was found", is expressed by the plugin and rendered by one generic dialog. New action kind `step` (only reachable as a follow-up) and new field type `select` with choices.
- **Plugin-owned settings.** A plugin can ask the host to store a patch to its own settings (tokens, device lists, Miniserver list). The host merges it and notifies the plugin as for any settings change.
- **Settings saves merge.** Saving from the UI only replaces the keys the manifest declares; everything else a plugin stored is kept. This fixes the credential-wiping save.
- **Runtime manifest updates.** A plugin can re-announce its manifest while running, for example to refresh the choices of a `select` input.
- **Status detail.** A plugin can attach a short detail line to its status ("Connected as a@b.c · 3 devices"), shown on its card.
- **Vendor sign-in moves into the workers.** Dyson, Roborock, Dreo and Loxone declare their flows as actions and talk to their cloud or sidecar themselves.
- **OAuth is declared.** A plugin declares that it uses the OAuth redirect flow and its default endpoints in the manifest; the host serves any plugin that does.
- **Snapshots are generic.** The host asks the owning plugin for a snapshot; UniFi fetches its own camera image.
- **Device settings are declared.** The manifest lists per-device settings (Shelly's address); changing one re-registers the device with its plugin. Registration no longer has `Host` and `Generation` fields.
- **Room mapping is generic.** Any plugin can label discovered devices with an external room; mapping endpoints are no longer Loxone-named.
- **BREAKING** (HTTP API): `/api/dyson/*`, `/api/roborock/*`, `/api/dreo/*`, `/api/loxone/*` are removed; room mapping moves to `/api/room-mappings`.
- **BREAKING** (cluster wire): `RegisterDeviceForPolling` loses `Host` and `Generation`; `PluginActionResult` and `ApplicationStatusUpdate` gain optional members. Full-stack rebuild as usual.
- **BREAKING** (stored data, migrated automatically): Loxone device keys `loxoneRoomUuid` / `loxoneRoomName` are renamed to `externalRoomId` / `externalRoomName`.

Out of scope: capability descriptors and device cards (Track B), the wire serializer (`plugin-wire-contract`), the sidecars themselves (`tools/*2mqtt` are unchanged).

## Capabilities

### New Capabilities
- `platform/external-room-mapping`: how an integration tells the platform which external room a device belongs to and how those rooms are mapped to Vidar rooms.
- `platform/device-snapshots`: how a still image is requested from whichever integration owns a camera-capable device.

### Modified Capabilities
- `platform/plugin-manifest`: field types gain `select`; action kinds gain `step`; action results gain detail lines and a follow-up; new requirements for plugin-owned settings, merging saves, runtime manifest updates, status detail, declared OAuth and declared device settings.
- `frontend/plugin-driven-setup`: new requirements for the generic action dialog with follow-up steps, the status detail line, the authorize control, device settings on the device page and the room-mapping section; no built-in wizards remain.

## Impact

- `src/Vidar.Core`: `PluginManifest` (OAuth, device settings, `Select`, `Step`), `InvokePluginAction` result, new `UpdatePluginSettings` message, `ApplicationStatusUpdate.Detail`, `RegisterDeviceForPolling` signature, `PluginActorBase` helpers (`SaveSettings`, `AnnounceManifest`, snapshot default).
- `src/Vidar.Host`: delete `Api/DysonController.cs`, `RoborockController.cs`, `DreoController.cs`, `LoxoneController.cs`, the `Dyson/`, `Roborock/`, `Dreo/`, `Loxone/` folders and their DI and `HttpClient` registrations; new `RoomMappingsController`; `ApplicationsController` (merge on save), `PluginRegistryActor` (settings patches, registration shape), `OAuthController`, `SnapshotController`, `DevicesController`, `DiscoveredDevicesController`, `DataMigration`.
- Workers: Dyson, Roborock, Dreo, Loxone gain their sign-in code and actions; UniFi gains snapshot fetching; Shelly, Bambu, Samsung read address and generation from device settings only; Spotify and Home Connect declare OAuth.
- `docker-compose.yml`: `ROBOROCK2MQTT_URL`, `DREO2MQTT_URL`, `LOXONE2MQTT_URL` move from `vidar-host` to the respective workers.
- `frontend`: delete the four `*OnboardingPage.tsx` files and the vendor functions and types; new generic action dialog and room-mapping section; `ApplicationsPage.tsx`, `DeviceDetailPage.tsx`, `api/client.ts`, `types/index.ts`.
- Tests: `tests/Vidar.Host.Tests/{Dyson,Roborock,Dreo,Loxone}` move to the worker test projects.
- Parallel work: Track B (`capability-model-v2`) is being implemented at the same time. Both touch `DevicesController`, `DiscoveredDevicesController`, `PluginActorBase` and `DeviceDetailPage.tsx` in different regions; whichever lands second is rebased.
- UX: the four polished wizards are replaced by a generic dialog. Function is preserved; vendor-specific layout and copy beyond what a manifest carries is not.
