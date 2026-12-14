# Design

## Context

See proposal.md for motivation. This change is written against master plus `capability-model-v2` (semantic `type`, `valueKind`, `fields`, `deviceClass` on descriptors and devices) and `plugin-manifest` (`PluginManifest`, `GET /api/applications` returning manifests, `RouteToPlugin` asks through `PluginRegistryActor`).

Facts from the code:

- All five custom cards share one props shape: `{ device: Device; state: Record<string, unknown>; cmd: (capabilityKey: string, value: unknown) => void }`. They import only `React`, the `Device` type and a few shared components (`SliderControl`, `ProgressBar`, `CapabilityIcon`, `EnumPicker`), and style through CSS variables from `theme/global.css`.
- `DeviceDetailPage.tsx` (lines ~356–388) dispatches: `communicationType` `spotify` / `samsung` / `bambu` → that card full-width; has key `vacuum.state` → `VacuumCard` plus generic cards for non-`vacuum.` keys; has key `target_temp` → `ClimateCard` plus generic cards for keys outside `CLIMATE_KEYS`; else generic. The light and cover presentations live inline in `renderCapabilityCard` keyed by `RICH_CONTROL_KEYS`.
- `DeviceRow.tsx` picks inline controls by key (`light`, `switch`, `dimmer`, `cover`, `motion`, `temperature`, …).
- The host frontend is one Vite build into `src/Vidar.Host/wwwroot`, with React in a `react-vendor` chunk. Workers are `Microsoft.NET.Sdk.Worker` projects with no HTTP listener; their Dockerfiles have only .NET stages.
- Cluster messages go through Akka remoting with the default maximum frame size (128 kB).

## Goals / Non-Goals

**Goals:**
- A device of any integration gets the best card its declared meaning allows, with no frontend change.
- An integration can deliver a card without the host image being rebuilt.
- A broken plugin card can never take down the device page.

**Non-Goals:**
- Isolating plugin code from the page (no iframe, no CSP sandbox). Plugins are trusted code the owner deploys; they already run inside the cluster.
- Plugin-delivered pages or navigation entries.
- Publishing the toolkit as a package; plugin UI projects in this repo reference a local shim.

## Decisions

### D1. Manifest UI section

```csharp
// PluginManifest gains: PluginUi? Ui = null
public sealed record PluginUi(List<PluginUiCard> Cards);
public sealed record PluginUiCard(
    string Asset,                       // file name, e.g. "card.js"
    string? DeviceClass = null,         // match: device class, or
    List<string>? CapabilityTypes = null, // match: device has all of these types; both null = all devices
    bool CoversAll = true,              // card presents every capability
    List<string>? Covers = null);       // else: capability types it presents
```

The applications API adds, per card, a `url` the frontend can import: `/api/applications/{id}/ui/{version}/{asset}`.

### D2. Delivery: embedded resource, pulled in chunks, cached by the host

A worker embeds its built module as an assembly resource under `ui/`. `PluginActorBase` gains:

```csharp
public sealed record GetUiAsset(string Asset, int Offset);
public sealed record UiAssetChunk(string Asset, byte[] Data, int TotalLength, string Version, bool Found);
```

`PluginActorBase` answers `GetUiAsset` from `GetType().Assembly` resources (name match on `ui.<asset>`), 48 kB per chunk, `Version` = first 16 hex chars of the SHA-256 of the whole asset. The asset list and versions are computed once at actor start and put into the manifest that is announced, so the version is known to the host before any fetch.

Host: `PluginUiAssetCache` (singleton, in memory, keyed by `(pluginId, asset, version)`) and `GET /api/applications/{id}/ui/{version}/{asset}`:

1. Manifest must declare `asset` → else 404 without contacting the plugin.
2. Cache hit → 200.
3. Miss → loop `Ask<UiAssetChunk>(RouteToPlugin(id, GetUiAsset(asset, offset)), 10 s)` until `TotalLength` bytes are assembled; `Found == false` or plugin unavailable or timeout → 503.
4. `TotalLength` over 2 MB → 503 and a warning.
5. Reject if the assembled content's version differs from the requested one → 404 (stale address after an upgrade); the frontend always takes the address from the current manifest.
6. Respond `Content-Type: text/javascript`, `Cache-Control: public, max-age=31536000, immutable`.

*Alternatives considered:*
- Workers expose HTTP and the host reverse-proxies. Rejected: every worker would need a listener, a port and compose wiring, against the "workers only speak cluster" shape.
- Raise Akka's frame size and send the asset in one message. Rejected: a global transport setting on every node for one feature.
- Build plugin cards into the host image from each plugin's folder. Rejected: it does not let a plugin outside this repository bring UI, which is the point.

### D3. Card module contract

A plugin asset is an ES module with one export:

```ts
export function mount(container: HTMLElement, ctx: CardContext): CardHandle;

interface CardContext {
  device: Device; state: Record<string, unknown>;
  cmd(capabilityKey: string, value: unknown): void;
  host: {
    React: typeof React; createRoot: typeof createRoot;
    ui: { SliderControl, ToggleSwitch, ProgressBar, EnumPicker, CapabilityIcon, StatusDot };
    snapshotUrl(deviceId: string): string;
    apiVersion: 1;
  };
}
interface CardHandle { update(next: { device: Device; state: Record<string, unknown> }): void; unmount(): void; }
```

The host passes its own React through `ctx.host`, so a plugin card built with React externalised stays small and shares one React instance; a plugin may also ignore it and draw with plain DOM. `apiVersion` lets a later host change the toolkit without silently breaking old cards.

Plugin UI projects (`src/Vidar.Communication.<X>/ui/`): `card.tsx`, `vite.config.ts` in library mode (`formats: ['es']`, output `card.js`, React and the toolkit resolved to a tiny local shim `frontend/plugin-sdk/` that re-exports from a module-level `ctx.host` captured in `mount`). The existing card components move there nearly verbatim: their imports of `../types`, `./SliderControl` etc. become imports from the shim, and a 15-line `mount` wrapper renders them with `ctx.host.createRoot`.

### D4. Frontend card selection

`frontend/src/cards/registry.ts`:

```ts
selectCard(device, manifests): { kind: 'plugin', card } | { kind: 'builtin', id } | { kind: 'generic' }
```

1. Plugin card: first card in `manifests[device.communicationType].ui.cards` whose `deviceClass` equals the device's or whose `capabilityTypes` are all present (both null matches).
2. Built-in, first match: `vacuum` (any type starting `vacuum.`), `climate` (has `climate.target_temperature`), `media-player` (has `media.playback` or `media.volume`), then per-capability rich cards `light` and `cover.position`.
3. Generic.

`DeviceDetailPage.tsx` loses every `communicationType` and key test. Built-in whole-device cards render full width, followed by generic cards for capabilities whose type is outside the card's `covers` list. Light and cover move out of `renderCapabilityCard` into `cards/LightCard.tsx` and `cards/CoverCard.tsx`, selected per capability by type.

Built-in cards resolve capabilities through a helper `byType(device, type)` returning the descriptor (and therefore the key to command), replacing literal keys: `VacuumCard` (`vacuum.*` types equal today's keys), `ClimateCard` (`temperature`, `climate.target_temperature`, `climate.mode`, `climate.valve`), new `MediaPlayerCard` (`media.power`, `media.playback`, `media.volume`, `media.mute`, `media.track`, `media.now_playing`, `media.source`).

`components/PluginCardHost.tsx`: given a card URL, `import(/* @vite-ignore */ url)`, call `mount`, call `update` on prop change, `unmount` on cleanup. It wraps load, mount and update in try/catch and sits inside a React error boundary; any failure switches the device to the generic rendering with an inline notice. Manifests come from the existing `getApplications()` call, cached in a context provider so every device row does not refetch.

`DeviceRow.tsx`: inline controls chosen by type through the same `byType` helper (`switch`, composite `light` → `{ on }`, `level`, `cover.position`, `motion`, `temperature`, `power`, `energy`, `humidity`, `contact`, `battery`, `presence`).

### D5. Moving the three cards

- Spotify → `src/Vidar.Communication.Spotify/ui/`, card declared for `DeviceClass = media_player`, `CoversAll = true`.
- Samsung → `ui/`, declared for `DeviceClass = tv`, `CoversAll = true`.
- Bambu → `ui/`, declared for `DeviceClass = printer`, `CoversAll = true`; uses `ctx.host.snapshotUrl`.

Each worker's `.csproj` embeds `ui/dist/card.js` (`<EmbeddedResource Include="ui/dist/card.js" LogicalName="ui.card.js" Condition="Exists('ui/dist/card.js')" />`), so `dotnet build` and tests work without Node; a missing resource simply means the manifest declares no card. Each Dockerfile gains a Node stage that builds `ui/` (with `frontend/plugin-sdk/` copied in) before `dotnet publish`.

The three components are then deleted from `frontend/src/components`.

### D6. Development loop

`npm run build` in a plugin's `ui/` writes `ui/dist/card.js`; `ui/dist` is gitignored. For local frontend work against a running stack nothing changes: the Vite dev server proxies `/api`, including the asset endpoint.

## Risks / Trade-offs

- [Plugin code runs unsandboxed in the page] → accepted and stated as a non-goal; only integrations the owner deploys can register.
- [A plugin card built against toolkit `apiVersion` 1 meets a newer host] → the host keeps `apiVersion` in the context; a card can check it; breaking the toolkit requires bumping it and is a host decision.
- [Two React instances if a plugin bundles its own] → works (separate root in the container), costs bytes; the shim makes sharing the default.
- [Asset fetch on first view adds latency] → one round of chunked asks (three cards are each well under 100 kB), then cached in the host and immutable in the browser.
- [Host cache is lost on host restart while a worker is down] → card falls back to generic controls with the notice until the worker returns.
- [Moved cards regress visually] → components move nearly verbatim; live check compares each against the running stack before the change.
- [Docker build time grows by three Node stages] → small library builds with a shared lockfile layer.
- [Media-player card is new UI] → it only appears for devices with `media.*` types and no plugin card; today that is none on master, so it cannot regress existing devices. It is what the unmerged Onkyo integration would get.

## Migration Plan

1. Core: manifest UI section, asset messages, base-class asset serving (additive).
2. Host: asset cache and endpoint.
3. Frontend: registry, `PluginCardHost`, toolkit, built-in cards rebound to types, row controls by type. At this point the three custom cards are still compiled in and selected through a temporary registry entry, so the page works end to end.
4. Workers: `ui/` projects, embedded resources, Dockerfile stages, manifest declarations.
5. Remove the three components and the temporary entries from the host frontend.
6. Full-stack rebuild.

Rollback: revert and rebuild; no stored data changes.
