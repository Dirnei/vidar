# Proposal

## Why

The device page still decides what to draw from built-in knowledge: `DeviceDetailPage.tsx` picks `SpotifyPlayerCard`, `SamsungTvCard` and `BambuPrinterCard` by `communicationType`, and `VacuumCard` and `ClimateCard` by magic capability keys. Those five cards are compiled into the host's frontend, so an integration cannot bring its own presentation, and one that happens to model a vacuum or a thermostat only gets the nice card if it reuses another integration's exact keys. With semantic capability types and device classes in place (`capability-model-v2`) and plugins able to describe themselves (`plugin-manifest`), the UI can now choose cards from meaning and let a plugin deliver its own. Second change of Track B.

## What Changes

- **Cards are chosen by meaning.** The device page selects a card from the device's class and capability types. The built-in vacuum, climate, light, cover and a new media-player card become generic: they bind to capability *types*, so any integration that declares those types gets them.
- **Plugins can deliver their own card.** A plugin can ship a UI module with its worker and declare in its manifest which devices it applies to. The host fetches the module from the plugin, caches it, and serves it; the frontend loads it on demand and mounts it in place of the generic presentation.
- **A stable card contract.** A plugin card receives the device, its live state, a command function and a small host toolkit (shared controls, theme, snapshot address). It does not import from the host's source tree.
- **Fallback is always the generic presentation.** If a plugin's card is missing, fails to load, or throws, the device page shows the capability-driven controls instead, with a notice.
- **Spotify, Samsung TV and Bambu cards move into their plugins** and are removed from the host frontend. Device rows in lists also choose their inline controls by capability type.
- **BREAKING** (build): workers that ship a card gain a Node build stage in their Dockerfile.

Out of scope: plugin-delivered pages, settings screens or onboarding UI (the manifest covers those); sandboxing plugin cards in iframes; theming changes; a published npm package for the card toolkit.

## Capabilities

### New Capabilities
- `platform/plugin-ui-assets`: how a plugin declares and delivers UI modules and how the platform serves them.
- `frontend/device-cards`: how the device page and device lists choose and host cards, including the plugin card contract and fallback behavior.

### Modified Capabilities

None. `frontend/capability-controls` (from `capability-model-v2`) keeps its requirements; the generic controls it defines become the fallback this change relies on.

## Impact

- Depends on `capability-model-v2` and `plugin-manifest` being on master.
- `src/Vidar.Core`: `PluginManifest` gains a UI section; new `GetUiAsset` / `UiAssetChunk` messages; `PluginActorBase` serves embedded assets.
- `src/Vidar.Host`: new asset endpoint and in-memory cache under the applications API; `PluginRegistryActor` unchanged apart from routing.
- `src/Vidar.Communication.Spotify`, `.Samsung`, `.Bambu`: new `ui/` folder each (card source and a small Vite library build), embedded resource, manifest entry, Dockerfile Node stage.
- `frontend`: new card registry, plugin card host component and toolkit; `DeviceDetailPage.tsx` and `DeviceRow.tsx` selection logic; `VacuumCard.tsx`, `ClimateCard.tsx` rebound to types; new `MediaPlayerCard.tsx`, `LightCard.tsx`, `CoverCard.tsx` extracted from the page; `SpotifyPlayerCard.tsx`, `SamsungTvCard.tsx`, `BambuPrinterCard.tsx` deleted from the host frontend.
- Unmerged integration branches (Onkyo, SmartThings, Tesla) get generic cards from their capability types without changes.
