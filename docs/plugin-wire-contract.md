# Plugin wire contract

Everything a plugin worker and the platform (the host) send each other across the cluster is a
**wire message**: a record marked `IVidarWire`, named by a versioned **manifest** and serialized
as plain JSON by `VidarWireSerializer`. Nothing on the wire names a C# type, so a record can be
renamed or moved without breaking a worker that was built earlier, enums travel by name and
collections by content.

The code is in `src/Vidar.Core/Wire` (contract) and `src/Vidar.Core/Hosting` (bootstrap).

All containers are still rebuilt and deployed together. The contract makes a mismatch visible; it
does not make mixed versions work.

## Starting a new integration

A worker's `Program.cs` is one call. It joins the cluster, binds the wire serializer, restricts
publish-subscribe to Vidar nodes, adds the proxies to the device twins and to the plugin registry,
and starts the plugin's main actor (a `PluginActorBase`):

```csharp
using Vidar.Communication.Acme;
using Vidar.Core.Hosting;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddVidarPlugin("acme", defaultPort: 4071,
    _ => AcmeBridgeActor.Props());

var host = builder.Build();
await host.RunAsync();
```

| Argument | Meaning |
| --- | --- |
| `pluginId` | The integration id. The cluster role becomes `communication-<pluginId>`, the main actor is named `<pluginId>-bridge`. It must equal the actor's `PluginId`. |
| `defaultPort` | The Akka port when `VIDAR_AKKA_PORT` is not set. Pick one no other worker uses. |
| `bridge` | Builds the main actor's `Props`; receives the service provider for anything registered in DI. |
| `webhooks: true` | Also adds the proxy to the webhook registry (webhooks, OAuth callbacks through the host). |
| `bridgeActorName` | Only when the main actor must not be named `<pluginId>-bridge`. |

Environment: `VIDAR_CLUSTER_SEED` (default `localhost:4053`), `VIDAR_HOSTNAME` (default
`localhost`), `VIDAR_AKKA_PORT`.

Every Vidar node has two roles: its own (`host` or `communication-<id>`) and `vidar`.
Publish-subscribe only runs among nodes with the role `vidar`. The seed node is the stock
`petabridge/lighthouse` image without any Vidar code; it has the role `lighthouse` only and must
never be sent a Vidar message. The host uses the same setup through `AddVidarCluster`.

## Capability values

A command value and a reported state value is a `CapabilityValue`:

| Kind | JSON | Read with |
| --- | --- | --- |
| Number | `21.5`, `0` | `TryGetNumber(out double)`, `AsInt32()` (rounds; null when not a number) |
| Boolean | `true` | `TryGetBoolean(out bool)` |
| Text | `"auto"` | `TryGetText(out string)` |
| Object | `{"on":true,"brightness":50}` | `TryGetField(name, out CapabilityValue)`, `Fields` |
| List | `[{"id":"kitchen"}]` | `Items` |
| None | `null` | `IsNone` (what a trigger command without a value carries) |

Every number is a double. There is no `int` or `long` to match on: `value is long` never matches
and does not compile against a `CapabilityValue`. Read through the accessors.

```csharp
// command
if (cmd.Value.TryGetField("brightness", out var brightness) && brightness.AsInt32() is { } percent)
    SetBrightness(percent);

// state: numbers, booleans and strings convert implicitly
ReportState(deviceId, "temperature", 21.5);
ReportState(deviceId, "light", CapabilityValue.From(new Dictionary<string, object> { ["on"] = true }));
```

`CapabilityValue.From(object?)` accepts boxed numbers of any width, `bool`, `string`,
`JsonElement`, dictionaries keyed by strings, sequences and null. Anything else throws an
`ArgumentException` that names the type, and nothing is reported.

On the host a value is converted at three places only: REST command input to `CapabilityValue`
(after validation), `CapabilityValue` to the stored value in the device twin
(`StoredValue.For`), and `CapabilityValue` to the event stream (`ToObject()`). Stored documents
and REST payloads hold plain values and did not change with the contract. `StoredValue.For`
keeps a whole number in the integer type the capability is already stored with, so documents
written before and after look the same.

## Messages

`WireManifests` is the complete list. A message that is not in it does not cross the cluster.

| Manifest | Direction | Purpose |
| --- | --- | --- |
| `RegisterPlugin.v1` | plugin → host | Announce the plugin, its actor, manifest and protocol version |
| `PluginRegistered.v1` | host → plugin | Registration accepted: enabled flag, settings, the plugin's devices |
| `PluginRejected.v1` | host → plugin | Registration refused, with the reason |
| `UpdatePluginSettings.v1` | plugin → host | Store a patch to the plugin's own settings |
| `IntegrationConfigChanged.v1` | host → plugin | The plugin's settings or enabled flag changed |
| `RegisterDeviceForPolling.v1` | host → plugin | A device (new, or with changed settings) for the plugin to serve |
| `RouteToPlugin.v1` | host | Envelope the registry uses to hand a message to a plugin |
| `ApplicationStatusUpdate.v1` | plugin → host (pub-sub `application-status`) | Status heartbeat |
| `PluginHealthChanged.v1` | host (pub-sub `plugin-health-changes`) | A plugin's effective health changed |
| `DeviceDiscovered.v1` | plugin → host (pub-sub `device-discovered`) | A device and its capabilities |
| `DeviceManifestSnapshot.v1` | plugin → host (pub-sub `device-manifest`) | All devices a source currently has |
| `DeviceCommand.v1` | host → plugin | Command for one capability of a device |
| `DeviceStateUpdate.v1` | plugin → host (device twin) | Reported state of one capability |
| `DeviceStateChanged.v1` | host (pub-sub `device-state-changes`) | A twin stored a new state |
| `DeviceOffline.v1`, `DeviceUnhealthy.v1`, `DeviceHealthy.v1` | plugin → host (device twin) | Device health |
| `DeviceHealthChanged.v1` | host (pub-sub `device-health-changes`) | A device's health changed |
| `ThresholdEvent.v1` | host (pub-sub `threshold-events`) | A threshold rule fired |
| `InvokePluginAction.v1` / `PluginActionResult.v1` | host → plugin / answer | Run a manifest action |
| `CaptureSnapshot.v1` / `SnapshotResult.v1` | host → plugin / answer | Latest camera frame |
| `DeviceResourceRequest.v1` / `DeviceResourceResult.v1` | host → plugin / answer | Read, add to or remove a named resource of a device (see `docs/plugin-ui.md`) |
| `GetUiAsset.v1` / `UiAssetChunk.v1` | host → plugin / answer | One chunk of an embedded UI asset |
| `RegisterWebhookListener.v1`, `UnregisterWebhookListener.v1` | plugin → host | Webhook routes |
| `WebhookRegistryStarted.v1` | host (pub-sub `webhook-registry-started`) | Listeners must register again |
| `WebhookReceived.v1` | host → plugin | A webhook arrived for a route |
| `WebhookHandled.v1` | plugin → host | Outcome of handling a webhook |
| `OAuthCallbackReceived.v1` | host → plugin | An OAuth redirect arrived |

A member typed as `IVidarWire` (`RouteToPlugin.Message`) is written with its manifest,
`{ "manifest": "DeviceCommand.v1", "payload": { ... } }`. A member of a concrete type
(`PluginRegistered.Registrations`) is written inline. An `IActorRef` travels as its actor path.

Messages in `Vidar.Core.Messages` that never leave the host process (the threshold rule
messages, for example) are listed as host-local in `WireManifests` instead.

## Protocol version

`WireProtocol.Version` is the version of the whole contract. A plugin states it in
`RegisterPlugin`. The host registers a plugin only when the version equals its own. Otherwise it
answers `PluginRejected`, hands out no devices, routes no commands, and the application card
shows the error `Built for plugin protocol N; this platform uses M`. The refused plugin logs the
reason and asks again once a minute.

A worker from before the wire contract cannot be detected this way, because its messages do not
deserialize at all. The host log then says `Unknown wire message '<name>': this node speaks plugin
protocol N`.

Test only: `VIDAR_TEST_PROTOCOL_VERSION=2` makes a worker announce protocol 2, to see the refusal
on a running stack. Never set it in a real deployment.

## Changing the contract

Allowed within a manifest version:

- Add a member **with a default** (`string? Detail = null`). A reader built before the addition
  ignores it; a reader built after it sees the default when an older sender omits it.
- Append or reorder enum members. They are matched by name.

Needs a new manifest version and a higher `WireProtocol.Version`:

- Removing or renaming a member, changing its type or its meaning.
- Renaming an enum member.

Renaming or moving the C# record itself changes nothing on the wire and needs no new version.

### Adding a message

1. Add the record in `src/Vidar.Core/Messages` and mark it `: IVidarWire`. Use types the
   serializer writes as plain JSON: primitives, `Guid`, dates, enums, `byte[]`, lists,
   dictionaries keyed by strings, `IActorRef`, `CapabilityValue`, other records.
2. Add `("MyMessage.v1", typeof(MyMessage))` to the table in `WireManifests`.
3. Add a sample `tests/Vidar.Core.Tests/Wire/Golden/MyMessage.v1.json` with every member filled.
   Write an actor reference as `"$actor"`.
4. `dotnet test tests/Vidar.Core.Tests -p:NuGetAudit=false`.

A message that only travels inside the host is listed as host-local in `WireManifests` instead of
steps 1 to 3.

### Adding a member

Add it with a default, then add it to the message's golden sample. The golden test fails until
the sample shows the new member.

### A breaking change: new manifest version

1. Keep the old shape as a record of its own (for example `DeviceCommandV1`) and give the changed
   message the manifest `DeviceCommand.v2`.
2. Register the old manifest in `WireManifests.Retired` with the old record and a function that
   turns it into today's message. It stays readable for one protocol version, then remove it.
3. Raise `WireProtocol.Version`.
4. Add the golden sample for the new manifest.
5. Rebuild and deploy all containers together.

## Tests that guard the contract

`tests/Vidar.Core.Tests/Wire`:

- `WireManifestsTests`: every `IVidarWire` type has exactly one manifest, every manifest one type,
  and every class in `Vidar.Core.Messages` is either a wire message or declared host-local.
- `WireGoldenTests`: each manifest has a golden sample that is read by the real serializer and
  written back unchanged. A renamed member fails here and names the manifest.
- `VidarWireSerializerTests`: actor references, nested messages, unknown manifests, unknown and
  missing members, enums, collections, binary payloads.
- `CapabilityValueTests`: every kind, the conversions and the accessors.

`tests/Vidar.Host.Tests/WireBoundaryTests.cs` runs the host actors with
`akka.actor.serialize-messages = on`, so a non-wire type inside a wire message fails there as it
would between two containers. `tests/Vidar.Host.Tests/Persistence/StoredValueTests.cs` pins what is
stored and what the REST API and the event stream return.

## What the rules still apply to

The collection-expression hazard and the append-only enum rule no longer apply to wire messages: a
list built with a collection expression arrives as its content, and an enum member is matched by
name. Both rules still apply to MongoDB documents. `CapabilityDescriptor`, `PluginManifest` and
their parts are stored as well as sent, and their enums are stored as numbers, so only ever append
to `ValueKind`, `UnitType`, `PluginFieldType` and `PluginActionKind`. Comments in the code that
still give Newtonsoft as the reason for `new List<T> { ... }` predate this contract.

What a capability can declare about its state history (`CapabilityDescriptor.History`: no
history, tolerance, minimum interval, keep forever) is described in [state-history.md](state-history.md).
