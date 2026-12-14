# Design

## Context

- The E3/DC integration is live and reports solar production, house consumption, grid power, battery power,
  battery level, autarky and self-consumption on one device of class `energy_system`, typed with the
  `energy.*` capability types. The sign of grid power and battery power is whatever the `E3dc.Net` snapshot
  delivers; it is not documented in the repository.
- The Tesla integration is code-complete on the unmerged branch `tesla-integration`. A vehicle reports
  `battery_level`, `range`, `charging`, `charge_power`, `charge_amps` (commandable, 5 to 48), `charge_limit`,
  `plugged_in`, `home`, `locked`, `inside_temp` and more. None of its capabilities has a semantic type, and
  there is no vehicle device class.
- The host already has actors that follow every state change: `ThresholdEvaluatorActor` and
  `SseManagerActor` subscribe to the `device-state-changes` topic of the cluster pub/sub mediator. State
  history is recorded and served per device (`/api/devices/{id}/history/state`).
- The frontend is being rebuilt by `home-room-redesign` (uncommitted on its branch): tokens, the value
  card, the Home screen, live reload over the event stream. The dashboard reuses those.
- The owner's installation: 17 kWp of panels on an inverter that delivers 12 kW; the battery charges on the
  panel side, so while the battery is not full the system can use more than 12 kW. Cars charge on three
  phases; the wallbox accepts 5 A to 16 A.

## Goals / Non-Goals

**Goals:**
- One place that says how much power is spare and what to do with it, the same on every screen.
- No configuration: widgets follow what the system has; the charging rule is fixed.
- No knowledge of E3/DC or Tesla outside their integrations: the host and the frontend find an energy
  system and a vehicle by device class and capability type.

**Non-Goals:**
- Calendar widget and CalDAV (separate change).
- Solar forecast; "until when" is never stated.
- Changing the charging current without a tap.
- Push notifications.
- Choosing, hiding or arranging widgets; settings for the charging rule.
- Sharing spare power between two cars charging at once (see Risks).

## Decisions

### 1. Spare power is computed in the host, by one actor
A new `EnergyAdvisorActor` in `Vidar.Host/Actors` subscribes to `device-state-changes`, keeps the latest
values of the energy system and of every vehicle, and derives the summary. It publishes a change on a new
pub/sub topic that `SseManagerActor` relays as an `energy-summary-changed` event; the frontend reloads the
summary on that event, as it reloads devices today.

Alternative considered: computing in the browser. Rejected because the five-minute hold needs a clock that
survives a page reload, Home and the dashboard would each compute it, and later automation or push would
have nothing to build on.

Alternative considered: a plugin (worker). Rejected because it would need to read the state of devices of
other integrations, which workers do not do; the host is where device state meets.

### 2. The formula
```
carPower   = sum of charge power of vehicles that are at home and charging
house      = consumption - carPower            (never below 0)
spare      = max(0, solar - house)
toBattery  = max(0, battery charge power),  toGrid   = max(0, grid export)
fromGrid   = max(0, grid import),           fromBatt = max(0, battery discharge)
amps       = min(16, floor(spare / 690))    enough when amps >= 5
```
`toBattery` and `toGrid` are reported for the card's segments; they are scaled down proportionally if a car
is charging so that the segments never exceed `spare`. Whether E3/DC consumption contains the wallbox
depends on the wiring; the owner confirmed the E3/DC measures everything, so the car is inside
`consumption` and is subtracted. This is the one assumption to verify live (task 1.2).

The constants (3 phases, 230 V, 5 A, 16 A, five-minute hold, 90% for "battery almost full") live in one
options record with these defaults. They are not exposed in the UI.

### 3. Hold on both edges
"Enough" and each piece of advice turn on after their condition has held for five minutes and "enough"
turns off after five minutes below. The actor stores, per condition, the time it last became true or
false and evaluates on every state change and on a one-minute timer, so that a condition also matures
while no value changes. Advice is withdrawn immediately when its precondition goes away (the car is
plugged in, leaves, reaches its limit), since keeping a stale instruction is worse than flicker there.

### 4. Vehicle types instead of Tesla keys
`DeviceClasses.Vehicle = "vehicle"` and `vehicle.*` capability types in `CapabilityTypes`:
`vehicle.battery_level`, `vehicle.range`, `vehicle.charging`, `vehicle.charge_power`,
`vehicle.charge_current`, `vehicle.charge_limit`, `vehicle.plugged_in`, `vehicle.at_home`,
`vehicle.locked`, `vehicle.inside_temperature`. The Tesla descriptors gain `Type` and the device class;
keys stay as they are. The charging current keeps the car's own range (5 to 48); the advice caps at 16 A
by the fixed rule.

This also gives `home-room-redesign` the type it lacked for a "car charging" icon on a room tile, but
using it there is not part of this change.

### 5. The button is an ordinary device command
"Set 8 A" sends the existing device command for the capability typed `vehicle.charge_current`; "Start"
sends the current and then `vehicle.charging = true`; "Stop" sends `vehicle.charging = false`. The notice
uses the pending store of `home-room-redesign` to show the request as on its way until the car reports it.
No new command path, no host-side actuation.

### 6. Today's curve from recorded history
`GET /api/energy/today` reads the day's recorded values of the energy system's solar and consumption
capabilities from the history repository and returns fifteen-minute averages and the produced energy
(sum of average power times interval length). An interval without values is `null`. The frontend draws
it as inline SVG; no chart library.

`history-recording-policy` (proposed, not applied) may thin out what is recorded. The curve tolerates
that: it averages whatever exists per interval. If that change stops recording these values altogether,
the two capabilities must stay recorded; noted there as a constraint, not solved here.

### 7. Frontend structure
- `pages/DashboardPage.tsx`, route `/dashboard`, navigation entry under Home.
- `dashboard/EnergyWidget.tsx`, `SparePowerCard.tsx`, `CarCard.tsx`, `MainSource.tsx`,
  `components/ChargingNotices.tsx` (used by the dashboard and by `HomePage`).
- `data/useEnergySummary.ts`: loads the summary, reloads on `energy-summary-changed`.
- Car cards read the vehicle from the device list by type, with a small `dashboard/vehicleModel.ts`
  (pure, unit-tested) in the manner of `controls/deviceModel.ts`.
- Styles in `theme/dashboard.css`, tokens only. One new token, `--good` (`#9CCB8F`), for the green glow;
  it is used for nothing else.

### 8. Reference mockup
The agreed look is the mockup at
`%TEMP%\claude\s\779935158567\scratchpad\dashboard-mock\index.html` (screenshots were reviewed in the
conversation). It is a scratch file; the specs carry what was agreed, the mockup is not a source of truth.
The calendar widget in it belongs to the later CalDAV change.

## Risks / Trade-offs

- **Sign conventions of the E3/DC values are assumed** → verified against the live system before the
  formula is written; documented in `E3dcCapabilities.cs`; unit tests use the verified signs.
- **Tesla values are slow and absent while the car sleeps** → advice needs known values; a sleeping car at
  home with a stale "not plugged in" may get a "plug in" notice that is already outdated. Accepted; the
  notice goes away when the car next reports. The host does not wake cars for this.
- **Two cars charging at once** → advice is computed per car against the whole spare power, so both would
  be told to take all of it. Mitigation in this change: when more than one car is charging at home, advice
  to raise is suppressed and advice to reduce or stop is given for the car charging at the higher current
  only. Proper sharing is a later change.
- **The Tesla branch is unmerged and not live-tested** → this change cannot be finished before it is;
  tasks are ordered so the host logic and the energy widgets can be built and verified against the E3/DC
  alone.
- **`home-room-redesign` is uncommitted** → the dashboard is built on top of that branch; if its card or
  token names change before it lands, the dashboard follows.
- **Five minutes is a guess** → it is one constant; changing it is a one-line change, making it a setting
  is deliberately left out.
