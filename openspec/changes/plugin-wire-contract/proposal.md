# Proposal

## Why

Everything a plugin and the platform say to each other crosses the cluster as C# records serialized by Akka's default Newtonsoft serializer, with CLR type names embedded in the payload. That makes the wire format an accident of the source code: renaming or moving a class, reordering an enum, or building a list with a collection expression silently breaks delivery between a worker and the host, and nothing tells either side why. Capability values travel as `object`, which is where the `long`-versus-`double` boxing bugs in several command builders come from. There is also no way for the platform to tell that a plugin was built against a different contract. On top of that, each of the 13 workers repeats the same 25 lines of cluster bootstrap, and the stock seed node logs a serialization error for every pub-sub gossip because nothing keeps it out of the pub-sub group. Last change of the plugin-platform rework; it makes the contract between plugin and platform explicit.

## What Changes

- **A named, versioned wire format.** Every message between plugins and the platform gets a stable name with a version (`DeviceCommand.v1`) and is serialized by a dedicated serializer as plain JSON, independent of CLR type names, enum order and collection types.
- **Typed capability values.** Commands and state updates carry a closed value type (number, boolean, text, object of fields, none) instead of `object`. Plugins read values through typed accessors.
- **Protocol version handshake.** A plugin states the protocol version it was built for when it registers. The platform refuses a plugin with a different version and shows why on its application card.
- **Contract tests.** Every wire message has a golden sample; a shape change fails the test until the author decides between an additive change and a new version.
- **One bootstrap helper.** Workers start with a single `AddVidarPlugin(...)` call that sets up clustering, the serializer, pub-sub, the device-twin proxy and the registry proxy. Pub-sub is restricted to Vidar nodes, which ends the seed node's serialization errors.
- **BREAKING** (internal): all containers must be rebuilt together; a worker from before this change cannot talk to a host after it. Stored data and the REST API do not change.

Out of scope: out-of-process plugins in other languages, a published NuGet package for the plugin SDK, changing how device state is stored in MongoDB, replacing the seed node.

## Capabilities

### New Capabilities
- `platform/wire-contract`: the named and versioned messages between plugins and the platform, typed capability values, the protocol handshake and the rules for evolving the contract.
- `platform/plugin-bootstrap`: how a plugin worker joins the platform with the shared bootstrap.

### Modified Capabilities

None.

## Impact

- Depends on `plugin-ui-templates` being on master (it adds the last new wire messages).
- `src/Vidar.Core`: new `Wire/` folder (marker interface, manifest table, serializer, `CapabilityValue`, protocol version), new `Hosting/` folder (bootstrap helper); `DeviceCommand`, `DeviceStateUpdate`, `DeviceStateChanged`, `RouteToPlugin`, `RegisterPlugin` change shape; `PluginActorBase` handles rejection.
- `src/Vidar.Host`: uses the shared cluster bootstrap; converts between `CapabilityValue` and stored / REST values at the device twin, controller and history boundaries; `PluginRegistryActor` checks the protocol version.
- All 13 `src/Vidar.Communication.*` workers: `Program.cs` reduced to the helper call; command handling reads typed values.
- `docker-compose.yml`, `docker/lighthouse/akka.hocon`: no functional change expected; verified live.
- Unmerged integration branches (Onkyo, SmartThings, Tesla) need the same two mechanical edits when they are rebased: helper call and typed value access.
