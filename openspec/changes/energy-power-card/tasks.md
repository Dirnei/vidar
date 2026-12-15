# Tasks

Before starting: open the mockup named in design.md and use the frontend-design skill for the
frontend groups. A card never changes size with its state.

## 1. Inverter limit in the summary

- [x] 1.1 Declare the device setting `inverterLimitKw` (number, default 12) in the E3DC manifest; verify with a worker test on the manifest and `dotnet test tests/Vidar.Communication.E3dc.Tests -p:NuGetAudit=false`
- [x] 1.2 Add `InverterLimitW` to the host's energy summary, read from the energy system device's settings with 12000 as the default for a missing, non-numeric or non-positive value, and make a changed setting show without a restart; verify with host tests for not set, set to 10, "abc" and 0, and for a change while the advisor runs
- [x] 1.3 Add `inverterLimitW` to the frontend's `EnergySummary` type; verify with `npm run build` in `frontend/`

## 2. Power card model

- [x] 2.1 Replace `sparePower.ts` by `powerCard.ts`: segments (battery, roof, grid) from the raw flows as in design D1, the scale of D2, title, key labels, figure and icon of D3, both glows of D4 and the screen-reader sentence; confirm nothing else imports the removed ampere constants; verify with unit tests for each scenario of the power card requirements on segments, scale, title, key and figure, including the 17 kW case, a negligible flow, and a limit of 10 kW, and `npm test` in `frontend/`
- [x] 2.2 Add the battery level colour function (red at 0 %, amber at 45 %, green at 100 %); verify with unit tests at 0, 4, 38, 45, 62, 95 and 100 %, and for a level outside 0 to 100

## 3. Colours

- [x] 3.1 Add `--battery-flow` and `--export` to `global.css`, move `--good` there and correct its comment; extend the contrast table in `frontend/README.md` for the title and key text on each fill; verify that every pair in the table meets 4.5:1 or is noted as not carrying text

## 4. Power card

- [x] 4.1 Replace `SparePowerCard.tsx` by `PowerCard.tsx` and the `spare-*` styles by `power-*`: segments behind the content, striped export, figure on its own ground, no scale strip, green and orange glow, unreachable state; use it on the dashboard page; verify with `npm run build` and `npm run lint`
- [x] 4.2 Check the card in the browser against the mockup in each of its seven states (by feeding the summary values of the mockup's cards) at desktop width and at 390 px: same height in every state, no text running under the figure, the two blues told apart next to a charging car card; verify with a screenshot of each state compared with the mockup

## 5. Energy widget tiles

- [x] 5.1 Name the grid tile "Export" / "Import" / "Grid" by direction, colour the battery tile's fill by level, and colour the battery power green while charging and in the problem colour while discharging; verify with the build, and in the browser against the mockup's four tile rows that no tile changes size

## 6. Integration

- [ ] 6.1 Deploy the full stack and check the dashboard against the live energy system: the card's segments add up to what the energy widget shows, the figure equals the consumption, and changing the inverter limit on the E3DC's device page rescales the card; verify by reading the values side by side on the running dashboard

## Workflow follow-up

- Build in the change's worktree; fast-forward master when finished and test on the full stack.
- Hold the commit until the owner confirms it works; then commit and archive this change.
