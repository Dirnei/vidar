# Tasks

Build and test commands used below: `dotnet test <project> -p:NuGetAudit=false` for .NET (dash form; Git Bash mangles `/p:`), `npm run build` in `frontend/` for the frontend.

## 1. Core contract

- [x] 1.1 Extend `PluginManifest` (`DeviceSettings`, `OAuth`), `PluginField` (`Options`), `PluginFieldType` (`Select` appended), `PluginActionKind` (`Step` appended), `PluginActionResult` (`Details`, `Next`) and add `PluginOAuth`, `PluginFieldOption`, `PluginActionNext` per design D1; verify in `tests/Vidar.Core.Tests/Plugins/PluginManifestTests.cs` (defaults unchanged, Newtonsoft round trip with `TypeNameHandling.All` still shows no type name outside `Vidar.Core` / `System`)
- [x] 1.2 Add `UpdatePluginSettings` and `PluginActorBase.SaveSettings(set, remove, enabled)`; verify in `PluginActorBaseTests` that the registry probe receives the message with the plugin's id
- [x] 1.3 Add `ManifestOnly` to `RegisterPlugin` and `PluginActorBase.AnnounceManifest()`; add `Detail` to `ApplicationStatusUpdate` and `PluginActorBase.SetStatusDetail`; verify in `PluginActorBaseTests` (manifest-only registration sent, detail present on the next published status and on heartbeats)
- [x] 1.4 Add `Reason` to `SnapshotResult` and a default `CaptureSnapshot` handler in `PluginActorBase` replying an empty result; verify in `PluginActorBaseTests`
- [x] 1.5 Change `RegisterDeviceForPolling` to `(DeviceId, CommunicationType, NativeId, Capabilities, Settings)` with non-null `Settings` (design D7) and fix every construction site so the solution compiles; verify `dotnet build Vidar.slnx -p:NuGetAudit=false`

## 2. Host

- [x] 2.1 Handle `UpdatePluginSettings` in `PluginRegistryActor` (remove, set, enabled, upsert, notify plugin with `IntegrationConfigChanged`) and skip the `PluginRegistered` reply for `ManifestOnly` registrations; verify in `PluginRegistryActorTests` (merge result, config created when absent, plugin notified, manifest-only upserts without registrations)
- [x] 2.2 Change `ApplicationsController.Update` to merge: keep stored settings, overwrite only manifest-declared keys, ignore undeclared request keys; return `detail` from the status in `ApplicationResponse`; verify in `ApplicationsControllerTests` (toggle with empty body keeps an undeclared token, declared key updated, undeclared request key ignored, detail returned)
- [x] 2.3 Stop dropping undeclared keys in the action endpoint and map `Details` / `Next` into the response, turning a `Next.ActionId` missing from the manifest into outcome `error`; verify in `ApplicationsControllerTests`
- [x] 2.4 Rework `OAuthController` to use `manifest.OAuth` (404 when absent, settings override the declared endpoint and scopes) and delete `KnownIntegrations` and the endpoint map; verify by updating `tests/Vidar.Host.Tests/Api/OAuthControllerTests.cs` and `OAuth/OAuthControllerSpotifyTests.cs`
- [x] 2.5 Rework `SnapshotController` per design D6 and make `PluginRegistryActor` reply an empty `SnapshotResult` for an unregistered plugin; remove the `"protect"` `HttpClient` from `Program.cs`; verify with new `tests/Vidar.Host.Tests/Api/SnapshotControllerTests.cs` (image → 200 JPEG, empty → 503 with reason, timeout → 504)
- [x] 2.6 Remove the `"shelly"` branches from `PluginRegistryActor.BuildRegistrations` and `DiscoveredDevicesController`; in `DevicesController.UpdateSettings` accept only manifest-declared `DeviceSettings` keys, persist, and re-send the registration on any change; verify in `PluginRegistryActorTests`, `DiscoveredDevicesControllerTests` and a new device-settings test (declared key re-registers, undeclared key → 400 and nothing stored)
- [x] 2.7 Add `RoomMappingsController` (`GET /api/room-mappings?pluginId=`, `PUT /api/room-mappings`) over the generic labels and switch `DiscoveredDevicesController` to them (design D8); verify by porting `tests/Vidar.Host.Tests/Loxone/LoxoneRoomMappingTests.cs` and `Api/DiscoveredDevicesRoomMappingTests.cs` to the generic endpoint and keys, including create-room and unmap
- [x] 2.8 Add the idempotent `DataMigration` pass renaming the Loxone room keys and adding `externalScope` in device settings and discovered metadata; verify with a test that runs it twice and asserts the second run changes nothing and existing mappings still resolve

## 3. Sign-in flows in the workers

- [x] 3.1 Dyson: move `DysonCloudClient` and `DysonModels` into `Vidar.Communication.Dyson` and their tests into `tests/Vidar.Communication.Dyson.Tests`; declare `sign-in` and `verify` actions; implement them with `PipeTo` and captured sender; store exactly the keys `DysonController` writes; set the status detail; verify with moved client tests plus a bridge test asserting the `UpdatePluginSettings` payload for a successful verify, the `Next` of `sign-in`, and the error message for a rejected code
- [x] 3.2 Roborock: move `IRoborockAuth` / `SidecarRoborockAuth` into the worker and its tests alongside; declare `sign-in`, `sign-in-code`, `enter-code`; keep the rate-limit and rejected-sign-in wording from `RoborockController.AuthError`; verify with a bridge test per flow asserting the stored keys equal those `RoborockController.PersistAndNotify` writes
- [x] 3.3 Dreo: move `IDreoAuth` / `SidecarDreoAuth` and tests into the worker; declare `sign-in`; verify with a bridge test asserting the stored keys equal those `DreoController` writes
- [x] 3.4 Loxone: move `ILoxoneSidecar` / `LoxoneSidecar` and tests into the worker; declare `add-miniserver` and `remove-miniserver` (Select over current Miniservers, manifest computed from settings, `AnnounceManifest()` after each change); emit `externalRoomId`, `externalRoomName`, `externalScope` on discovery; verify with bridge tests (add replaces an entry with the same serial, remove drops it, stored `miniservers` JSON has the shape `LoxoneController` writes, discovery carries the generic labels)
- [x] 3.5 Move `ROBOROCK2MQTT_URL`, `DREO2MQTT_URL`, `LOXONE2MQTT_URL` from `vidar-host` to the three workers in `docker-compose.yml` and read them in the workers' `Program.cs`; fix the compose comments that say "the host calls"; verify with `docker compose config -q` exiting 0

## 4. Other workers

- [x] 4.1 For each worker that read `reg.Host` or `reg.Generation` (Shelly, Bambu, Samsung and any other found by searching `src/Vidar.Communication.*` for `\.Host\b` and `\.Generation\b` on a registration), read from `Settings` instead and confirm from the accept path in `DiscoveredDevicesController` that the key is present in stored settings; delete the dead `RegisterShellyDevice`; verify each affected project's tests pass, updating registrations built in tests
- [x] 4.2 Declare `DeviceSettings` (`host`) in the Shelly, Bambu and Samsung manifests; verify in their manifest tests
- [x] 4.3 UniFi: handle `CaptureSnapshot` for `protect-` native ids in `UniFiBridgeActor` through `UniFiProtectApiClient`, moving the request built in `SnapshotController`; verify with a test using a stubbed HTTP handler (image returned, console unreachable → empty result with reason)
- [x] 4.4 Spotify and Home Connect: declare `OAuth` with today's default endpoint and scopes; verify in their manifest tests

## 5. Frontend

- [x] 5.1 Extend the manifest types in `frontend/src/types/index.ts` (`select` + options, `step`, `deviceSettings`, `oauth`, result `details` / `next`, `Application.detail`), add the `select` renderer to `ManifestForm.tsx`, add room-mapping client functions for `/api/room-mappings`; verify `npm run build`
- [x] 5.2 Add `frontend/src/components/ActionDialog.tsx` (design D9) using the `frontend-design:frontend-design` skill and the existing modal styles; verify `npm run build`
- [x] 5.3 Rework `ApplicationsPage.tsx`: actions with inputs open `ActionDialog`, show `app.detail`, show Authorize when `manifest.oauth` is present, show the generic `RoomMappingSection` when the application has external rooms, remove every `app.id` branch and wizard import; verify `npm run build` and that `grep -n "app.id ===\|app.id !==" frontend/src/pages/ApplicationsPage.tsx` is empty
- [x] 5.4 Replace the Shelly-only host block in `DeviceDetailPage.tsx` with a `ManifestForm` over the plugin's `deviceSettings`; verify `npm run build` and that `grep -n "communicationType === 'shelly'" frontend/src` is empty
- [x] 5.5 Delete the four `*OnboardingPage.tsx` files, the `dyson*`, `roborock*`, `dreo*`, `loxone*` functions in `api/client.ts` and the vendor types in `types/index.ts`; verify `npm run build` and that `grep -rniE "onboarding|dysonGet|roborockGet|dreoGet|loxoneGet" frontend/src` is empty

## 6. Remove the old host paths

- [x] 6.1 Delete `Api/DysonController.cs`, `RoborockController.cs`, `DreoController.cs`, `LoxoneController.cs`, the `Dyson/`, `Roborock/`, `Dreo/`, `Loxone/` folders under `src/Vidar.Host`, their registrations and usings in `Program.cs`, and the now-empty host test folders; verify `dotnet build Vidar.slnx -p:NuGetAudit=false` and that `grep -rniE "dyson|roborock|dreo|loxone|shelly|bambu|unifi|spotify|homeconnect|samsung" src/Vidar.Host --include=*.cs` returns only comments, if anything
- [x] 6.2 Update `openspec/config.yaml` context and any doc under `docs/` that describes a host-side onboarding endpoint or a frontend wizard as part of adding an integration; verify by reading the changed passages against design D4

## 7. Integration check

- [x] 7.1 Run `dotnet test Vidar.slnx -p:NuGetAudit=false` and `npm run build` in `frontend/`; verify both are green
- [ ] 7.2 Rebuild the full Docker stack and verify live: Loxone, Dreo and Roborock still run on their stored accounts without signing in again; toggling one of them off and on keeps it connected; each card shows its status detail; the Loxone room-mapping section lists the same rooms and mappings as before; a UniFi camera snapshot and a Bambu snapshot load; changing a Shelly's address on its device page re-registers it; Spotify Authorize opens the consent page
- [ ] 7.3 Verify one sign-in end to end through the generic dialog on an account that can be reconnected safely (suggested: Dreo), including the found-devices list

## Workflow follow-up

- Rebase onto whatever Track B has landed before the live check.
- Commit only after the user confirms the live check.
- Archive the change. Track A is then complete; `plugin-wire-contract` follows once Track B is done too.
