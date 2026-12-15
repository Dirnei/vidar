# Design

## Context

See proposal.md for the motivation. The look is fixed by the mockup the owner approved on
2026-12-15 (Claude artifact "Energy composition bar mockup", `project/Main.dc.html`: seven states of
the card and four rows of tiles). Read it before building; this file records the rules behind it.

What is there today (read in the code on 2026-12-15):

- `SparePowerCard.tsx` draws absolutely positioned segments behind the card's content, with the
  figure on a patch of the card's own ground and a strip of ampere marks at the bottom.
  `sparePower.ts` (`describeSpare`) turns an `EnergySummary` into title, figure, line and
  segments; `sparePower.test.ts` covers it.
- The summary (`GET /api/energy/summary`, pushed over the event stream) already carries every
  figure the new card needs: `solarW`, `consumptionW` (everything behind the meter, cars included),
  `houseW` (consumption without charging cars), `batteryW` (above zero while charging), `gridW`
  (above zero while buying), `spareW`, `enough`. `toBatteryW` and `toGridW` are shares of the spare
  power, shrunk when a car takes part of it, so they are not the real flows.
- `EnergyWidget.tsx` has three tiles; the battery tile already has a fill as wide as the level, in
  one neutral tone. The grid tile reads "Bought" / "Feeding in" / "Grid".
- `dashboard.css` owns `--good` (#9CCB8F) with the comment that nothing else is green. The theme's
  blue is `--pending` (#7FB2E5).
- A plugin declares per-device settings in its manifest (`PluginManifest.DeviceSettings`); the
  devices API accepts those keys and stores them in `DeviceConfiguration.Settings`. The E3DC
  manifest declares none. `EnergyAdvisorActor` already reads the energy system's device.

## Goals / Non-Goals

**Goals:**

- One model function from summary to what the card draws, pure and tested, as today.
- The card is the same size in every state and reuses the existing card mechanics (segments behind
  the content, figure on its own ground).
- No number of the installation in the frontend.

**Non-Goals:**

- Changing how spare power, "enough" or advice are computed.
- A fixed scale up to the connection limit, or marks on the scale.
- Animating the segments.

## Decisions

### D1: The segments are computed in the frontend from the raw flows

```
battery  = |batteryW|                (to battery when > 0, from battery when < 0)
import   = max(0,  gridW)
export   = max(0, -gridW)
roof     = max(0, consumptionW - import - max(0, -batteryW))
```

Order battery, roof, grid. A flow that `negligible()` calls too small gets no segment. `roof` is
derived from the consumption side, so it is the roof power that reaches the house, capped by what
the house uses; it never exceeds the inverter's output.

Alternative considered: computing the segments in the host and adding them to the summary.
Rejected: the summary already has what is needed, and the rule is presentation.

Accepted inaccuracy: when the battery is charged from the grid (no sun), "to battery" and "import"
both show the same power, so the bar is longer than what flows. The E3DC does this only on request.

### D2: Scale

`scaleW = max(inverterLimitW, battery + roof + import + export)`; each segment's width is its
share of `scaleW`. Above the limit the card is full and only the proportions are true; the orange
glow (D4) is the sign of that.

### D3: Title, key, figure

Title by the first that applies: importing ("Importing", problem colour, pole icon) → battery
discharging ("On battery", battery icon) → `spareW` not negligible ("Power to spare", sun icon) →
"Running on solar" (sun icon). Key labels as in the spec. Figure: `kw(consumptionW)`. The
`aria-label` of the card says the whole state in one sentence, including the values the key no
longer shows.

### D4: Glows

Green: `summary.enough`, unchanged. Orange: `consumptionW > inverterLimitW`. Orange wins. Both off
while unreachable. Consumption, not the bar's total, decides: 17 kW from the panels with little
use is not a shortage.

### D5: The inverter limit is a device setting, delivered in the summary

- The E3DC manifest declares one device setting `inverterLimitKw` ("Inverter limit (kW)", number,
  default 12).
- The host reads that key from the energy system device's settings when it builds the summary and
  adds `InverterLimitW` (int). Missing, not a number, or not above zero → 12000. The key is a
  platform convention (a constant next to the energy code), so another energy integration can
  declare the same setting.
- The advisor re-reads the device as it does today; a changed setting shows without a restart
  because saving device settings already triggers the device to be re-read (verify in task 1.2; if
  it does not, the advisor reads the device again when the settings change).

Alternative considered: a capability reported by the worker. Rejected: it is a fixed fact of the
installation that the user knows and the device does not need to be asked for.

Alternative considered: a frontend constant. Rejected by the goals.

### D6: Colours

New tokens in `global.css`, beside the state colours:

| Token | Value | Use |
|---|---|---|
| `--good` (moved from dashboard.css) | #9CCB8F | roof segment (50 %), enough glow, charging figure |
| `--battery-flow` | rgb(140, 205, 240) | battery segment (40 %) |
| `--export` | rgb(244, 176, 96) | export stripes (135°, 3 px at 60 % / 5 px at 16 %), orange glow |

Import uses `--problem` at 42 %, as today. The battery tile's fill colour is interpolated from the
level between `--problem`-like red (0 %), amber (45 %) and green (100 %), as in the mockup, at
about 42 % opacity; the interpolation is one small function with a test.

The contrast table in `frontend/README.md` is extended for text on the new fills. The title and
key sit on the fills; the figure keeps its own ground.

### D7: Files

`SparePowerCard.tsx` → `PowerCard.tsx`, `sparePower.ts` → `powerFlows.ts` (and its test; not `powerCard.ts`, which collides with `PowerCard.tsx` on a case-insensitive file system), CSS
classes `spare-*` → `power-*`. `MARKS`, `SCALE_WATTS` and the ampere constants go. The charging
notices do not use them (verify in task 2.1).

## Risks / Trade-offs

- [The spare current is no longer on the dashboard] → Decided by the owner. The notices carry the
  advice; the summary still has the figures if they are wanted back.
- [Green and red in one card ("Importing" with a wide green segment)] → Intended: import is what to
  avoid, however much the roof delivers.
- [Width jumps in meaning at the limit] → The orange glow marks it; see D2.
- [Two blues] → `--battery-flow` is lighter and more cyan than `--pending`; they meet only when a
  car charges (pending stretch on the car card) while the battery moves. Checked side by side in
  task 4.2.
- [Orange has two uses on this card (export stripes, shortage glow)] → They cannot occur together:
  export means surplus, the glow means shortage. Accepted by the owner.
- [The setting is saved as text] → Parsed leniently, default on anything unusable (spec scenario).

## As built

Checked in a browser on 2026-12-15 against the mockup, in ten states (the mockup's seven, "Running
on solar", battery full with export, unreachable) at 1400 px and at 390 px: the card is 96 px high
in every state, no text runs under the figure, every tile is 76 px high, nothing scrolls sideways.
On a phone a key of three names takes two lines inside the same card.

Where the build differs from the mockup, each for contrast (table in `frontend/README.md`):

- **Fills are lighter:** roof 36 % (mockup 50 %), battery 34 % (40 %), export stripes 40 % and
  14 % (60 % and 16 %). At the mockup's strengths the key over a fill was between 3.1:1 and 4.3:1.
  The battery tile's fill is at 30 % (42 %).
- **The title of an importing card has a patch of the card's ground under it.** The problem colour
  does not reach 3:1 over any fill.
- **The icon of an importing card is in the text tone,** not the problem colour: on an import
  segment it would not be visible. The title carries the colour.
- **The battery tile's charging or discharging figure has a patch of the tile's ground under it,**
  for the same reason.

Other notes:

- The model file is `powerFlows.ts`; `powerCard.ts` would collide with `PowerCard.tsx` on Windows.
- `InverterLimitW` is an init-only member of the summary record with the default, so existing
  constructions of the record are unchanged. The advisor reads the device list on every tick, so
  a changed setting shows with the next tick (covered by a test).
- The setting's key and default live in `Vidar.Core.Model.EnergySystemSettings`.
- `npm run lint` reports errors in files this change does not touch; the changed files are clean.
