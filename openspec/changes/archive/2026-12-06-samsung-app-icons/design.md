# Design

## Context

`SamsungTvDeviceActor` holds the remote-control WebSocket (`samsung.remote.control`) open and uses it for key presses only; nothing that arrives on it is read except the pairing token. Apps are offered from `SamsungAppCatalog` after a REST probe per id, as numeric options of `app_launch`. Device resources (`/api/devices/{id}/resources/{path}`) exist since `samsung-frame-art`.

## What the TV does (verified read-only on a 2017 Q7 and a 2023 Frame)

After `ms.channel.connect` on the remote-control channel:

| Sent (`ms.channel.emit`, `to: "host"`) | Answered |
| --- | --- |
| event `ed.installedApp.get` | event `ed.installedApp.get`, `data.data` = array of `{appId, app_type, icon, is_lock, name}` |
| event `ed.apps.icon`, `data: {iconPath}` | event `ed.apps.icon`, `data` = `{iconPath, imageBase64}`; a 250x250 PNG of about 5 kB |

- Q7: 51 apps. 50 have a numeric id and `app_type` 2, and `GET :8001/api/v2/applications/<id>` answers 200 for each. One, `org.tizen.browser` (`app_type` 4), answers 404 there, so it cannot be launched by REST.
- Names are the TV's (localised, sometimes long: "Spotify – Musik und Podcasts"); two apps may share a name (two "ARTE"). Ids differ per model year (Apple TV is `3202106024097` on the Q7).
- Frame in art mode: no answer to `ed.installedApp.get` within 15 s. The list can be unavailable. (The Frame was in art mode throughout and was not woken, so its answer while awake is not recorded.)
- Through the plugin's own classes (`SamsungRemoteClient` + `SamsungAppLibraryActor`, script, read-only): Q7 list after 0.55 s, 51 apps, 1 hidden; all 51 icons in 0.5 s with 4 requests in flight, all PNG, 2–141 kB, 786 kB together; the versioned address answered with `max-age` 30 days. Frame in art mode: fallback after the 10 s timeout.

## Decisions

### D1 A child actor per TV holds the list and the icons

`SamsungAppLibraryActor`, child of the device actor like `SamsungArtLibraryActor`. The device actor hands it the remote channel, every frame arriving on it, the probe result and resource requests under `apps`. Pure protocol code (frames, parsing, merge, ordering) is `SamsungInstalledApps`.

- The list is asked for when the TV says `ms.channel.connect` (every reconnect), and again when the `apps` resource is read and the list is older than 5 minutes or missing (at most one request per 30 s). No answer within 10 s: the request is dropped and the fallback stays.
- Truth: the TV list when there is one; else the probe result; else the first-offer list. `extraApps` entries whose id is not already present are appended in every case.
- Replies are correlated by event name, icons by `iconPath`. At most 4 icon requests are in flight; one not answered within 10 s fails with 504.

### D2 The list and the icons are device resources, not state

Capability state is persisted and written to history; a list of 50 entries and images do not belong there.

- `GET apps` → `{source: "tv"|"probe"|"builtin", refreshing, apps: [{id, name, option, hidden, icon}]}` in display order. `option` is the `app_launch` value when the id is one of the built-in or extra ids; `icon` is the icon's content version once it is in memory, `""` when the TV has an icon that was not fetched yet, `null` when there is none. Answered at once from what is known; `refreshing` tells the card to read again shortly.
- `GET apps/icons/{appId}` and `GET apps/icons/{appId}/{version}` → the image. The version is part of the path because the host does not pass the query string on: only when it equals the content hash is the answer cacheable (30 days); any other address is answered `no-store`. The content type comes from the image's magic bytes (PNG, JPEG); anything else is 502.
- The client names an app id, never a path: the icon path is looked up in the TV's own list.

### D3 Icons are passed through and never stored

App icons are third-party trademarks. They are not put into the repository, MongoDB, device state or history; the worker only relays what the TV itself delivers, at run time, to the page of that TV's owner. They live in the worker's memory per TV: at most 300 icons of at most 512 kB each, dropped when the app leaves the list and when the actor stops.

### D4 Launch by id is a second capability, `app_launch_id`

Read in `CommandValidator`: a numeric capability with `Options` accepts only the option values, so the TV's full list cannot go through `app_launch` without giving every app a stable number, which a TV-reported list does not have. A `String` capability accepts any text. So: `app_launch_id` (text, commandable, type `media.app_id`), value = app id. Chosen over a POST resource because a command is validated, logged and usable from automations like any other; a resource is for what a command cannot carry.

- The plugin accepts only ids of letters, digits, `.`, `_`, `-` (max 100), since the id becomes part of the REST address. It does not require the id to be in the list: an automation may hold an id while the list is unavailable; the TV answers 404 for one it does not have.
- A refused launch by id is logged, not reported as "unreachable" (the REST poll owns that verdict).
- Test seam: `SamsungTvDeviceActor.Props` takes an optional `HttpMessageHandler` standing in for the TV's REST interface.
- `app_launch` is untouched: same options (probe result), same values, same REST POST. The `ed.apps.launch` socket event is not used.

### D5 Order and noise

Well-known apps first, in the built-in list's order (matched by id, or by the TV's name beginning with the built-in name), then the extra apps, then the rest by name. A well-known app the owner added as an extra under this model's id keeps its well-known place. Hidden by default: entries whose id is not a number. That is the one class verified as not launchable through REST (`org.tizen.browser` → 404). `app_type` is not used: on newer models launchable native apps carry type 4 too. No name blocklist; the card has a "show all" switch.

### D6 Card

Invoked `frontend-design` first. The app section becomes a grid of square icon tiles (the TV's 250x250 art on a 56 px rounded tile, name beneath, two lines at most), `repeat(auto-fill, minmax(72px, 1fr))` so a phone gets four per row. A tile without an icon shows the app's initial on the neutral surface. The grid is cut after three rows with a "Show all N" switch, so the remote below stays within reach on a phone; the same switch reveals the hidden entries (dimmed). The card sends `app_launch_id`; on a worker without that capability it falls back to the text buttons of `app_launch`.

### D7 The grid sits beside the remote

The card is a container (`container: stv / inline-size`), so the layout follows the card's width, not the window's (the page has a sidebar). Remote and key rows are one block, the apps the other. From 800 px card width they are two columns: 444 px for the controls (the remote's natural width) and the rest for the apps, divided by a hairline. Below that the apps follow directly under the controls. The three-row cut stays in both.

### D8 The owner's arrangement is a setting of the plugin, one key per TV

What is stored: `{"order":[app ids],"hidden":[app ids]}` under the plugin settings key `appLayout_<native id, sanitised>` (a settings key becomes a field name in the database).

- Route: `POST apps/layout` (the resource controller relays GET, POST and DELETE only, so not PUT). The bridge answers it itself, because only `PluginActorBase.SaveSettings` (`UpdatePluginSettings`) can store: the host merges the patch into the stored config and answers `IntegrationConfigChanged`. Undeclared keys survive a save from the settings page (it only touches declared fields). Nothing re-registers the device, so the TV's actor keeps running; a declared per-device setting would restart it on every drag.
- The bridge tells the TV's actor at once (`LayoutChanged`) and again on `OnPluginRegistered` / `OnConfigChanged` / child start, so a restart restores it. `enabled` is not part of the patch. An empty arrangement removes the key.
- Read: no separate resource. `GET apps` arrives arranged: placed apps first in the owner's order, then the others (apps the TV reported later) in the default order; each entry carries `userHidden` next to `hidden`.
- Validation (`SamsungAppLayout.Parse`): ids by the rule of launch-by-id, at most 500 per list, body at most 32 kB, duplicates dropped; anything else is 400 and nothing is stored. A stored value that does not parse counts as none.
- It is presentation only: `app_launch`, its options and `app_launch_id` do not look at it. A hidden app can still be launched by an automation.
- Card: one "Arrange" toggle. In it every app is shown, the icon is the drag handle (pointer events: mouse, pen, touch; a bar marks the landing place, the list changes on release), and each tile has earlier / hide / later buttons, which are the keyboard path. Changes are stored 0.6 s after the last one and on leaving. Outside it hidden apps are gone; "Show all" still reveals them dimmed.

## Platform change: none

Device resources, commands and plugin-owned settings as they are suffice. Nothing in `src/Vidar.Host`, `src/Vidar.Core` or `frontend/src` changes.

## Risks

- The layout save is answered before the host confirmed storing it; a host that is down at that moment loses the change (the grid shows it until the next restart).
- On an installation where the integration has no stored config yet, the first save creates one with the host's default for `enabled`; the application list may then show the integration as stopped although its TVs keep working.

- A TV that answers the list request late (after 10 s) is still taken: an answer is accepted whenever it arrives.
- First view after a worker start loads each icon through the TV once (uncached address); from the second read of the list on, addresses are versioned and cached by the browser.
