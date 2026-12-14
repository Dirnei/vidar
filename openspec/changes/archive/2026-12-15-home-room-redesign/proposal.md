# Proposal

## Why

The landing page lists every device of every room in equal-weight cards. It wastes space, has no fixed place for values, and tells nothing at a glance: to learn that the living room is lit and 21° you read every row. The rich controls exist only on the device page. The owner uses Vidar mainly to check the house and to operate a room, on a desktop and on a phone, and the current pages serve neither well.

## What Changes

- **BREAKING (UI)**: The landing page becomes a two-level structure. Home shows one tile per room and nothing device-level; a room opens its own screen with the controls.
- Home shows the outdoor temperature and, per room: name, temperature, a heating indicator, and icons only for what is active (lights on with a count, running devices, problems). No device rows, toggles, sensor lists or status sentences on home.
- A new room screen: room readings as icon-plus-value, a three-zone room control (blinds, lights, volume), and the room's devices as cards.
- A new value control used by the room control and the device cards: the card itself is the slider. It shows the reported value and the requested value separately, marks the difference in its own colour, and sends a command only on release.
- Cards and tiles keep a constant size in every state.
- A new visual language for the whole frontend: graphite gray dark theme, warm-white for "lit" and for the primary action, colour reserved for state. All existing pages (All devices, device, group, Setup, Applications, Webhooks, Thresholds) are restyled to it.
- Phone layouts are designed for home and room only. The configuration pages stay reachable on a phone but are desktop-first.
- Room management (add room, create group) leaves the landing page and moves behind an explicit entry.
- The device-health presentation is adapted to the compact cards: an unreachable device stays unmistakable, but the reason and last-updated time move to the device page.

Out of scope, named so they are not assumed:

- Scenes and global actions on home. The layout reserves the place; a scene concept is a separate change.
- A Loxone "room is heating" value. This change defines how the frontend shows it; emitting it from the Loxone worker is a separate change.
- New backend endpoints. Room summaries are derived in the frontend from data it already loads.

Reference mockup (interactive): https://claude.ai/artifact/6dD2sCs2gtwL63EHCMfuWS

## Capabilities

### New Capabilities

- `frontend/home-overview`: what the home screen shows per room and for the house, and how it leads into a room.
- `frontend/room-view`: the room screen: readings, the three-zone room control, the room's device cards, and room-wide off.
- `frontend/value-controls`: the card-as-slider control: gestures, reported versus requested value, send-on-release, constant size.
- `frontend/visual-language`: the theme, the meaning of each colour, and which views are designed for a phone.

### Modified Capabilities

- `frontend/device-health-ui`: the device-card requirement changes (compact card shows the unreachable state without reason and time, which stay on the device page), and the global indicator must also be reachable on a phone, where there is no sidebar.

## Impact

- `frontend/src/pages/RoomsPage.tsx` is replaced by a home page; a new room page and route are added; `RoomCard`, `DeviceRow` and `GroupRow` are retired from the overview.
- `frontend/src/theme/global.css` tokens and the shared controls (`SliderControl`, `ToggleSwitch`, `CapabilityIcon`, `cardParts`) change; every page is restyled.
- `frontend/src/cards/toolkit.ts` lends `SliderControl` and theme variables to plugin cards (`apiVersion: 1`). Plugin cards built against it must keep working; see design.
- `frontend/src/components/TabNav.tsx`: the phone bottom tab bar is replaced by a single menu entry.
- `src/Vidar.Core/Capabilities/CapabilityTypes.cs`: one new semantic type for "heating active".
- Overlaps with the in-flight `plugin-ui-templates` change (plugin-delivered cards); sequencing is addressed in design.
- No API, MQTT or persistence changes.
