# Plugin UI: device cards delivered by an integration

An integration can ship its own device card with its worker. The host frontend then draws that
card on the device page instead of its built-in or generic controls — without the host image
being rebuilt and without the frontend knowing the integration by name.

Spotify, Samsung TV and Bambu do this; their `ui/` folders are the working examples.

## How a card reaches the browser

1. `src/Vidar.Communication.<X>/ui/card.tsx` is built by Vite into one ES module, `ui/dist/card.js`.
2. The worker's `.csproj` embeds it as the assembly resource `ui.card.js` (only if the file exists).
3. The plugin actor declares the card in its manifest. `PluginActorBase.EmbeddedUi(...)` keeps only
   cards whose asset is embedded and stamps each with a version: the first 16 hex characters of
   the SHA-256 of the file.
4. `GET /api/applications` returns the card with a ready-to-import address,
   `/api/applications/{id}/ui/{version}/{asset}`.
5. On the first request the host pulls the asset from the plugin over the cluster
   (`GetUiAsset` / `UiAssetChunk`, 48 kB per chunk), keeps it in memory and serves it as
   `text/javascript` with `Cache-Control: public, max-age=31536000, immutable`. It keeps serving
   it while the worker is stopped, until the host itself restarts.
6. The device page imports the module only when a device that uses it is shown, and calls `mount`.

Limits and answers of the asset endpoint: an asset the manifest does not declare is `404` (the
plugin is not contacted); a declared asset the plugin cannot deliver right now, or one larger
than 2 MB, is `503`; an address with an outdated version is `404`.

## Which card a device gets

Decided in `frontend/src/cards/registry.ts`, in this order:

1. a card declared by the device's **own** integration that matches the device,
2. a built-in card matching the device's capability types (vacuum, climate, media player; per
   capability: light, cover),
3. generic controls generated from the capability descriptors.

A card declaration matches by `DeviceClass`, or by `CapabilityTypes` (the device declares all of
them), or — with neither — every device of the integration:

```csharp
public static readonly PluginUiCard UiCard = new("card.js");                      // all devices
// new PluginUiCard("card.js", DeviceClass: DeviceClasses.Tv)                     // by class
// new PluginUiCard("card.js", CapabilityTypes: new List<string> { "media.playback" },
//                  CoversAll: false, Covers: new List<string> { "media.playback", "media.volume" })

protected override PluginManifest Manifest => ManifestDefinition with { Ui = EmbeddedUi(UiCard) };
```

`CoversAll` (the default) means the card presents every capability. Otherwise list the capability
types it presents in `Covers`; the page draws the rest generically beneath the card. Build the
lists with `new List<string> { ... }`, never a collection expression — the manifest crosses the
cluster.

If the card cannot be loaded, has no `mount`, or throws while mounting, drawing or updating, the
page shows the generic controls with a notice. A broken card never takes the page down.

## The card contract (`apiVersion` 1)

A card module has exactly one export:

```ts
export function mount(container: HTMLElement, ctx: CardContext): CardHandle;

interface CardContext {
  device: Device;                                      // with its capability descriptors
  state: Record<string, unknown>;                      // live state by capability key
  cmd(capabilityKey: string, value: unknown): void;    // validated by the platform like any command
  host: {
    React; createRoot;                                 // the host's own React
    ui: { SliderControl, ToggleSwitch, ProgressBar, EnumPicker, CapabilityIcon, StatusDot };
    snapshotUrl(deviceId: string): string;             // still image of the device's camera
    resourceUrl(deviceId: string, path: string): string; // a resource served by the integration
    apiVersion: 1;
  };
  onError?(error: unknown): void;                      // report a failure after mount returned
}

interface CardHandle {
  update(next: { device: Device; state: Record<string, unknown> }): void;
  unmount(): void;
}
```

The types live in `frontend/plugin-sdk/contract.ts`. Theme values are the CSS variables of
`frontend/src/theme/global.css` (`--bg-elevated`, `--accent-primary`, `--radius-md`, …) and the
global classes `btn-primary` / `btn-secondary`: a card is mounted into the page, so it inherits
them. A card is trusted code that runs unsandboxed in the page.

### Device resources

Data that does not fit capability state or commands (an image per item, a list that is not
stored, an upload) is served by the integration itself as a resource of the device.
`ctx.host.resourceUrl(deviceId, path)` (SDK: `resourceUrl`) gives the address,
`/api/devices/{id}/resources/{path}`. The host relays `GET`, `POST` (body up to 2 MB, answered
`413` beyond) and `DELETE` to the plugin as a `DeviceResourceRequest`; the plugin overrides
`PluginActorBase.OnDeviceResource` and answers with a `DeviceResourceResult` (status, body with
content type or a message, optional `MaxAgeSeconds` for the browser cache). A plugin that serves
nothing answers `404`, a stopped one `503`, no answer within 60 s is `504`. The query string is
not passed on. The Samsung card's pictures are the working example
(`SamsungTvDeviceActor.Art.cs`).

A card may draw with plain DOM and ignore `ctx.host`. The usual way is a React component on the
SDK, which shares the page's one React instance and keeps the bundle small (the three shipped
cards are 17–20 kB).

## Writing a card with the SDK

`frontend/plugin-sdk/` is a local shim, not a published package. A card imports only from
`react` and `@vidar/plugin-sdk`; the shared Vite config resolves both to the shim, which forwards
to the host's React and controls at run time.

```tsx
// src/Vidar.Communication.<X>/ui/card.tsx
import { useState } from 'react';
import { defineCard, SliderControl, type CardProps } from '@vidar/plugin-sdk';

function MyCard({ device, state, cmd }: CardProps) {
  return <SliderControl value={Number(state.volume ?? 0)} accentColor="var(--accent-primary)"
                        onCommit={v => cmd('volume', v)} />;
}

export const mount = defineCard(MyCard);
```

`defineCard` renders the component into its own root with the host's React, re-renders it on
every update, unmounts it on removal and reports a render error to the host.

The `react` shim lists the hooks and helpers cards use today (`frontend/plugin-sdk/react.ts`);
add a line there when a card needs another one. `React.<anything>` on the default import always
works.

### Files of a `ui/` folder

| File | Content |
| --- | --- |
| `card.tsx` | the card; exports `mount` |
| `vite.config.ts` | `export default pluginCardConfig(import.meta.dirname)` from `frontend/plugin-sdk/vite.plugin-card.config` |
| `package.json`, `package-lock.json` | `vite`, `typescript`, `@types/react`, `@types/react-dom` as dev dependencies; scripts `build` and `typecheck` |
| `tsconfig.json` | maps `@vidar/plugin-sdk` and the React types (copy from an existing card) |

`ui/dist` and `ui/node_modules` are ignored by git (root `.gitignore`) and by Docker
(`.dockerignore`).

### Worker project

```xml
<PropertyGroup>
  <DefaultItemExcludes>$(DefaultItemExcludes);ui/**</DefaultItemExcludes>
</PropertyGroup>
<ItemGroup>
  <EmbeddedResource Include="ui/dist/card.js" LogicalName="ui.card.js" Condition="Exists('ui/dist/card.js')" />
</ItemGroup>
```

`dotnet build` and the tests need neither Node nor the built file: without `ui/dist/card.js` the
worker declares no card and its devices get the platform's own controls.

### Dockerfile

The worker's Dockerfile builds the card in a Node stage that keeps the repository layout (the
Vite config reaches the SDK by relative path) and copies the result into the .NET stage before
`dotnet publish` — see `src/Vidar.Communication.Samsung/Dockerfile`.

## Build and check

```bash
cd src/Vidar.Communication.<X>/ui
npm ci
npm run build       # writes ui/dist/card.js
npm run typecheck   # needs `npm ci` in frontend/ as well (the SDK's types refer to the host's)
```

Then rebuild the worker so the new module is embedded. For frontend work against a running
stack nothing changes: the Vite dev server proxies `/api`, including the asset endpoint.

Changing the toolkit (`frontend/src/cards/toolkit.ts`, `frontend/plugin-sdk/contract.ts`) in a way
that breaks existing cards means raising `apiVersion`.
