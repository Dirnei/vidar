# Proposal

## Why

The spare power card answers one question, "how much could a car charge with", on a scale of
0 to 16 A. It does not show what the house is doing as a whole: how much it uses, and how much of
that is our own power. It also cannot show a situation with a surplus and a shortfall at the same
time (17 kW from the panels, the inverter at its 12 kW limit, 5 kW into the battery and import on
top). And it explains more than a dashboard should: a subtitle, values in the key, a line under
the figure.

The design was worked out with the owner in a mockup on 2026-12-15 ("Energy composition bar
mockup"); this change builds it.

## What Changes

- The spare power card becomes the **power card**: its fill shows every flow that is running, in
  one fixed order and one colour each.
  - battery (charging or discharging): light blue
  - roof power used in the house: green
  - grid: import in the problem colour, export in diagonal orange stripes
- The fill runs through the whole card, as it does today. Its scale is the inverter's limit
  (12 kW by default) and grows only when more than that is flowing, so the card is then full.
- The figure on the right is the house's whole consumption, cars included, with nothing under it.
- Less text: a short title ("Power to spare", "On battery", "Importing", "Running on solar") and a
  key with swatches and names only. No subtitle, no values in the key, no ampere scale.
- The card glows green while there is enough to charge (as today) and **orange while the house
  uses more than the inverter can deliver**.
- The inverter's limit is a setting of the energy system device and part of the energy summary.
- In the energy widget, the grid tile is named **Export** or **Import** by direction; the battery
  tile's fill takes one colour that follows the level from red (empty) through amber to green
  (full); the small battery power next to the level is green while charging and in the problem
  colour while discharging.
- The visual language gets colours for energy flows. Green no longer means only "enough to
  charge".
- **Removed from the card:** the spare power in kW, "enough for N A", and the 5/10/16 A marks. The
  charging notices still say which car to plug in or which current to set.

Not part of this change: reading the inverter limit or the panel peak from the E3DC itself, a
warning near the connection limit (50 A), and any change to how spare power or advice is computed.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `frontend/energy-dashboard`: the spare power card's requirements are replaced by the power
  card's; the energy widget's grid and battery tiles change; the phone order names the new card.
- `frontend/visual-language`: a requirement for the colours of energy flows is added.
- `platform/spare-power`: the energy summary carries the inverter limit.

## Impact

- `frontend/src/dashboard`: `SparePowerCard.tsx` and `sparePower.ts` (replaced by the power card
  and its model, with tests), `EnergyWidget.tsx`, `frontend/src/types/index.ts`.
- `frontend/src/theme/dashboard.css`, `frontend/src/theme/global.css` (new colour tokens),
  `frontend/README.md` (contrast table).
- `src/Vidar.Host/Energy`: the summary gains the inverter limit, read from the energy system
  device's settings.
- `src/Vidar.Communication.E3dc`: one per-device setting in the manifest.
- No change to the wire contract, to stored data, or to spare power and advice.
