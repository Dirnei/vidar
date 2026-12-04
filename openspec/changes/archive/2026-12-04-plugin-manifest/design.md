# Design

## Context

See proposal.md for motivation. Facts from the code that shape the approach:

- Plugins register with `RegisterPlugin(PluginId, PluginActor)` sent to the `PluginRegistry` cluster singleton (`PluginRegistryActor`), which answers with `PluginRegistered` and keeps `pluginId -> IActorRef` in memory. `RouteToPlugin` is forwarded with the original sender preserved, so an `Ask` through the registry already works (used by `SnapshotController`).
- `ApplicationsController` builds its list from persisted `ApplicationConfig` plus statuses held by `ApplicationStatusActor`. It has no presentation data; `ApplicationsPage.tsx` supplies that from `APP_DEFS`.
- Shelly discovery exists twice. `DiscoverController.DiscoverShelly` (host, ~230 lines) handles Gen1 and Gen2, multi-channel covers, device name, and de-duplication, and writes straight to the discovered-device repository. `ShellyBridgeActor` also handles `DiscoverShellyDevice` with a smaller Gen2-only mapping that nothing calls and that fails silently.
- Bambu and Samsung already probe inside their workers; the host only forwards `DiscoverBambuDevice` / `DiscoverSamsungDevice` and returns a canned "probing" text.
- `SettingsSecrets` decides what is secret from key-name markers and deep-redacts JSON values (Loxone `miniservers`, Dreo `account.token`).
- Cluster messages use Akka's default Newtonsoft serializer with type names. A collection expression (`[...]`) in a message compiles to a compiler-generated type in the sending assembly and breaks deserialization on the host (documented at `LoxoneControlMapper.cs:78`).
- `ApplicationsController.Rescan` + `RescanDevices` is a one-off "plugin action" used only by Spotify.

## Goals / Non-Goals

**Goals:**
- A plugin is fully described by data it sends at registration.
- One host endpoint invokes any plugin action; adding an action needs no host or frontend change.
- Zero behavior loss for Shelly add-by-IP (Gen1, multi-cover, naming, duplicate detection).

**Non-Goals:**
- Multi-step wizards (Dyson, Roborock, Dreo, Loxone) and OAuth buttons. They keep their current frontend code and host controllers until `host-vendor-extraction`.
- Changing capability descriptors, device cards or the serializer (`capability-model-v2`, `plugin-ui-templates`, `plugin-wire-contract`).
- Localisation of manifest texts.

## Decisions

### D1. Manifest types live in `Vidar.Core/Plugins/PluginManifest.cs`

```csharp
public sealed record PluginManifest(
    string DisplayName, string Icon, string Description,
    List<PluginField> Settings, List<PluginAction> Actions);

public sealed record PluginField(
    string Key, string Label, PluginFieldType Type = PluginFieldType.Text,
    string? Placeholder = null, string? DefaultValue = null, string? Help = null,
    bool Secret = false, bool Required = false);

public enum PluginFieldType { Text, Password, Number, Boolean }

public sealed record PluginAction(
    string Id, string Label, PluginActionKind Kind,
    List<PluginField> Inputs, string? Description = null);

public enum PluginActionKind { General, AddDevice }
```

`List<T>` rather than `IReadOnlyList<T>` so call sites cannot accidentally send a compiler-generated collection type across the cluster. `PluginField.IsSecret => Secret || Type == Password`. `PluginManifest.Default(pluginId)` gives the empty manifest. Icon stays an emoji string, as in today's `APP_DEFS`.

*Alternative considered:* JSON Schema for settings. Rejected: far more than four field types need, and the frontend would need a schema-form library.

### D2. The manifest travels in `RegisterPlugin`

`RegisterPlugin(string PluginId, IActorRef PluginActor, PluginManifest? Manifest = null)`. `PluginActorBase` gets `protected virtual PluginManifest Manifest => PluginManifest.Default(PluginId)` and sends it on both existing registration paths (`PreStart`, host `MemberUp`).

*Alternative considered:* carry it on the 15 s `ApplicationStatusUpdate` heartbeat. Rejected: it would resend a static payload forever, and registration already re-fires whenever the host comes up.

### D3. Host persists manifests; the API reads only the store

New `IPluginManifestRepository` / `MongoPluginManifestRepository` (collection `plugin_manifests`, `_id` = plugin id). `PluginRegistryActor` upserts on every `RegisterPlugin` that carries a manifest. `ApplicationsController` reads manifests from the repository only, so a stopped worker still renders and there is one source of truth. The application id set becomes configs ∪ statuses ∪ manifests.

*Alternative considered:* ask the registry actor for live manifests. Rejected: needs a second code path for stopped plugins and an `Ask` per page load.

### D4. Action invocation is an `Ask` through the registry

```csharp
public sealed record InvokePluginAction(string ActionId, Dictionary<string, string> Values);
public sealed record PluginActionResult(PluginActionOutcome Outcome, string Message);
public enum PluginActionOutcome { Ok, Pending, Error }
```

`POST /api/applications/{id}/actions/{actionId}` with body `{ "values": { ... } }`:

1. Load the manifest; 404 if the application or action is unknown.
2. 400 naming the first `Required` input that is missing or blank. Values are trimmed; unknown keys are dropped.
3. `registry.Ask<PluginActionResult>(new RouteToPlugin(id, new InvokePluginAction(...)), 20 s)`.
4. Return `200 { outcome, message }` for every plugin answer, including `error`. A timeout returns `200` with outcome `error` and "integration did not answer".

`PluginRegistryActor` currently drops `RouteToPlugin` for an unregistered plugin. For an `InvokePluginAction` payload it now replies `PluginActionResult(Error, "integration is not available")` to the sender so the caller does not wait for the timeout.

`PluginActorBase` adds `Receive<InvokePluginAction>` calling `protected virtual void OnAction(InvokePluginAction action)`, whose default replies `Error` "unknown action". A plugin answers with `Sender.Tell(...)`, or captures `Sender` and answers when its async probe completes. Action input values never get logged by the base class or the controller, because inputs can be secret.

*Alternative considered:* fire-and-forget as today (Bambu/Samsung return a canned text). Rejected: the user gets no failure feedback, which is the main weakness of the current add-by-IP flow.

### D5. Shelly probe moves into the worker, host version is the reference

A new pure static `ShellyProbe` in `Vidar.Communication.Shelly` takes the three JSON documents (`/shelly`, status, name source) and returns the list of discovered devices (native id, capabilities, metadata). It is a port of `DiscoverController.DiscoverShelly`, covering Gen1, Gen2, single and multi-channel cover, and naming. `ShellyBridgeActor.OnAction("add-device")` fetches the documents with `ShellyHttpClient`, runs `ShellyProbe`, calls `Discover(...)` per result and replies. The actor's old `DiscoverShellyDevice` handler is deleted.

Duplicate detection changes location: "already configured" comes from `GetDeviceId(nativeId)`, which the base class already tracks. "Already in the discovered list" is no longer reported, because `DiscoveryManagerActor` upserts by native id, so re-adding is harmless and reports `ok`.

Unit note: the host version declares `energy` as `KilowattHours`, the dead worker version as `WattHours`. The host version is live today, so the port keeps `KilowattHours`.

### D6. Bambu, Samsung and Spotify adopt actions

- Bambu `add-device` (inputs: `host` required, `accessCode` required secret): captures `Sender` across the existing `ProbeAsync().PipeTo(Self)` by adding the reply target to `ProbeResult`; replies `ok` with the printer name or `error` with the probe error.
- Samsung `add-device` (input: `host` required): replies `pending` with the existing "accept the Allow prompt on the TV" text as soon as the probe starts, since pairing waits on a human.
- Spotify `rescan` (kind `General`, no inputs): replaces `RescanDevices`. `ApplicationsController.Rescan`, the `RescanDevices` message and the frontend `rescanDevices` call are removed.

### D7. Secret redaction is manifest-driven with the heuristic as fallback

`SettingsSecrets.Redact(settings, secretKeys)` and `PreserveRedacted` are unchanged in mechanics; `IsSecretKey` becomes "in `secretKeys` OR matches a marker". The marker fallback and JSON deep-redaction must stay because Loxone and Dreo store credentials under keys no manifest field describes until `host-vendor-extraction`.

### D8. Frontend

- `types/index.ts`: `PluginManifest`, `PluginField`, `PluginAction`; `Application.manifest`.
- New `components/ManifestForm.tsx`: renders a `PluginField[]` to inputs (text, masked password with reveal, number, toggle) over a `Record<string, string>`. Used for settings and for action inputs.
- `ApplicationsPage.tsx`: `APP_DEFS`, `FieldDef`, `AppDef`, `getAppDef` deleted; card reads `app.manifest`. `General` actions render as buttons. The four wizard launchers and the Spotify "Authorize" button stay as the only `app.id` branches, marked for removal in `host-vendor-extraction`.
- `DiscoveredPage.tsx`: the three hand-written forms are replaced by one `AddDeviceForm` per `AddDevice` action of every enabled application, fed by `getApplications()`.
- `api/client.ts`: `invokeAction(appId, actionId, values)`; `discoverShellyDevice`, `discoverBambuDevice`, `discoverSamsungDevice`, `rescanDevices` deleted.

### D9. Manifest content is transcribed, not redesigned

Each worker's manifest reproduces its current `APP_DEFS` entry verbatim (name, icon, description, fields, placeholders, defaults); `type: 'password'` becomes `PluginFieldType.Password`. This keeps the change reviewable as a move.

## Risks / Trade-offs

- [Host and workers must change together; an old worker sends `RegisterPlugin` without a manifest] → `Manifest` is nullable; the registry keeps the persisted manifest when none is sent, and the API falls back to `PluginManifest.Default`. Deployment is the usual full-stack rebuild.
- [Shelly port drops an edge case of the host probe] → `ShellyProbe` is pure; tests are written from the host code's branches (Gen1 relay, Gen1 dimmer, Gen1 roller, Gen2 switch, Gen2 light with power, Gen2 pm1, single cover, dual cover, named device) before `DiscoverController` is deleted.
- [Bambu probe can outlast the 20 s ask] → the user sees "did not answer" while the device may still appear; the message says so. The probe's own timeout is checked during implementation and the ask timeout aligned if it is longer.
- [Manifest persisted in Mongo goes stale after a plugin is removed from compose] → the application stays listed as not running, which matches how a persisted config behaves today. No cleanup in this change.
- [A manifest declares a secret key later renamed] → the marker fallback still redacts credential-looking keys.

## Migration Plan

1. Land Core types and base-class hooks (additive).
2. Land host storage, API and action endpoint (additive; old discover endpoints still present).
3. Give every worker its manifest; move Shelly, Bambu, Samsung, Spotify to actions.
4. Switch the frontend to manifests and the action endpoint.
5. Delete `DiscoverController`, the `Discover*Device` and `RescanDevices` messages, the `"shelly"` named `HttpClient`.
6. Rebuild the full Docker stack. No data migration: `plugin_manifests` fills on first registration.

Rollback: revert the commits and rebuild; the extra Mongo collection is ignored by older code.
