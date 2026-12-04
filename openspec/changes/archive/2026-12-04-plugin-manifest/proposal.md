# Proposal

## Why

Adding an integration today means editing the host and the frontend: `ApplicationsPage.tsx` holds a hardcoded `APP_DEFS` (name, icon, description, settings fields) for all 13 plugins, `DiscoveredPage.tsx` has hand-written add-by-IP forms for Shelly, Bambu and Samsung, `DiscoverController` contains Shelly's whole probe, and `Vidar.Core` carries one `Discover*Device` message per vendor. A plugin cannot describe itself, so Vidar is not yet a platform that plugins can be dropped into. This is the first of five ordered changes (followed by `host-vendor-extraction`, `capability-model-v2`, `plugin-ui-templates`, `plugin-wire-contract`); the later ones build on the manifest introduced here.

## What Changes

- Each plugin declares a **manifest**: display name, icon, description, a settings schema (fields with label, type, placeholder, default, secret flag) and a list of **actions** (id, label, description, input fields).
- The manifest is sent with plugin registration, kept by the host, persisted as last-known so a stopped plugin still renders, and returned by the applications API.
- One generic endpoint, `POST /api/applications/{id}/actions/{actionId}`, routes an action invocation with its form values to the owning plugin and returns the plugin's result (status + message).
- Add-by-IP discovery for Shelly, Bambu and Samsung becomes a manifest action handled inside each worker. The Shelly probe and capability mapping move from the host into the Shelly worker.
- The frontend renders application cards, settings forms and add-device forms from the manifest.
- Secret redaction uses the manifest's secret flags; the existing key-name heuristic stays as a fallback for nested JSON values.
- **BREAKING** (internal API): `POST /api/discover/shelly|bambu|samsung` and `DiscoverController` are removed; `DiscoverShellyDevice`, `DiscoverBambuDevice`, `DiscoverSamsungDevice` are removed from `Vidar.Core`.
- **BREAKING** (cluster wire): `RegisterPlugin` gains a manifest; host and all workers must be rebuilt together (the standard full-stack rebuild).

Out of scope, deferred to `host-vendor-extraction`: the Dyson, Roborock, Dreo and Loxone account wizards and their host controllers, the Spotify/Home Connect OAuth buttons, `SnapshotController`, and the remaining `"shelly"` special cases in registration.

## Capabilities

### New Capabilities
- `platform/plugin-manifest`: how a plugin describes itself (identity, settings schema, actions), how the host stores and exposes that description, and how actions are invoked.
- `frontend/plugin-driven-setup`: the applications and setup pages render plugin identity, settings forms and add-device forms from manifests instead of built-in per-plugin definitions.

### Modified Capabilities

None. `platform/plugin-health` is unaffected: status announcement and the applications API status fields keep their behavior.

## Impact

- `src/Vidar.Core`: new `Plugins/PluginManifest.cs`, new `Messages/InvokePluginAction.cs`; `RegisterPlugin` extended; three `Discover*Device` messages deleted; `PluginActorBase` gains a virtual manifest and action hook.
- `src/Vidar.Host`: `PluginRegistryActor` stores manifests; new manifest repository (Mongo); `ApplicationsController` returns manifests and hosts the action endpoint; `SettingsSecrets` takes secret keys; `DiscoverController` deleted; the `"shelly"` named `HttpClient` removed.
- All 13 workers in `src/Vidar.Communication.*`: each declares its manifest. Shelly, Bambu and Samsung additionally handle an `add-device` action.
- `frontend`: `ApplicationsPage.tsx`, `DiscoveredPage.tsx`, `api/client.ts`, `types/index.ts`.
- Tests: `tests/Vidar.Core.Tests`, `tests/Vidar.Host.Tests`, `tests/Vidar.Communication.Shelly.Tests`, Bambu and Samsung tests.
- Deployment: no compose changes; one coordinated rebuild of the full stack.
