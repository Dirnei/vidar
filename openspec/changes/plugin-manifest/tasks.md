# Tasks

Build and test commands used below: `dotnet test <project> /p:NuGetAudit=false` for .NET, `npm run build` in `frontend/` for the frontend.

## 1. Core contract

- [x] 1.1 Add `src/Vidar.Core/Plugins/PluginManifest.cs` with `PluginManifest`, `PluginField`, `PluginFieldType`, `PluginAction`, `PluginActionKind`, `PluginField.IsSecret` and `PluginManifest.Default(pluginId)` as in design D1; verify with new `tests/Vidar.Core.Tests/Plugins/PluginManifestTests.cs` (default manifest shape, password implies secret)
- [x] 1.2 Add `src/Vidar.Core/Messages/InvokePluginAction.cs` with `InvokePluginAction`, `PluginActionResult`, `PluginActionOutcome`; verify `Vidar.Core` builds
- [x] 1.3 Extend `RegisterPlugin` with optional `PluginManifest? Manifest`; add `protected virtual PluginManifest Manifest` to `PluginActorBase` and send it on both registration paths; verify in `PluginActorBaseTests` that the registry probe receives the overridden manifest and the default one
- [x] 1.4 Add `Receive<InvokePluginAction>` and `protected virtual void OnAction(InvokePluginAction)` to `PluginActorBase` with the default `Error` "unknown action" reply; verify in `PluginActorBaseTests` (default reply, override reply reaches the asker)

## 2. Host storage and API

- [x] 2.1 Add `IPluginManifestRepository` + `MongoPluginManifestRepository` (collection `plugin_manifests`, id = plugin id), register the class map in `BsonClassMapRegistration` and the singleton in `Program.cs`; verify the host builds
- [x] 2.2 Make `PluginRegistryActor` upsert the manifest on `RegisterPlugin` when one is sent and leave the stored one untouched otherwise; verify in `PluginRegistryActorTests` (upsert called with manifest, not called when null)
- [x] 2.3 Make `PluginRegistryActor` reply `PluginActionResult(Error, …not available)` to the sender when a `RouteToPlugin` carrying `InvokePluginAction` targets an unregistered plugin; verify in `PluginRegistryActorTests`
- [x] 2.4 Add `Manifest` to `ApplicationResponse`; make `ApplicationsController` include manifests in list and single responses, union ids over configs, statuses and manifests, and fall back to `PluginManifest.Default`; verify in `ApplicationsControllerTests` (running plugin, stopped plugin with stored manifest, plugin with no manifest)
- [x] 2.5 Change `SettingsSecrets` to take the manifest's secret keys in addition to the marker fallback and pass them from `ApplicationsController` on GET and PUT; verify in `SettingsSecretsTests` (declared non-marker key redacted and preserved, undeclared marker key still redacted, nested JSON still redacted)
- [x] 2.6 Add `POST /api/applications/{id}/actions/{actionId}` per design D4 (404 unknown app/action, 400 missing required input, trim, drop unknown keys, 20 s ask, timeout → `error`, no logging of values); verify in `ApplicationsControllerTests` with one test per branch

## 3. Worker manifests

- [x] 3.1 Override `Manifest` in the Zigbee2Mqtt, UniFi, HomeConnect, E3dc, Ecowitt and Spotify bridges, transcribing their `APP_DEFS` entries from `frontend/src/pages/ApplicationsPage.tsx` including placeholders and defaults; verify each project builds and add one assertion per existing bridge test class that the manifest's field keys match the settings keys the bridge reads
- [x] 3.2 Override `Manifest` in the Shelly, Dyson, Roborock, Bambu, Samsung, Dreo and Loxone bridges (name, icon, description, no settings fields); verify each project builds
- [x] 3.3 Confirm no manifest construction uses a collection expression for `Settings`, `Actions` or `Inputs` (search `src/Vidar.Communication.*` for `Manifest` overrides); verify by a `PluginManifestTests` case that round-trips a manifest through Newtonsoft with `TypeNameHandling.All` and asserts no type name outside `Vidar.Core` / `System` appears

## 4. Actions in workers

- [x] 4.1 Write `tests/Vidar.Communication.Shelly.Tests/ShellyProbeTests.cs` from the branches of `DiscoverController.DiscoverShelly`: Gen1 relay, Gen1 dimmer, Gen1 roller, Gen1 meter-only, Gen2 switch, Gen2 light with power, Gen2 pm1, single cover, dual cover (two devices with `-0`/`-1` ids and channel names), named device, MAC as native id; verify they fail to compile or fail before 4.2
- [x] 4.2 Add `src/Vidar.Communication.Shelly/ShellyProbe.cs` as the pure port (design D5) and extend `ShellyHttpClient` with the `/shelly`, Gen1 `/status`, Gen1 `/settings` calls it needs; verify `ShellyProbeTests` pass
- [x] 4.3 Add the `add-device` action (input `host`, required) to the Shelly manifest and implement `OnAction` in `ShellyBridgeActor` (unreachable → `error`, already configured → `ok` with that message, else `Discover` per result → `ok`); delete the old `DiscoverShellyDevice` handler; verify in `ShellyBridgeActorTests` with a stubbed HTTP handler for the three outcomes
- [x] 4.4 Add the `add-device` action (`host` required, `accessCode` required secret) to Bambu, carry the reply target through `ProbeResult`, reply `ok`/`error`; remove the `DiscoverBambuDevice` handler; verify in the Bambu bridge tests (success reply, failure reply)
- [x] 4.5 Add the `add-device` action (`host` required) to Samsung replying `pending` with the Allow-prompt text; remove the `DiscoverSamsungDevice` handler; verify in the Samsung bridge tests
- [x] 4.6 Add the `rescan` action (kind `General`) to Spotify replacing the `RescanDevices` handler; update `SpotifyBridgeActorHealthTests` to send `InvokePluginAction("rescan", …)`; verify the Spotify tests pass

## 5. Frontend

- [x] 5.1 Add `PluginManifest`, `PluginField`, `PluginAction` types and `Application.manifest` to `frontend/src/types/index.ts`; add `invokeAction` to `api/client.ts`; verify `npm run build`
- [x] 5.2 Add `frontend/src/components/ManifestForm.tsx` (text, masked password with reveal, number, boolean toggle; label, placeholder, default, help) using the `frontend-design:frontend-design` skill and the existing field styles from `ApplicationsPage.tsx`; verify `npm run build`
- [x] 5.3 Rewrite `ApplicationCard` in `ApplicationsPage.tsx` to read name, icon, description and settings fields from `app.manifest` via `ManifestForm`; render `General` actions as buttons with the result message; delete `APP_DEFS`, `FieldDef`, `AppDef`, `getAppDef` and the Spotify rescan button; keep only the four wizard launchers and the Spotify Authorize button as `app.id` branches with a comment naming `host-vendor-extraction`; verify `npm run build` and that `grep -n "APP_DEFS" frontend/src` is empty
- [x] 5.4 Replace the Shelly, Bambu and Samsung forms in `DiscoveredPage.tsx` with one generated `AddDeviceForm` per `add-device` action of each enabled application (result styled by outcome, values kept on error, discovered list refreshed on `ok`/`pending` and again after a short delay for `pending`); delete `discoverShellyDevice`, `discoverBambuDevice`, `discoverSamsungDevice`, `rescanDevices` from `api/client.ts`; verify `npm run build` and that `grep -rn "discoverShelly\|discoverBambu\|discoverSamsung" frontend/src` is empty

## 6. Remove the old paths

- [x] 6.1 Delete `src/Vidar.Host/Api/DiscoverController.cs`, the `"shelly"` named `HttpClient` in `Program.cs`, `ApplicationsController.Rescan`, and `DiscoverShellyDevice.cs`, `DiscoverBambuDevice.cs`, `DiscoverSamsungDevice.cs`, `RescanDevices.cs` in `Vidar.Core/Messages`; verify `dotnet build Vidar.slnx /p:NuGetAudit=false` succeeds and `grep -rn "DiscoverShellyDevice\|DiscoverBambuDevice\|DiscoverSamsungDevice\|RescanDevices" src tests` is empty
- [x] 6.2 Update the "Integration Onboarding Convention" wording in `openspec/config.yaml` context and any doc under `docs/` that tells authors to add an `APP_DEFS` entry or a discover endpoint, pointing to the manifest instead; verify by `grep -rn "APP_DEFS\|api/discover" docs openspec/config.yaml` returning nothing

## 7. Integration check

- [x] 7.1 Run `dotnet test Vidar.slnx /p:NuGetAudit=false` and `npm run build` in `frontend/`; verify both are green
- [x] 7.2 Rebuild the full Docker stack and verify live: all 21 containers up, all 13 integrations register with their manifests and are served by the applications API, Samsung add-by-IP works against the real TV (verified 2026-12-04)

## Workflow follow-up

- Still to check live when possible: saving Zigbee2MQTT settings without retyping the password (bridge was offline on 2026-12-04), Shelly add-by-IP including an unreachable address, Bambu add-by-IP, Spotify rescan.
- Commit only after the user confirms the live check.
- Archive the change, then propose `host-vendor-extraction`.
