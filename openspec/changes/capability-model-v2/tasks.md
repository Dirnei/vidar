# Tasks

Build and test commands used below: `dotnet test <project> /p:NuGetAudit=false` for .NET, `npm run build` in `frontend/` for the frontend.

## 1. Core model

- [x] 1.1 Extend `ValueKind` with `Enum`, `Composite`, `Trigger` (appended, existing members keep their positions); add `Type`, `Kind`, `Step`, `Values`, `Fields` to `CapabilityDescriptor` and make `ValueKind` fall back to `Units.KindOf(Unit)`; add `CapabilityField` (design D1); verify with new `tests/Vidar.Core.Tests/Capabilities/CapabilityDescriptorTests.cs` (declared kind wins, fallback unchanged for every `UnitType`) and that existing `UnitsTests` still pass
- [x] 1.2 Add `CapabilityTypes` and `DeviceClasses` constant classes with the catalogue from design D2 and D3; verify `Vidar.Core` builds
- [x] 1.3 Add `CapabilityUpgrade.Upgrade` (design D4); verify with `CapabilityUpgradeTests`: one case per row of the D2 table, `power` by unit, `vacuum.*` passthrough, unknown key → `generic`, `Action` → `Trigger`, `light` without fields → composite `on` + `brightness`, declared type/kind/fields never overwritten, upgrade is idempotent
- [x] 1.4 Add `DeviceClassInference.Infer(capabilities, metadata)` (design D3); verify with `DeviceClassInferenceTests` covering every branch of today's `frontend/src/utils/deviceType.ts` plus climate, vacuum, fan, media player, camera, energy system, weather station and `unknown`
- [x] 1.5 Add `CommandValidator.Check` and `CommandCheck` (design D5); verify with `CommandValidatorTests`: one passing and one failing case per reason code, trigger with and without value, numeric choices, enum values, composite with one field, several fields, unknown field, non-commandable field, empty object, bare scalar to composite, `long` and `double` inputs both accepted for numbers
- [x] 1.6 Add `string? DeviceClass` to `DeviceDiscovered`, `DiscoveredDevice`, `DeviceConfiguration` and an optional `deviceClass` parameter to `PluginActorBase.Discover`; verify in `PluginActorBaseTests` that the published `DeviceDiscovered` carries the class and that omitting it publishes null

## 2. Host

- [x] 2.1 In `DiscoveryManagerActor`, upgrade incoming descriptors and resolve the device class (declared, else inferred) before persisting; extend `CapabilitiesSignature` with type, kind, step, values and fields; sync `DeviceClass` to an already-configured device; verify in the discovery manager tests (legacy descriptor stored upgraded, declared values kept, changed field list triggers a re-sync)
- [x] 2.2 Carry `DeviceClass` from discovered to configured device in `DiscoveredDevicesController`; add `deviceClass` to `DeviceResponse` and `DiscoveredDeviceResponse`, never null; verify in `DiscoveredDevicesControllerTests`
- [x] 2.3 Add the idempotent startup pass to `DataMigration` that upgrades descriptors and fills `DeviceClass` in stored devices and discovered devices (design D4); verify with a new test in `tests/Vidar.Host.Tests/Persistence` running the pass twice over in-memory fakes of the two repositories and asserting the second run writes nothing
- [x] 2.4 Replace `UnwrapJsonElement` in `DevicesController` with a converter that also turns a JSON object into a flat `Dictionary<string, object>`; run `CommandValidator.Check` in `SendCommand`, return `400 { code, message, capabilityKey }` on failure before telling the twin, forward `Normalized` otherwise; verify with new `tests/Vidar.Host.Tests/Api/DevicesControllerCommandTests.cs` (accepted scalar, accepted composite, each rejection returns 400 and tells nothing to the region)
- [x] 2.5 Add `VIDAR_COMMAND_VALIDATION` (`enforce` default, `warn`) read once at startup and injected into both command controllers; in `warn` log the violation and forward the original value; add the commented variable to `vidar-host` in `docker-compose.yml`; verify in `DevicesControllerCommandTests` (warn forwards and logs)
- [x] 2.6 Apply per-member validation in `GroupsController` command handling (forward to accepting members, 400 with the first reason only when none accepts); verify with a test for a mixed group and an all-rejecting group
- [x] 2.7 Add `capabilityType`, `deviceClass` and `roomId` query filters to `GET /api/devices` (design D8); verify with controller tests for each filter and their combination

## 3. Workers

- [x] 3.1 Zigbee2Mqtt: build light `Fields` in `ExposesMapper` from the light's exposed features, declare `update` and `action` kinds; make `BuildLightPayload` accept a field dictionary (`on`, `brightness`, `color_temp`, `color_h` + `color_s`); verify in `ExposesMapperTests` (on/off light, dimmable, colour-temperature, colour) and a new payload test per field
- [x] 3.2 Dreo and Dyson: declare `fan`, `fan.speed`, `fan.mode` types, light `Fields` per Dreo model, class `fan`; make Dreo's `BuildLight` accept a field dictionary; verify in the Dreo and Dyson model-registry and command-builder tests
- [x] 3.3 Loxone: declare `scene`, `climate.*`, `light.color`, `light.white`, `light.color_temperature`, `illuminance` types and a device class per control type; make `BuildLight` accept a field dictionary; verify in the Loxone control-mapper and command-builder tests
- [x] 3.4 Shelly: make the `light` command path accept a field dictionary (`on`, `brightness`); change no descriptor code; verify in `ShellyBridgeActorTests` with a dictionary-valued light command
- [x] 3.5 Samsung and Spotify: declare `media.*` types and classes `tv` / `media_player`; verify in their capability tests, and add a test per card asserting that every key passed to `cmd(...)` in `frontend/src/components/SamsungTvCard.tsx` and `SpotifyPlayerCard.tsx` is a commandable capability in the declared sets (keys listed literally in the test)
- [x] 3.6 Bambu and Roborock: declare classes `printer` / `vacuum` and correct kinds; add the same card-key test for `BambuPrinterCard.tsx` and `VacuumCard.tsx`; verify the tests pass
- [x] 3.7 HomeConnect, UniFi, E3dc, Ecowitt: declare types, the `operationState` enum values and device classes per design D7; add the card-key test for `ClimateCard.tsx` against the Loxone climate capabilities; verify each project's tests pass
- [x] 3.8 Confirm no descriptor code introduced in group 3 assigns `Values`, `Fields` or field `Options` with a collection expression; verify with a `Vidar.Core.Tests` case that round-trips a descriptor with fields through Newtonsoft with `TypeNameHandling.All` and asserts no type name outside `Vidar.Core` / `System`

## 4. Frontend

- [x] 4.1 Extend `CapabilityDescriptor`, `Device`, `DiscoveredDevice` in `frontend/src/types/index.ts` (design D9); replace `deriveDeviceType` in `utils/deviceType.ts` with a class-keyed label lookup and update `DiscoveredPage.tsx` and any filter using it; verify `npm run build` and that `grep -rn "deriveDeviceType" frontend/src` is empty
- [x] 4.2 Send light commands as objects in `DeviceRow.tsx`, `DeviceDetailPage.tsx` and `GroupDetailPage.tsx`; drive the light card's controls from `fields` instead of state sniffing; verify `npm run build` and that `grep -rn "JSON.stringify({ color" frontend/src` is empty
- [x] 4.3 Rework the generic renderer in `DeviceDetailPage.tsx` to switch on `valueKind`: generalise `EnumPicker` to string values, add the text input with send, render read-only composites field by field (use the `frontend-design:frontend-design` skill and the existing card styles); verify `npm run build`
- [x] 4.4 Show the rejection message next to the control and drop the optimistic value when `sendCommand` fails, in `DeviceRow.tsx` and `DeviceDetailPage.tsx`; verify `npm run build`

## 5. Integration check

- [x] 5.1 Run `dotnet test Vidar.slnx /p:NuGetAudit=false` and `npm run build` in `frontend/`; verify both are green
- [ ] 5.2 Rebuild the full Docker stack with `VIDAR_COMMAND_VALIDATION=warn`, exercise one device per integration (toggle, dim, colour, cover, vacuum action, TV volume, Spotify play, fan mode, climate target) and verify the host log shows no validation warnings; fix any descriptor that produces one
- [ ] 5.3 Switch to `enforce` and verify live: existing devices show unchanged with a device class and no re-onboarding; `GET /api/devices?capabilityType=light&roomId=<id>` returns that room's lights across integrations; an out-of-range command returns 400 with a readable message shown in the UI

## Workflow follow-up

- Rebase onto `plugin-manifest` once that change is on master, before the live check.
- Commit only after the user confirms the live check.
- Archive the change, then propose `plugin-ui-templates`.
