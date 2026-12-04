# Tasks

Build and test commands used below: `dotnet test <project> -p:NuGetAudit=false` for .NET, `npm run build` in `frontend/` for the frontend.

## 1. Core

- [x] 1.1 Add `PluginUi`, `PluginUiCard` and `PluginManifest.Ui` (design D1); verify in `tests/Vidar.Core.Tests/Plugins/PluginManifestTests.cs` (default has no UI, Newtonsoft round trip with `TypeNameHandling.All` shows no type name outside `Vidar.Core` / `System`)
- [x] 1.2 Add `GetUiAsset` / `UiAssetChunk` and embedded-asset serving to `PluginActorBase` (48 kB chunks, version = first 16 hex chars of SHA-256, `Found = false` for unknown names) and a protected helper that lists embedded `ui.*` assets with versions for use in `Manifest`; verify in `PluginActorBaseTests` with a test actor in a test assembly embedding a 120 kB fixture (three chunks reassemble to the fixture, version stable, unknown asset not found)

## 2. Host

- [x] 2.1 Add `PluginUiAssetCache` and `GET /api/applications/{id}/ui/{version}/{asset}` per design D2 (undeclared → 404 without contacting the plugin, chunk loop, 2 MB limit, version mismatch → 404, plugin unavailable or timeout → 503, immutable cache headers, `text/javascript`); verify with new `tests/Vidar.Host.Tests/Api/PluginUiAssetTests.cs`, one test per branch plus "second request does not ask the plugin again"
- [x] 2.2 Include `ui.cards` with a ready-to-import `url` in `ApplicationResponse`; verify in `ApplicationsControllerTests`

## 3. Frontend selection and built-in cards

- [x] 3.1 Add manifest UI types to `frontend/src/types/index.ts`, a manifests context provider fed by `getApplications()`, and `frontend/src/cards/registry.ts` with `selectCard` and `byType` (design D4); verify `npm run build`
- [x] 3.2 Add `frontend/src/cards/toolkit.ts` (the `ctx.host` object) and `components/PluginCardHost.tsx` with loading placeholder, error boundary and fallback notice (design D3, D4), using the `frontend-design:frontend-design` skill for the placeholder and notice; verify `npm run build`
- [x] 3.3 Extract the light and cover presentations from `renderCapabilityCard` into `cards/LightCard.tsx` and `cards/CoverCard.tsx`, selected per capability by type; verify `npm run build` and that `RICH_CONTROL_KEYS` no longer exists
- [x] 3.4 Rebind `VacuumCard.tsx` and `ClimateCard.tsx` to capability types through `byType`, and add `cards/MediaPlayerCard.tsx` for `media.*` types with optional controls omitted when a type is absent; verify `npm run build` and that neither card contains a literal capability key passed to `cmd(` (search `cmd('`)
- [x] 3.5 Replace the dispatch in `DeviceDetailPage.tsx` with `selectCard`, rendering uncovered capabilities generically beneath a card; keep Spotify, Samsung and Bambu working through temporary built-in registry entries bound to their current components; verify `npm run build` and that `grep -n "communicationType ===" frontend/src/pages/DeviceDetailPage.tsx` is empty
- [x] 3.6 Choose `DeviceRow.tsx` inline controls by capability type through `byType`; verify `npm run build` and that `grep -n "c.key === '" frontend/src/components/DeviceRow.tsx` is empty

## 4. Plugin SDK and the three plugin cards

- [x] 4.1 Add `frontend/plugin-sdk/` (shim re-exporting React, `createRoot`, toolkit components and types from the captured `ctx.host`, plus a `defineCard(Component)` helper returning the `mount` export) and a shared `vite.plugin-card.config.ts`; document the contract and build in `docs/plugin-ui.md`; verify by building a throwaway two-line card with it and loading the output in a browser-free Node check that the module exports `mount`
- [x] 4.2 Spotify: move `SpotifyPlayerCard.tsx` to `src/Vidar.Communication.Spotify/ui/card.tsx` on the SDK, embed `ui/dist/card.js`, declare the card for class `media_player`, add the Node stage to the Dockerfile, gitignore `ui/dist` and `ui/node_modules`; verify `npm run build` in `ui/` produces `card.js` under 150 kB exporting `mount`, the worker's tests pass with and without the built file, and a manifest test asserts the card declaration appears only when the resource exists
- [x] 4.3 Samsung: same for `SamsungTvCard.tsx` with class `tv`; verify as in 4.2
- [x] 4.4 Bambu: same for `BambuPrinterCard.tsx` with class `printer`, using `ctx.host.snapshotUrl`; verify as in 4.2
- [x] 4.5 Delete the three components from `frontend/src/components` and the temporary registry entries; verify `npm run build` and that `grep -rniE "spotify|samsung|bambu" frontend/src` returns nothing outside comments

## 5. Integration check

- [x] 5.1 Run `dotnet test Vidar.slnx -p:NuGetAudit=false`, `npm run build` in `frontend/` and in each of the three `ui/` folders; verify all are green
- [ ] 5.2 Rebuild the full Docker stack and verify live: the Spotify, Samsung TV and Bambu device pages look and behave as before, now loaded from `/api/applications/<id>/ui/...` (visible in the browser's network panel); the Roborock vacuum and a Loxone room controller show the vacuum and climate cards; lights and covers of Zigbee2MQTT, Shelly, Dreo and Loxone show their cards; room and device lists show the same inline controls as before
- [ ] 5.3 Verify the fallback live: stop the Samsung worker, restart the host, open the TV's page and confirm generic controls with the "card unavailable" notice; start the worker again and confirm the card returns on reload

## Workflow follow-up

- Requires `capability-model-v2` and `plugin-manifest` on master before work starts.
- Commit, then archive. `plugin-wire-contract` follows once Track A is done too.
