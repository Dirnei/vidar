# Design

## Context

Messages in `src/Vidar.Core/Messages` and `src/Vidar.Core/Plugins` are plain records sent over Akka.Remote with the default Newtonsoft serializer (type names in the payload). `DeviceCommand`, `DeviceStateUpdate` and `DeviceStateChanged` carry `object Value`; `RouteToPlugin` carries `object Message`; `RegisterPlugin` carries an `IActorRef`. Known hazards documented in the project: collection expressions inside messages break deserialization, enums must be append-only, boxed `long` versus `double` in command builders. Every worker's `Program.cs` repeats the same `AddAkka` block (remoting, clustering, SBR, pub-sub, shard proxy, singleton proxy). The seed node is the stock `petabridge/lighthouse` image; it has no pub-sub serializer and logs `Cannot find serializer with id [9]` for each mediator gossip, because pub-sub is not restricted by role.

All containers are always rebuilt and restarted together, so there is never a mixed-version cluster during an upgrade.

## Goals / Non-Goals

**Goals:** a wire format that does not depend on CLR names or collection types; typed capability values; a detectable protocol mismatch; one bootstrap call per worker; tests that catch accidental contract changes.

**Non-Goals:** cross-language plugins, binary formats or performance tuning, changing MongoDB documents or REST shapes, mixed-version rolling upgrades.

## Decisions

### D1 Wire messages are marked and named in one table

`Vidar.Core.Wire.IVidarWire` marks every record that crosses between a plugin and the host. `WireManifests` is an explicit two-way table of manifest string to type (`"DeviceCommand.v1" ↔ typeof(DeviceCommand)`), written out by hand. No reflection scan: a message added without a table entry fails the contract test (D8) instead of silently getting a name derived from its class.

Alternative considered: derive names from attributes on each record. Rejected: a single table shows the whole contract in one place and makes version bumps reviewable.

### D2 A dedicated JSON serializer

`VidarWireSerializer : SerializerWithStringManifest` (serializer id 4201) is bound to `IVidarWire`. It uses System.Text.Json with: enums as strings, unknown properties ignored, a converter for `IActorRef` (serialized actor path, resolved through the actor system's provider), and the `CapabilityValue` converter (D3). A wire message nested in another (`RouteToPlugin.Message`, `PluginRegistered.Registrations`) is written as `{ "manifest": ..., "payload": ... }` when its static type is `IVidarWire`, and inline when its static type is concrete.

An unknown manifest throws a `SerializationException` naming the manifest and the local protocol version, so the log says what is wrong.

Consequences: the collection-expression hazard and the append-only enum rule no longer apply to wire messages (they still apply to MongoDB documents). Akka's own messages (cluster, sharding, pub-sub envelopes) keep their built-in serializers.

Alternative considered: keep Newtonsoft and add round-trip tests only. Rejected: type names stay in the payload, so the format remains tied to the source layout.

### D3 `CapabilityValue`

A closed, immutable type in `Vidar.Core.Wire` with five kinds: `Number` (double), `Boolean`, `Text`, `Object` (`IReadOnlyDictionary<string, CapabilityValue>`), `None` (trigger commands). JSON form is the natural JSON value (`21.5`, `true`, `"auto"`, `{"brightness":50}`, `null`).

- Implicit conversions from `bool`, `double`, `int`, `long`, `string` keep `ReportState(id, "temperature", 21.5)` compiling.
- `CapabilityValue.From(object?)` accepts boxed numerics, `JsonElement`, `IDictionary<string, object>` and BSON-originated values, and throws `ArgumentException` naming the CLR type for anything else. `ToObject()` returns `double`, `bool`, `string`, `Dictionary<string, object>` or `null`.
- Accessors: `TryGetNumber`, `TryGetBoolean`, `TryGetText`, `TryGetField(name, out CapabilityValue)`, and `AsInt32()` which rounds a number. Plugins use these instead of `is long` / `is double` matching.

Every integer becomes a double on the wire; this matches what `capability-model-v2` already does at the host boundary.

### D4 Message changes

- `DeviceCommand.Value`, `DeviceStateUpdate.Value`, `DeviceStateChanged.Value`: `object` → `CapabilityValue`.
- `RouteToPlugin.Message`: `object` → `IVidarWire`.
- `PluginActorBase.ReportState(Guid, string, object)` stays as a convenience overload that calls `CapabilityValue.From`; a typed overload is added and preferred.
- The host converts at three boundaries only: REST command input → `CapabilityValue` (after validation), device twin → MongoDB (`ToObject()`), MongoDB / twin → REST and SignalR-style pushes (`ToObject()`). `DeviceState.States`, history entries and REST payloads keep their current shapes.

### D5 Protocol version handshake

`WireProtocol.Version` is an integer constant in `Vidar.Core` (starts at 1). `RegisterPlugin` gains `ProtocolVersion`. `PluginRegistryActor` compares it with its own:

- equal: register as today;
- different: do not register, answer `PluginRejected(PluginId, Reason)`, and set the application status to error with the detail "Built for plugin protocol N; this platform uses M".

`PluginActorBase` logs the reason on `PluginRejected` and retries registration every 60 seconds instead of its normal interval. A worker from before this change cannot be detected this way (its messages do not deserialize at all); that case only shows up in the host log through the D2 error text. Accepted, because all containers are rebuilt together.

### D6 Evolution rules

Documented in `docs/plugin-wire-contract.md` and enforced by D8:

- Within a manifest version, only add members that have a default. Readers ignore unknown properties.
- Removing, renaming or changing the meaning or type of a member requires a new manifest (`DeviceCommand.v2`) and a bump of `WireProtocol.Version`. The old manifest stays readable for one protocol version through an upcast function registered in `WireManifests`.
- Enum members are matched by name; renaming a member is a breaking change, appending or reordering is not.

### D7 Shared bootstrap

`Vidar.Core.Hosting.VidarClusterHosting`:

- `AddVidarCluster(this AkkaConfigurationBuilder, VidarNodeOptions)`: SBR HOCON, remoting, clustering with roles `[<node role>, "vidar"]`, serializer binding, `WithDistributedPubSub("vidar")`. Used by host and workers.
- `AddVidarPlugin(this IServiceCollection, string pluginId, int defaultPort, Func<IServiceProvider, Props> bridge)`: reads `VIDAR_CLUSTER_SEED`, `VIDAR_HOSTNAME`, `VIDAR_AKKA_PORT` (falling back to `defaultPort`), calls `AddVidarCluster` with role `communication-<pluginId>`, adds the device-twin shard proxy and the plugin-registry singleton proxy, and starts the bridge actor under the name each worker uses today.

Restricting pub-sub to role `vidar` keeps the mediator from gossiping to the seed node, which has no such role. Actor names and roles of existing workers do not change; each worker's current bridge actor name is passed through where it differs from `<pluginId>-bridge`.

### D8 Contract tests

`tests/Vidar.Core.Tests/Wire/`:

- every `IVidarWire` type in `Vidar.Core` has exactly one manifest, and every manifest maps to a type;
- for each manifest, a golden file `Golden/<manifest>.json` holds a sample; the test deserializes it, serializes it again and compares with the file, through the real serializer inside a test actor system (so `IActorRef` works);
- `CapabilityValue` conversions: every kind round-trips, boxed `int` / `long` / `double` normalize to `Number`, `JsonElement` and nested dictionaries convert, an unsupported type throws.

A shape change makes a golden test fail; the author then either adds a defaulted member and updates the sample, or adds a new manifest.

### D9 Cutover

Single full-stack rebuild. MongoDB documents and REST shapes are untouched, so there is no data migration and rollback is redeploying the previous images.

## Risks / Trade-offs

- [A plugin matches on a CLR type the new value no longer has, for example `is long`] → the change replaces every such match with an accessor; a search for `cmd.Value is` and `Value is` in `src/Vidar.Communication.*` must be empty afterwards, and each worker's command tests run against `CapabilityValue`.
- [A message type is missed and still goes through Newtonsoft] → the host and workers log a warning at start if any type in `Vidar.Core.Messages` or `Vidar.Core.Plugins` that is sent remotely is not `IVidarWire`; the contract test enumerates the namespaces.
- [`IActorRef` resolution inside System.Text.Json needs the actor system] → the converter is created per serializer instance with its `ExtendedActorSystem`; covered by the golden test for `RegisterPlugin`.
- [Role-restricted pub-sub drops a subscriber that lacks the role] → every node gets the role from the shared helper; live check that discovery, state pushes and health events still arrive.
- [Larger payloads than a binary format] → irrelevant at this message volume.

## Migration Plan

1. Core: wire types, serializer, `CapabilityValue`, tests.
2. Host boundaries and handshake.
3. Workers: helper call and typed values, one worker at a time with its tests.
4. Full-stack rebuild and live check.

## Open Questions

None.
