# Design

## Context

See proposal.md for motivation. The interactive mockup at https://claude.ai/artifact/6dD2sCs2gtwL63EHCMfuWS is the visual reference; where this document and the mockup differ, the specs win.

What shapes the approach:

- The landing page (`RoomsPage`) loads rooms, then devices and groups per room, and reloads everything on every state, device-health and plugin-health event (coalesced). All data home and room need is already in those responses.
- Capabilities carry a semantic `type` (`light`, `cover.position`, `temperature`, `scene`, `media.*`, `climate.*`, `weather.*`, `vacuum.*`). `cards/registry.ts` already selects presentation by type, never by integration.
- `DeviceRow` keeps optimistic overrides per row and clears them when new device state arrives. The existing `SliderControl` already sends on commit.
- The plugin card contract (`cards/toolkit.ts`, `apiVersion: 1`) lends plugin cards `SliderControl`, `ToggleSwitch`, `ProgressBar`, `EnumPicker`, `CapabilityIcon`, `StatusDot` and the theme through CSS variables.
- The frontend has no test runner: only `build` (tsc + vite) and `lint`.
- `plugin-ui-templates` and `capability-model-v2` are in flight and touch `DeviceDetailPage`, `DeviceRow` and the cards.

## Goals / Non-Goals

**Goals:**

- Home and room read at a glance and operate with one thumb.
- One value control, one card shape, one set of tokens, used by every page.
- Everything a tile or zone shows is derived from capability types, so a new integration appears correctly without frontend changes.

**Non-Goals:**

- No new host endpoints, no server-side room summary.
- No scene engine and no global actions on home.
- No change to the plugin card contract version.
- No drag-and-drop ordering of rooms or cards.

## Decisions

### 1. Room summaries are derived in the frontend

A pure function `summarizeRoom(devices) -> RoomSummary` computes temperature, lights on, running kinds, problems and heating from capability types and state. Home maps it over the per-room device lists it already loads.

- Why: no backend work, and the rules live next to the registry that already encodes "what a capability means".
- Alternative: a host endpoint returning summaries. Rejected for now; it duplicates capability semantics in C# and the device lists are needed anyway when a room is opened. Revisit if home becomes slow with many devices.

Derivation rules (all by capability `type`):

| Summary field | Rule |
|---|---|
| temperature | mean of `temperature` values of reachable devices; devices that also have `climate.target_temperature` count once |
| lights on | count of devices whose `light` state has `on: true`, plus `switch` devices with device class light |
| running | `media.playback` playing; any `vacuum.*` state that is an active cleaning state; printer and vehicle through their declared progress or charging types |
| problems | `contact` open; effective health `unreachable` |
| heating | any `climate.heating` true |
| outdoor temperature | `temperature` of the first device that has any `weather.*` capability |

### 2. One new capability type: `climate.heating`

A boolean meaning "this zone is calling for heat right now". It is distinct from having a target temperature or being in a heating mode. The frontend shows the flame only for this type.

- Why: `climate.mode` and `climate.valve` do not answer "is it heating now" uniformly across integrations.
- Alternative: infer from `climate.valve > 0`. Rejected: valve position is not reported by all climate devices and its meaning differs per vendor.
- The Loxone worker emitting it is a separate change; until then no room shows the flame.

### 3. Two routes, one data hook

`/` is home, `/rooms/:id` is the room. A shared hook owns loading and the coalesced live reload that `RoomsPage` has today. `RoomCard`, `DeviceRow` and `GroupRow` are no longer used by the overview; `DeviceRow` stays until All devices is restyled in the same change, then is replaced by the device card.

### 4. The value control is a gesture state machine, separate from rendering

One hook implements the gestures for both orientations:

```
idle --pointerdown--> pressed
pressed --release, no hold, no move--> tap action --> idle
pressed --move > threshold, axis ok, hold not required--> dragging      (cards)
pressed --held 250 ms--> armed --move--> dragging                        (zones)
pressed --move > threshold before hold--> abandoned (page scrolls)       (zones)
dragging --release--> commit(draft) --> idle
any --pointercancel--> idle, draft dropped
```

- Cards slide horizontally and set `touch-action: pan-y`, so vertical swipes scroll natively and no hold is needed.
- Zones slide vertically, which collides with scrolling. They require the hold, and they must hand an early swipe back to the browser. `touch-action` cannot change mid-gesture, so zones use `touch-action: pan-y` and, once armed, a non-passive `touchmove` listener that prevents default. This is the one place native listeners are attached by hand.
- Thresholds (6 px tap/drag, 8 px card drag start, 250 ms hold) are constants in one place; they were chosen in the mockup and are expected to be tuned on a real phone.
- Alternative: a slider library. Rejected: none models hold-to-arm plus reported/requested rendering, and the control is small.

### 5. Requested versus reported value lives in one client-side store

A small store keyed by `deviceId + capabilityKey` holds `{ requested, since }`:

- set when a command is sent on release;
- cleared when a reported value equals the requested one (within the capability's step), when the command is rejected, or after a timeout;
- read by cards and zones to draw the pending range and the "40% → 80%" text.

The draft during a drag is local component state and never enters the store. This replaces `DeviceRow`'s per-row optimistic map, so a value requested from the room control shows as pending on the device's card too.

- Timeout: 60 s for covers, 10 s for everything else, as constants. Why two: a blind legitimately travels for tens of seconds; a light that has not answered in 10 s will not.
- Alternative: have the host report requested values. Rejected: it needs a platform change and the frontend already knows what it asked for. A second browser will not see another client's pending range; accepted.

### 6. Room control zones bind by capability type

| Zone | Devices | Tap | Slide |
|---|---|---|---|
| lights | every device with `light`, or `switch` with class light | next option of the room's `scene` capability if one device in the room has it; otherwise toggle all | brightness of every light that is on |
| blinds | every device with `cover.position` | fully open if all closed, else close | position of all |
| volume | the device with `media.volume` that is playing, else the first | none | volume |

Commands fan out from the frontend, one per device, as today's group commands do for groups. Where a room has a device group covering the same devices, the zone still addresses devices directly; groups keep their own card.

### 7. Tokens first, then components, then pages

`theme/global.css` variables are replaced with the new palette under the same variable names where a name still fits (`--bg-base`, `--bg-elevated`, `--text-primary`, `--accent-primary`, …) and new ones are added (`--lit`, `--on-lit`, `--pending`, `--heat`). Keeping names means plugin cards and not-yet-restyled components pick up the new colours immediately.

Palette, from the mockup:

| Role | Value |
|---|---|
| page ground | `#2B2C30` |
| sidebar | `#25262A` |
| card | `#383A3F` |
| hairline | `rgba(255,255,255,0.09)` |
| text | `#F3F1ED` |
| muted text | `#B9B6B0` |
| lit / primary surface | `#F6EFE2`, content `#2A2520` |
| light accent | `#F3BE6C` on gray, `#9A5B08` on lit |
| heating | `#FF9447` on gray, `#C2500C` on lit |
| problem | `#FF9E8C` on gray, `#B03A28` on lit |
| pending | `#7FB2E5` |

The current muted text `#6B6560` fails 4.5:1 and is not carried over. One typeface (Outfit) replaces the Outfit/Nunito Sans pair; the Playfair logo stays.

### 8. Icons: one library instead of hand-drawn paths

`CapabilityIcon` keeps its interface and switches its drawings to one stroke icon set bundled as individual SVG paths (no icon font, no runtime fetch), so plugin cards using `CapabilityIcon` change with it.

- Alternative: keep the hand-drawn set and add the missing ones. Rejected: the mockup needed a dozen new glyphs and the existing ones are not on a common grid.

### 9. Plugin cards keep `apiVersion: 1`

The toolkit keeps lending the same six controls with the same props. `SliderControl` is restyled but keeps `value / min / max / onCommit / className / accentColor`. The new card-as-slider is host-internal and is not added to the toolkit in this change.

- Why: adding it would change the contract while `plugin-ui-templates` is still landing.

### 10. A test runner for the logic only

Vitest is added as a dev dependency to test the three pieces of pure logic: `summarizeRoom`, the gesture state machine (driven with synthetic events), and the pending store. No component or browser tests are introduced here; visual verification is against the mockup in the running app.

### 11. Sequencing with in-flight changes

This change lands after `capability-model-v2` and `plugin-ui-templates` are archived. Both rewrite the card selection this change builds on; restyling first would mean restyling twice.

## Risks / Trade-offs

- [Vertical zone gesture fights page scroll on iOS Safari] → Isolate it in the gesture hook with the non-passive listener; test on a real iPhone before building the pages on top; fallback is a horizontal zone layout on phones, which needs no hold.
- [Frontend fan-out of zone commands is slow or partial for many lights] → Send in parallel, show each device's own pending state so a straggler is visible; a room-level command is a later backend option.
- [Pending range sticks because a device reports a rounded value (79 instead of 80)] → Compare within the capability's declared step, and always clear on timeout.
- [Warm-white lit tiles are loud when many rooms are lit] → Accepted by the owner in the mockup; the lit style is one token pair, so it can be toned down without touching components.
- [Restyling eight pages in one change is large] → Tokens-first keeps the app usable at every step; pages are separate task groups and can ship one by one.
- [Averaging temperatures hides a cold corner] → The room screen shows each source; home is a glance value by definition.
- [No server-side summary means home loads every device] → Same cost as today's landing page.

## Migration Plan

1. Land tokens and shared controls; every page changes colour at once and stays functional.
2. Land the value control and pending store behind the existing pages (All devices keeps `DeviceRow` until its group).
3. Add `/rooms/:id`, then switch `/` to the new home. The old `RoomsPage` is deleted in the same step; rollback is reverting that commit.
4. Restyle the remaining pages one group at a time.

No data migration. Rollback at any step is a revert of that step's commits.

## Implementation notes

Found while building; each differs from what is written above or in the specs.

- **Running kinds are media, vacuum and fan only.** The home-overview spec also names a printer printing and a vehicle charging. No semantic capability type says either, so the summary cannot derive them without reading integration-specific keys. They need a type each (for example `printer.state`, `vehicle.charging`) before the tile can show them. Open: add the types, or drop the two from the spec.
- **A weather station is not a room thermometer.** A device with any `weather.*` capability is left out of the room's temperature and humidity; its first `temperature` capability is the outdoor temperature. A station's indoor sensor is therefore not counted for its room: its two temperatures share one type and cannot be told apart by type.
- **Icons are Lucide** (`lucide-react`, tree-shaken per icon). It has no robot vacuum; a vacuum uses the generic dot.
- **Palette changes from the table in decision 7**, made to reach 4.5:1: muted text on lit is `#54493F`, heating on lit is `#B0480A`, the pending band is 40 % on gray and 50 % on lit, and captions and zone labels use the full text tone because they sit over the fill. On a lit card the value is in the text tone and only the icon carries the accent. Measured ratios are in `frontend/README.md`.
- **All devices keeps its faceted filter panel** (room, capability, protocol, status with counts) instead of the filter pills of the mockup: it already works with the `?status=Unreachable` link and filters by more than a pill row could.
- **`/api/rooms/{id}/devices` does not return grouped devices**, so a room shows a group's card and not its members; no duplication to handle.
- **Old hue tokens are neutral.** `--accent-blue`, `--accent-green` and `--accent-teal` now resolve to the text tone and `--accent-red` to the problem colour, so plugin cards and not-yet-restyled components stop colouring values by kind without being edited.

## Open Questions

- Whether the room's readings row should link each reading to its source device. Not specified; leave unlinked for now.
