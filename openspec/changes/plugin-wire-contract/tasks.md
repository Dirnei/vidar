# Tasks

Build and test commands used below: `dotnet test <project> -p:NuGetAudit=false` for .NET, `npm run build` in `frontend/` for the frontend.

## 1. Core wire types

- [x] 1.1 Add `Vidar.Core.Wire.CapabilityValue` with its five kinds, implicit conversions, `From(object?)`, `ToObject()` and accessors (design D3), plus its System.Text.Json converter; verify with new `tests/Vidar.Core.Tests/Wire/CapabilityValueTests.cs` (each kind round-trips through JSON; boxed `int` / `long` / `double` / `decimal` become `Number`; `JsonElement` and nested dictionaries convert; unsupported type throws naming the type)
- [x] 1.2 Add `IVidarWire`, `WireProtocol.Version = 1` and `WireManifests` (design D1); mark every remotely sent record in `Vidar.Core.Messages` and `Vidar.Core.Plugins` and list it in the table; verify with a test that every `IVidarWire` type in the assembly has exactly one manifest and every manifest one type
- [x] 1.3 Add `VidarWireSerializer` (id 4201) with the `IActorRef` converter, string enums, ignored unknown properties and the nested-message envelope (design D2); verify in a TestKit test that `RegisterPlugin` with a live `IActorRef` and a `RouteToPlugin` wrapping `RegisterDeviceForPolling` round-trip through `system.Serialization`, and that an unknown manifest throws an error containing the manifest and the protocol version
- [x] 1.4 Change `DeviceCommand`, `DeviceStateUpdate`, `DeviceStateChanged` to `CapabilityValue` and `RouteToPlugin.Message` to `IVidarWire` (design D4); add the typed `ReportState` overload to `PluginActorBase`; verify `dotnet build src/Vidar.Core` succeeds and `PluginActorBaseTests` pass
- [x] 1.5 Add golden samples `tests/Vidar.Core.Tests/Wire/Golden/<manifest>.json` and the golden round-trip test (design D8); verify it passes, and that renaming a member of one record locally makes it fail naming that manifest (revert the rename)

## 2. Handshake

- [x] 2.1 Add `ProtocolVersion` to `RegisterPlugin` (defaulting to `WireProtocol.Version`) and the `PluginRejected` message; have `PluginRegistryActor` refuse a different version, set the application status to error with the two versions in the detail, and not hand out devices (design D5); verify with new tests in `tests/Vidar.Host.Tests/Actors/` for match, mismatch, and "commands are not routed to a refused plugin"
- [x] 2.2 Handle `PluginRejected` in `PluginActorBase` (log reason, retry registration every 60 seconds); verify in `PluginActorBaseTests` with a probe registry that answers `PluginRejected`

## 3. Host boundaries

- [x] 3.1 Convert at the device twin, the device and group command endpoints, history writers and state pushes between `CapabilityValue` and stored / REST values (design D4), keeping `DeviceState.States`, history entries and REST payloads unchanged; verify `dotnet test tests/Vidar.Host.Tests -p:NuGetAudit=false` passes and a new test asserts a command sent as JSON `0` reaches the plugin probe as `Number` zero and is stored as it is today
- [x] 3.2 Automation, threshold and any other host code that reads or sends capability values: switch to the accessors; verify `grep -rnE "Value is (long|int|double|bool|string)" src/Vidar.Host` is empty and host tests pass

## 4. Shared bootstrap

- [x] 4.1 Add `Vidar.Core.Hosting.VidarClusterHosting` with `AddVidarCluster` and `AddVidarPlugin` (design D7), including the serializer binding and pub-sub restricted to role `vidar`; verify with a TestKit-free unit test that the produced configuration contains the serializer binding for `IVidarWire`, both roles and the pub-sub role
- [x] 4.2 Move `src/Vidar.Host/Program.cs` to `AddVidarCluster`; verify host tests pass and the host's roles still include `host`

## 5. Workers

For each worker: replace the `AddAkka` block in `Program.cs` with `AddVidarPlugin`, keeping its id, role, default port and bridge actor name; replace every CLR type match on a command or state value with `CapabilityValue` accessors; update its tests. Verify with that worker's test project.

- [x] 5.1 Shelly, Zigbee2MQTT, E3/DC, Ecowitt
- [x] 5.2 Loxone, Dreo, Roborock, Dyson
- [x] 5.3 Spotify, Samsung, Bambu, UniFi, Home Connect
- [x] 5.4 Verify `grep -rnE "\.Value is |WithDistributedPubSub|WithShardRegionProxy" src/Vidar.Communication.*` returns nothing, and that each worker's default port in the helper call equals the one in its previous `Program.cs` (list them in the report)

## 6. Documentation and integration check

- [x] 6.1 Write `docs/plugin-wire-contract.md`: message table with manifests, value kinds, evolution rules (design D6), how to add a message, how to bump the protocol version; update the "new integration" section of the repository's contributor documentation to show the `AddVidarPlugin` call
- [x] 6.2 Run `dotnet test Vidar.slnx -p:NuGetAudit=false` and `npm run build` in `frontend/`; verify all are green
- [ ] 6.3 Rebuild the full Docker stack and verify live: every application reaches the status it had before; device discovery, state updates and health events arrive; a light, a cover, a fan speed set to 0, Spotify volume 0 and a vacuum action work; the seed node's log shows no `Cannot find serializer` lines after start; host and worker logs show no serialization errors
- [ ] 6.4 Verify the handshake live: build one worker with `WireProtocol.Version` overridden to 2 through a test-only environment switch, confirm its application card shows the version mismatch and its devices are not commanded, then restore it

## Workflow follow-up

- Requires `plugin-ui-templates` on master before work starts.
- Commit, then archive. This is the last change of the plugin-platform rework.
