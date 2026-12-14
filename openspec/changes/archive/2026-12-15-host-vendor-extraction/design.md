# Design

## Context

See proposal.md for motivation. State of the code on master after `plugin-manifest`:

- `PluginManifest(DisplayName, Icon, Description, Settings, Actions)`, `PluginField` with `PluginFieldType { Text, Password, Number, Boolean }`, `PluginAction(Id, Label, Kind, Inputs, Description)` with `PluginActionKind { General, AddDevice }`. `InvokePluginAction(ActionId, Values)` → `PluginActionResult(Outcome, Message)`. The action endpoint trims values and drops keys that are not declared inputs.
- Host vendor code: `DysonController` + `Dyson/DysonCloudClient` (real cloud API), `RoborockController` + `Roborock/SidecarRoborockAuth`, `DreoController` + `Dreo/SidecarDreoAuth`, `LoxoneController` + `Loxone/LoxoneSidecar`. Each controller calls the vendor, then writes `ApplicationConfig.Settings` under keys such as `account.email`, `account.userData`, `account.manifest`, `miniservers`, sets `Enabled = true`, and tells the plugin `IntegrationConfigChanged`. Each has a `GET account` that derives "connected / email / device count" from those settings, and maps upstream HTTP failures to user-facing messages.
- `ApplicationsController.Update` replaces `config.Settings` with the request body. The generic form sends only manifest-declared keys, so a save or toggle on Dyson, Roborock, Dreo or Loxone stores `{}`.
- `OAuthController`: `KnownIntegrations = ["homeconnect", "spotify"]` and a per-id default authorize endpoint map; otherwise it already works from settings.
- `SnapshotController`: `bambu` → `Ask` the plugin with `CaptureSnapshot(nativeId)`; `unifi` → the host reads UniFi's `host` and `apiKey` settings and calls UniFi Protect through the `"protect"` `HttpClient`.
- `RegisterDeviceForPolling(DeviceId, CommunicationType, NativeId, Host, Generation, Capabilities, Settings)`. `PluginRegistryActor` and `DiscoveredDevicesController` fill `Host` with the device's `host` for Shelly and its friendly name for everyone else. Shelly reads `Host` and `Generation`; Bambu and Samsung read `Settings["host"]` with `Host` as fallback. `DevicesController.UpdateSettings` re-registers only Shelly devices when `host` changes. The device page shows the host field only for Shelly.
- Room mapping: `RoomMapping(PluginId, Serial, ExternalRoomId, ExternalRoomName, VidarRoomId)` and its repository are already generic. `LoxoneController` reads `loxoneRoomUuid` / `loxoneRoomName` / `serial` from discovered metadata and device settings; `DiscoveredDevicesController` applies a mapping on accept using `loxoneRoomUuid`.
- Frontend: four `*OnboardingPage.tsx` wizards, their `client.ts` functions and types, `app.id` branches in `ApplicationsPage.tsx` for wizard launchers, account lines, `LoxoneRoomMappingSection` and the Spotify authorize button.

## Goals / Non-Goals

**Goals:**
- No file in `src/Vidar.Host` or `frontend/src` names an integration, apart from tests and custom device cards (cards are Track B's concern).
- Existing accounts keep working: the settings keys each worker already reads stay exactly as they are.
- Every flow the four wizards support stays possible.

**Non-Goals:**
- Changing the sidecars (`tools/*2mqtt`) or their HTTP contracts.
- Reproducing the wizards' bespoke layout.
- Moving secrets out of `ApplicationConfig.Settings` into a vault.

## Decisions

### D1. Manifest and result extensions (Core)

```csharp
public sealed record PluginManifest(
    string DisplayName, string Icon, string Description,
    List<PluginField> Settings, List<PluginAction> Actions,
    List<PluginField>? DeviceSettings = null,
    PluginOAuth? OAuth = null);

public sealed record PluginOAuth(string AuthorizeEndpoint, string Scopes);

public enum PluginFieldType { Text, Password, Number, Boolean, Select }   // Select appended
public sealed record PluginFieldOption(string Value, string Label);
// PluginField gains: List<PluginFieldOption>? Options = null

public enum PluginActionKind { General, AddDevice, Step }                // Step appended

public sealed record PluginActionResult(
    PluginActionOutcome Outcome, string Message,
    List<string>? Details = null,
    PluginActionNext? Next = null);
public sealed record PluginActionNext(string ActionId, Dictionary<string, string> Values);
```

All additions are optional trailing parameters or appended enum members, so existing call sites compile unchanged. The host validates `Next.ActionId` against the manifest and turns an unknown id into outcome `error`.

The action endpoint stops dropping undeclared keys: carried values must reach the follow-up. It still trims, still checks `Required` on declared inputs only, still never logs values.

*Alternative considered:* server-side flow state (the host remembers the challenge id). Rejected: carrying values through the client keeps the host stateless and is what the Dyson wizard does today.

### D2. Plugin-owned settings

```csharp
public sealed record UpdatePluginSettings(
    string PluginId,
    Dictionary<string, string> Set,
    List<string>? Remove = null,
    bool? Enabled = null);
```

`PluginActorBase.SaveSettings(set, remove, enabled)` sends it to the registry. `PluginRegistryActor` loads the config (creating it when absent), applies `Remove` then `Set`, applies `Enabled` when given, upserts, and tells the plugin `IntegrationConfigChanged` with the result. The plugin therefore reacts to its own save through the existing `OnConfigChanged` path, exactly as it reacts today when the host controller saved.

`ApplicationsController.Update` changes from replace to merge: stored settings are kept, then every key declared in `manifest.Settings` is overwritten from the request (with `PreserveRedacted` as today); undeclared request keys are ignored.

*Alternative considered:* a separate "plugin state" collection. Rejected: the workers already read these values from `Settings`, and moving them would be a data migration for no user-visible gain.

### D3. Runtime manifest and status detail

- `PluginActorBase.AnnounceManifest()` re-sends `RegisterPlugin` with the current `Manifest`. `Manifest` stays a virtual property, so a plugin whose manifest depends on state (Loxone's Miniserver list) computes it on access. The registry already upserts on every `RegisterPlugin`; it must not re-send `PluginRegistered` with all device registrations for a pure manifest refresh, so `RegisterPlugin` gains `bool ManifestOnly = false`.
- `ApplicationStatusUpdate` gains `string? Detail = null`; `PluginActorBase.SetStatusDetail(string?)` stores it and republishes. `ApplicationsController` returns it as `detail`.

### D4. The four sign-in flows as actions

Settings keys are unchanged, so no account has to reconnect.

| Plugin | Actions | Stores via `SaveSettings` |
|---|---|---|
| Dyson | `sign-in` (General; `region` Select, `email`) → Next `verify` (Step; `password`, `otp`; carries `region`, `email`, `challengeId`) | `account.email`, `account.token`, `account.manifest` — the keys `DysonController` writes today, `Enabled = true` |
| Roborock | `sign-in` (General; `email`, `password`); `sign-in-code` (General; `email`) → Next `enter-code` (Step; `code`; carries `email`) | `account.email`, `account.userData`, `account.manifest`, `Enabled = true` |
| Dreo | `sign-in` (General; `email`, `password`) | the keys `DreoController` writes today, `Enabled = true` |
| Loxone | `add-miniserver` (General; `host`, `user`, `password`); `remove-miniserver` (General; `serial` Select over current Miniservers) | `miniservers` JSON, `Enabled = true`; calls `AnnounceManifest()` afterwards |

Each final step returns `Details` with one line per found device or Miniserver (name and model), replacing the wizards' result lists. Each plugin sets its status detail from its settings ("Connected as … · N devices", "2 Miniservers: …"), replacing the four `GET account` endpoints. Upstream failures keep their current user-facing wording, moved from the controllers' error mapping into the plugins' action replies.

Code moves, not rewrites:
- `Vidar.Host/Dyson/DysonCloudClient.cs`, `DysonModels.cs` → `Vidar.Communication.Dyson`.
- `SidecarRoborockAuth`, `SidecarDreoAuth`, `LoxoneSidecar` and their interfaces → the respective worker projects, registered there with the sidecar base address from `ROBOROCK2MQTT_URL` / `DREO2MQTT_URL` / `LOXONE2MQTT_URL`, which move to those services in `docker-compose.yml`.
- Workers that gain an `HttpClient` receive it through their bridge's `Props`, as `ShellyBridgeActor` does.
- Action handlers run their HTTP calls off the actor thread and `PipeTo(Self)` with the captured sender, the pattern `BambuBridgeActor` uses for its probe. Never use `Self` or `Sender` after an `await` inside the actor.

The ask timeout for actions stays 20 s; sign-in calls get a 15 s HTTP timeout.

### D5. OAuth declared in the manifest

`OAuthController` drops `KnownIntegrations` and the default-endpoint map. It loads the manifest: no `OAuth` → 404. Authorize endpoint and scopes come from settings `oauthAuthorizeEndpoint` / `oauthScopes` when set, else from `manifest.OAuth`. Spotify and Home Connect declare `OAuth` with the values that are hardcoded or defaulted today; their `oauthAuthorizeEndpoint` / `oauthScopes` settings fields stay as optional overrides.

### D6. Snapshots

`SnapshotController` becomes: load device → `Ask<SnapshotResult>(RouteToPlugin(device.CommunicationType, CaptureSnapshot(nativeId)), 20 s)` → JPEG, 503 when the result has no image, 504 on timeout. `SnapshotResult` gains `string? Reason = null` for the 503 body. `PluginActorBase` answers `CaptureSnapshot` with an empty result by default, so a plugin without cameras yields 503. The registry replies an empty `SnapshotResult` for an unregistered plugin, as it does for actions.

`UniFiBridgeActor` handles `CaptureSnapshot` for `protect-<mac>` native ids using `UniFiProtectApiClient` and its own settings; the snapshot call currently in the host moves into that client. The host's `"protect"` `HttpClient` (with its certificate-validation bypass) is removed.

### D7. Registration without `Host` and `Generation`

`RegisterDeviceForPolling(Guid DeviceId, string CommunicationType, string NativeId, List<CapabilityDescriptor> Capabilities, Dictionary<string, string> Settings)`. `Settings` becomes non-null.

- Shelly reads `Settings["host"]` and `Settings["generation"]`. Both are already in stored device settings: the host builds today's `Host` and `Generation` arguments from them.
- Bambu and Samsung drop their `reg.Host` fallback.
- Other plugins that read `reg.Host` as a friendly name read `Settings["friendly_name"]` with `NativeId` as fallback. Whether accepted devices carry `friendly_name` in settings is checked per plugin (task 4.1); where it is only in discovered metadata, `DiscoveredDevicesController` already copies metadata into settings on accept, and the startup migration backfills nothing unless that check finds a gap.
- `PluginRegistryActor.BuildRegistrations` and `DiscoveredDevicesController` lose their `"shelly"` branches.
- `DevicesController.UpdateSettings`: accept only keys in the plugin manifest's `DeviceSettings` (400 otherwise), persist, and re-send the registration to the plugin whenever something changed. The `"shelly"` check goes.
- Shelly declares `DeviceSettings = [host]`; Bambu and Samsung declare `host` as well, since both already honour a changed address on re-registration.
- The dead `RegisterShellyDevice` message and handler are deleted.

### D8. Generic room mapping

- Standard labels in discovered metadata and device settings: `externalRoomId`, `externalRoomName`, `externalScope`. Loxone emits these instead of `loxoneRoomUuid`, `loxoneRoomName`, and in addition to `serial` (which Loxone still needs for itself); `externalScope` equals the serial.
- New `RoomMappingsController`: `GET /api/room-mappings?pluginId=` (the room list `LoxoneController.GetRooms` builds today, over the generic keys) and `PUT /api/room-mappings` with `{ pluginId, scope, externalRoomId, externalRoomName, vidarRoomId?, createRoomName? }` (the logic of `PutRoomMapping`, including create-room and unmap).
- `DiscoveredDevicesController` applies mappings using the generic keys.
- `DataMigration`: idempotent pass renaming `loxoneRoomUuid` → `externalRoomId`, `loxoneRoomName` → `externalRoomName` and adding `externalScope` from `serial` in `devices.Settings` and `discovered_devices.Metadata`. `RoomMapping.Serial` keeps its name in storage and is exposed as `scope` in the API.

### D9. Frontend

- `components/ActionDialog.tsx`: runs an action through follow-ups (D1). Holds carried values, shows accumulated messages and detail lines, stays on a failed step. Uses `ManifestForm`, which gains a `select` renderer.
- `ApplicationsPage.tsx`: every `General` action with inputs opens `ActionDialog`; without inputs it runs on click as today. `app.detail` under the description. Authorize button when `app.manifest.oauth` is present. `components/RoomMappingSection.tsx` (generalised from `LoxoneRoomMappingSection`) shown when `GET /api/room-mappings?pluginId=` returns rows. All `app.id` branches removed.
- `DeviceDetailPage.tsx`: the Shelly-only host block becomes a `ManifestForm` over the device plugin's `deviceSettings`, fed from `getApplications()`.
- Deleted: `DysonOnboardingPage.tsx`, `RoborockOnboardingPage.tsx`, `DreoOnboardingPage.tsx`, `LoxoneOnboardingPage.tsx`, the `dyson*`, `roborock*`, `dreo*`, `loxone*` functions in `api/client.ts`, and the `DysonDevice`, `RoborockDevice`, `DreoDevice`, `BambuPrinter`, `Loxone*` types.

## Risks / Trade-offs

- [A worker now holds the user's vendor password in memory during sign-in] → it did transit the host before; nothing is persisted that is not persisted today, and action values are never logged.
- [Moving sign-in breaks an account that works] → settings keys are byte-for-byte the same, the moved clients keep their tests, and each plugin gets a test that an action's `SaveSettings` payload equals what the old controller wrote.
- [Merge-on-save keeps a key forever] → plugins remove their own keys through `Remove`; a manual reset is "disable, then sign in again", as today.
- [Generic dialog is plainer than the wizards] → accepted; every step, message and result list is preserved.
- [Runtime manifest refresh re-registers devices] → `ManifestOnly` flag skips the `PluginRegistered` reply.
- [Rename of Loxone room keys while Loxone is live] → host migration runs before the workers register; the Loxone worker emits only the new keys; `externalScope`/`serial` both present keeps Loxone's own lookups working.
- [Track B edits the same controllers] → regions differ (command path vs settings path); rebase resolves.
- [UniFi snapshot path has no automated test against a real Protect console] → unit test with a stubbed HTTP handler plus the live check.

## Migration Plan

1. Core extensions and base-class helpers (additive).
2. Host: settings patches, merge-on-save, OAuth and snapshot generalisation, room-mapping controller, device-settings rule, migration pass.
3. Workers: move clients, add actions, status detail; UniFi snapshot; registration shape.
4. Frontend: dialog, sections, deletions.
5. Delete host vendor controllers, folders, DI lines; move compose variables.
6. Full-stack rebuild. First start renames the Loxone room keys.

Rollback: revert and rebuild. The renamed room keys are not understood by the old code, so a rollback after first start also needs the two keys renamed back; the migration test documents the mapping.
