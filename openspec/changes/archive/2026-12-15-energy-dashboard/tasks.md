# Tasks

## 1. Prerequisites and facts

- [ ] 1.1 Confirm `home-room-redesign` and `tesla-integration` are on master; rebase this work onto them
- [ ] 1.2 Read the live E3/DC values while the battery charges, while it discharges, while feeding in and while buying, and record the sign of `gridPower` and `batteryPower` and whether `consumption` includes a charging car; document it in `E3dcCapabilities.cs`
- [ ] 1.3 Confirm with a live Tesla which reported values are present while the car sleeps (plugged in, at home, charge level)

## 2. Vehicle capability types

- [x] 2.1 Add `DeviceClasses.Vehicle` and the `vehicle.*` constants to `Vidar.Core`
- [ ] 2.2 Give the Tesla capability descriptors their `Type` and the device class; update the Tesla tests
- [x] 2.3 Map the vehicle class and types to icons in `frontend/src/components/iconMap.ts`

## 3. Spare power in the host

- [x] 3.1 Write the pure calculation (flows in, summary out: spare, shares, amps, main source) with unit tests for every scenario in `platform/spare-power`
- [x] 3.2 Write the hold logic (five minutes on, five minutes off, immediate withdrawal) with unit tests driven by a fake clock
- [x] 3.3 Write the advice rules per vehicle, including the urgent mark and the two-cars rule from the design, with unit tests
- [x] 3.4 Add `EnergyAdvisorActor`: subscribe to device state changes, find the energy system and vehicles by class and type, evaluate on change and on a one-minute timer, publish a change; test with the Akka TestKit
- [x] 3.5 Relay the change as `energy-summary-changed` through `SseManagerActor`
- [ ] 3.6 Add `GET /api/energy/summary`; verify it against the live E3/DC by comparing with the device's own values
- [x] 3.7 Add `GET /api/energy/today` (fifteen-minute averages, produced energy, `null` for gaps) with tests for gaps and the day boundary in local time

## 4. Dashboard screen

- [x] 4.1 Add the route, the navigation entry under Home and the page shell with date and outdoor temperature; empty state when there is neither an energy system nor a vehicle
- [x] 4.2 Add `useEnergySummary` (load, reload on the event) and the types
- [x] 4.3 Energy widget: leading solar figure, house, battery, grid with direction, produced today, the curve as SVG; unreachable state
- [x] 4.4 Spare power card: scale and marks, segments with key, "enough for" line, the three "nothing spare" states, constant size; unit-test the mapping from summary to segments
- [x] 4.5 Green glow on the spare power card, with the new `--good` token; check its contrast and add it to the table in `frontend/README.md`
- [x] 4.6 Main source icon in the header
- [x] 4.7 Car card and `vehicleModel.ts` with unit tests: fill, charging stretch in the pending colour, status line, at home, locked, unreachable
- [x] 4.8 Phone layout: one column in the specified order; verify at 390 px that the page does not scroll sideways

## 5. Charging notices

- [x] 5.1 `ChargingNotices` component: one notice per advice, wording per kind, warm-white treatment for "plug in", urgent wording
- [x] 5.2 Buttons: set current, start, stop through the existing device command; pending state until the car reports; failure shown on the notice
- [x] 5.3 Show the notices at the top of the dashboard and on Home
- [ ] 5.4 Verify live: a notice appears after the hold, its button changes the current on the car, and the notice disappears when the advice is withdrawn

## 6. Finish

- [ ] 6.1 `npm run build` and `npm test` in `frontend`; `dotnet build` and `dotnet test` for Core, Host and Tesla
- [ ] 6.2 Rebuild the full Docker stack and check the dashboard against the live house on desktop and phone
- [ ] 6.3 Note in `history-recording-policy` that the solar and consumption values must stay recorded for the curve
