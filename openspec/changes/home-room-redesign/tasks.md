# Tasks

Prerequisite: `capability-model-v2` and `plugin-ui-templates` are archived (design, decision 11).

## 1. Test runner and tokens

- [ ] 1.1 Add Vitest as a frontend dev dependency with a `test` script; verify `npm test` runs and passes one placeholder test
- [ ] 1.2 Replace the palette in `theme/global.css` with the values in design decision 7, keeping existing variable names and adding `--lit`, `--on-lit`, `--pending`, `--heat`; verify `npm run build` passes and every existing page renders in gray with light text
- [ ] 1.3 Switch body and heading type to the single typeface and remove the unused font load from `index.html`; verify in the network panel that only the kept families are requested
- [ ] 1.4 Check every text/surface pair of the palette for 4.5:1 and record the measured ratios in a short table in `frontend/README.md`; verify no pair is below 4.5:1

## 2. Icons and shared controls

- [ ] 2.1 Choose the icon library (design, open question), add it bundled as SVG paths, and redraw `CapabilityIcon` with it behind the same props; verify every capability type used in `cards/registry.ts` still resolves to an icon and the build has no icon font or runtime icon request
- [ ] 2.2 Add the icons home and room need (light, cover, media, speaker, vacuum, printer, vehicle, contact, warning, heating, humidity, motion, weather); verify each renders at 20 and 24 px
- [ ] 2.3 Restyle `SliderControl`, `ToggleSwitch`, `ProgressBar`, `EnumPicker` and `StatusDot` to the tokens without changing their props; verify a plugin-delivered card (Spotify or Samsung) still renders and operates its device
- [ ] 2.4 Restyle buttons, inputs, selects and the dialog shell in `global.css` (pill shape, one warm-white primary); verify `ActionDialog` and `ConfigureDeviceModal` are usable and show at most one primary button

## 3. Room summary logic

- [ ] 3.1 Add `climate.heating` to `CapabilityTypes.cs` and to the frontend's known types; verify `dotnet build /p:NuGetAudit=false` passes and the existing capability tests pass
- [ ] 3.2 Implement `summarizeRoom(devices)` per the derivation table in design decision 1; verify with unit tests covering: no devices, one and several temperature sources, lights on count, each running kind, open contact, unreachable device, heating true/false/absent
- [ ] 3.3 Implement outdoor-temperature selection from the weather device; verify with unit tests for present, absent and unreachable weather device

## 4. Value control

- [ ] 4.1 Implement the gesture state machine hook for both orientations per design decision 4; verify with unit tests driving synthetic pointer events: tap, card drag, hold-then-drag, swipe before hold, hold without drag, cancel
- [ ] 4.2 Implement the pending store per design decision 5 (set on send, clear on match within step, on rejection, on timeout); verify with unit tests using fake timers for each clearing path
- [ ] 4.3 Build the device card (fixed height, fill for reported value, pending range, "from → to" text, tap toggles, drag adjusts, send on release); verify in the running app against a real cover that one command is sent per drag and the pending range closes as the cover moves
- [ ] 4.4 Add keyboard and assistive support to the card (focus, Enter/Space, arrows, name and value exposed); verify by operating a light with the keyboard only
- [ ] 4.5 Show a rejected command's reason on the card and drop the pending value; verify by sending a command the platform rejects
- [ ] 4.6 Verify on a real phone that vertical swipes over a column of cards scroll the page and change no value

## 5. Room screen

- [ ] 5.1 Extract the rooms data hook (load plus coalesced live reload) from `RoomsPage`; verify the existing landing page still updates live through it
- [ ] 5.2 Add the `/rooms/:id` route and page with header, back to home, and readings row; verify reload on a room URL shows the same room and a room without sensors shows no readings row
- [ ] 5.3 Build the room control with zone presence rules (design decision 6); verify rooms with three, one and zero controllable kinds show three zones, one zone and no control
- [ ] 5.4 Implement the lights zone (scene step or toggle-all on tap, brightness of lit lights on slide); verify against a Loxone room with scenes and a room with plain lights
- [ ] 5.5 Implement the blinds and volume zones including the playing-device rule; verify blinds tap closes from a partly open position and volume addresses the playing device
- [ ] 5.6 Make zones hand an early swipe back to the page and slide only after a hold; verify on a real iPhone and an Android phone that the page scrolls from a zone and that hold-then-drag slides
- [ ] 5.7 Render the room's devices and groups as cards, with a way to the device page from each; verify zone and cards stay in sync in both directions and after a wall-switch change
- [ ] 5.8 Add room-wide "All off" (lights and switchable devices only); verify covers and heating targets are untouched

## 6. Home screen

- [ ] 6.1 Build the room tile (name, temperature, heating icon, activity icons with accessible labels, lit style, constant size); verify against the home-overview scenarios with rooms that are lit, quiet, heating, problematic and empty
- [ ] 6.2 Replace the landing page with home: outdoor temperature, tile grid, tile opens the room; delete `RoomsPage`, `RoomCard` and the overview use of `DeviceRow` and `GroupRow`; verify no device name or control appears on home and tiles update live
- [ ] 6.3 Move add-room and create-group behind a room-management entry on home; verify both still work and the landing page shows no input before the entry is opened
- [ ] 6.4 Phone layout for home and room: two-column tiles, no tab bar, single menu entry on home, unreachable indicator visible on home; verify at 390 px width with no horizontal scroll and 44 px targets

## 7. Device health on the new surfaces

- [ ] 7.1 Unreachable device card: dimmed, marked in the problem colour, same size, not operable; verify by stopping an integration and checking card, room tile icon and recovery without reload
- [ ] 7.2 Keep last-updated time and reason on the device page and the global indicator in the sidebar; verify the indicator's list contains exactly the unreachable devices

## 8. Remaining pages

- [ ] 8.1 All devices: search field, filter pills, device cards with the room as caption, replacing `DeviceRow`; delete `DeviceRow`; verify the `?status=Unreachable` link from the indicator still filters correctly
- [ ] 8.2 Device page: controls and readings as cards, history as a table panel, settings in the new inputs; verify built-in cards (vacuum, climate, media player, light, cover) and one plugin card render and operate
- [ ] 8.3 Group page in the room-screen pattern; verify a group command still reaches all members
- [ ] 8.4 Setup: found devices and add-by-address as cards with one primary action each; verify accepting a discovered device and one add-by-address action end to end
- [ ] 8.5 Applications: provider and consumer cards with status line, problem colour and primary action for an integration that needs attention; verify against a running, a degraded and a stopped integration
- [ ] 8.6 Webhooks and Thresholds: lists and tables in panels, rule editor and payload view in the new inputs; verify creating a rule and copying a webhook address
- [ ] 8.7 Narrow-screen check of the configuration pages: content stacks and tables scroll inside their panel; verify each page at 390 px has no page-level horizontal scroll

## 9. Integration check

- [ ] 9.1 Rebuild the full Docker stack and walk home, a room and every other page on desktop and on a phone against the mockup; record deviations and fix or note them
- [ ] 9.2 Run `npm run build`, `npm run lint` and `npm test` in `frontend`, and the .NET test suite; verify all pass

## Workflow follow-up

- Separate change: Loxone worker emits `climate.heating` per room.
- Separate change: scenes and global actions for home.
- Archive this change after the owner confirms the result in the running app.
