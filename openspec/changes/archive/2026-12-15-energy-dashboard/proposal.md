## Why

The house produces more solar power than it uses on most days, and two electric cars could take it, but
nothing in Vidar says when that is the case. The numbers exist (the E3/DC system reports every flow, the
Tesla integration reports and sets the charging current), yet seeing "plug in now" or "turn the current
down" means opening two devices and doing arithmetic. A dashboard that states the spare power, and notices
that say what to do with it, close that gap without any new measuring hardware.

## What Changes

- A new **Dashboard** screen, reached from the navigation directly under Home, in the visual language of
  the home and room screens.
- An **Energy** widget: current solar power, house consumption, battery level and power, grid power,
  today's production, and today's curve of solar against consumption.
- A **Spare power** card: the power produced and not consumed by the house, on a scale of the charging
  current it is enough for (5 A to 16 A). The share going into the battery and the share going to the grid
  are drawn as segments. While the house buys power, the card shows how much comes from the grid and from
  the battery instead. The card glows green while the spare power is enough to charge a car.
- A **main source** indicator: solar, battery or grid, whichever supplies most of the house right now.
- One **car card** per vehicle: charge level as the card fill, range, charging state, whether it is at
  home, plugged in and locked.
- **Charging notices**, shown on the dashboard and on Home: plug a car in, start charging, raise or reduce
  the charging current, or stop. A notice that names a current offers one button that sets it. Vidar never
  changes the current on its own.
- Spare power, the main source and the notices are **computed in the host**, so every screen shows the same
  thing and later work (push messages, automatic adjustment) has one place to build on.
- A **vehicle** device class and semantic capability types for a vehicle's charging values, applied by the
  Tesla integration, so that the dashboard and the host recognise a car by what it is.
- The rule for spare power is fixed, not configurable: the car comes before the battery (battery charging
  counts as spare), three phases at 230 V, 5 A minimum and 16 A maximum, and a condition must hold for five
  minutes before a notice or the green glow appears or disappears.

Not in this change: a calendar widget and the CalDAV integration (a separate change), a solar forecast,
automatic adjustment of the charging current, push notifications, and choosing or arranging widgets.

## Capabilities

### New Capabilities

- `platform/spare-power`: how the host derives spare power, the main source and charging advice from an
  energy system and the vehicles, and how it publishes them.
- `platform/vehicle-capabilities`: the vehicle device class and the semantic types of a vehicle's values.
- `frontend/energy-dashboard`: the dashboard screen and its energy, spare power, main source and car
  widgets.
- `frontend/charging-notices`: what a charging notice says, where it is shown and what its button does.

### Modified Capabilities

None.

## Impact

- **Host** (`src/Vidar.Host`): a new actor that follows device state and derives the energy summary, a
  read endpoint for it and for today's curve, and a live update over the existing event stream.
- **Core** (`src/Vidar.Core`): the vehicle device class and capability types.
- **Tesla integration** (`src/Vidar.Communication.Tesla`, today on the unmerged `tesla-integration`
  branch): capability descriptors gain semantic types and the device class. This change depends on that
  branch being merged first.
- **E3/DC integration**: no code change expected; the sign conventions of its grid and battery power are
  verified and documented.
- **Frontend** (`frontend/src`): a new page, its widgets, a navigation entry, and the notice row on Home.
  It builds on the cards, tokens and Home screen of `home-room-redesign`, which must be merged first.
- No new dependencies, no new containers, no database schema change.
