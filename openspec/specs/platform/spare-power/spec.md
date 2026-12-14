# platform/spare-power Specification

## Purpose

How the host derives spare power, the main source of the house's power and charging advice from an energy
system and the vehicles, and how it makes them available, so that every screen shows the same figures.

## Requirements

### Requirement: Spare power is what the roof produces and the house does not consume
The host SHALL derive spare power as solar production minus house consumption, where house consumption
excludes the power drawn by vehicles charging at home. Power flowing into the battery SHALL NOT reduce
spare power. Spare power SHALL never be reported below zero.

#### Scenario: Battery charging counts as spare
- **WHEN** solar production is 5,800 W, the house consumes 1,200 W, 4,300 W flow into the battery and 300 W
  are fed into the grid
- **THEN** spare power is 4,600 W, of which 4,300 W are reported as going into the battery and 300 W as
  going to the grid

#### Scenario: A charging car does not hide the power it uses
- **WHEN** solar production is 9,000 W, consumption including a car charging at home at 5,520 W is 6,720 W
- **THEN** spare power is 7,800 W

#### Scenario: The house buys power
- **WHEN** solar production is 400 W, the house consumes 2,800 W, 1,800 W come from the grid and 600 W from
  the battery
- **THEN** spare power is 0 W and the summary reports 1,800 W from the grid and 600 W from the battery

#### Scenario: No energy system
- **WHEN** no reachable device of the energy-system class exists
- **THEN** the summary states that energy data is unavailable and contains no spare power and no notices

### Requirement: Spare power is expressed as a charging current
The host SHALL express spare power as the whole number of amperes it is enough for, at three phases and
230 V (690 W per ampere), rounded down and capped at 16 A. Below 5 A it SHALL report that the spare power
is not enough to charge.

#### Scenario: Enough for six amperes
- **WHEN** spare power is 4,600 W
- **THEN** the summary reports 6 A and that it is enough to charge

#### Scenario: Just under the minimum
- **WHEN** spare power is 3,400 W
- **THEN** the summary reports that it is not enough to charge

#### Scenario: More than a car can take
- **WHEN** spare power is 13,000 W
- **THEN** the summary reports 16 A

### Requirement: "Enough to charge" holds steady
The host SHALL report that spare power is enough to charge only after it has been at or above 3,450 W
continuously for five minutes, and SHALL stop reporting it only after it has been below 3,450 W
continuously for five minutes.

#### Scenario: A passing cloud
- **WHEN** spare power has been enough for ten minutes and then drops below 3,450 W for two minutes before
  recovering
- **THEN** the summary reports "enough to charge" throughout

#### Scenario: A short sunny spell
- **WHEN** spare power rises above 3,450 W for three minutes and falls again
- **THEN** the summary never reports "enough to charge"

### Requirement: The main source of the house's power is named
The host SHALL name the main source as solar, battery or grid: whichever of solar production used
directly, battery discharge and grid import currently supplies the largest share of the consumption.

#### Scenario: Sunny day
- **WHEN** the house consumes 1,200 W, all of it from the roof
- **THEN** the main source is solar

#### Scenario: Evening on the battery
- **WHEN** the house consumes 900 W, all of it from the battery
- **THEN** the main source is battery

#### Scenario: Mostly bought
- **WHEN** the house consumes 2,800 W, of which 1,800 W from the grid, 600 W from the battery and 400 W
  from the roof
- **THEN** the main source is grid

### Requirement: Charging advice per vehicle
The host SHALL derive at most one piece of advice per vehicle that is at home: plug in, start, raise,
reduce or stop. Advice to plug in, start, raise or reduce SHALL name the current to set. A vehicle that is
not at home, whose values are unknown, or whose charge level has reached its charge limit SHALL receive no
advice.

#### Scenario: Plugged in and idle
- **WHEN** spare power is enough for 7 A and a vehicle is at home, plugged in, not charging and below its
  limit
- **THEN** the advice for that vehicle is "start at 7 A"

#### Scenario: Not enough while charging
- **WHEN** a vehicle charges at home and the spare power is not enough to charge
- **THEN** the advice for that vehicle is "stop"

#### Scenario: Within one ampere
- **WHEN** a vehicle charges at 8 A and the spare power is enough for 8 A
- **THEN** there is no advice for that vehicle

#### Scenario: Car at home, unplugged, sun out
- **WHEN** spare power has been enough for 6 A for five minutes and a vehicle is at home, not plugged in,
  at 41% with a limit of 80%
- **THEN** the advice for that vehicle is "plug in", naming 6 A

#### Scenario: Surplus drops while charging
- **WHEN** a vehicle charges at home at 11 A and for five minutes the spare power has been enough for 8 A
- **THEN** the advice for that vehicle is "reduce to 8 A"

#### Scenario: Surplus grows while charging
- **WHEN** a vehicle charges at home at 6 A and for five minutes the spare power has been enough for 10 A
- **THEN** the advice for that vehicle is "raise to 10 A"

#### Scenario: Already at its limit
- **WHEN** a vehicle is at home, plugged in, at 80% with a limit of 80%
- **THEN** there is no advice for that vehicle

#### Scenario: Away from home
- **WHEN** spare power is enough to charge and a vehicle is not at home
- **THEN** there is no advice for that vehicle

#### Scenario: Battery nearly full
- **WHEN** the advice for a vehicle is "plug in" and the house battery is at 90% or more
- **THEN** the advice is marked as urgent

### Requirement: Advice holds steady
Advice SHALL appear only after its condition has held for five minutes, and SHALL be withdrawn as soon as
its condition no longer holds.

#### Scenario: Not yet
- **WHEN** the condition for "reduce" has held for three minutes
- **THEN** there is no advice yet

#### Scenario: Plugged in
- **WHEN** the advice for a vehicle is "plug in" and the vehicle reports that it is plugged in
- **THEN** that advice is withdrawn at once

### Requirement: The host never changes a vehicle's charging on its own
The host SHALL only advise. It SHALL NOT send a command to a vehicle as a result of this derivation.

#### Scenario: Advice without action
- **WHEN** the advice for a vehicle is "reduce to 8 A" and nobody acts on it
- **THEN** the vehicle's charging current is unchanged

### Requirement: The energy summary is available and live
The host SHALL provide the energy summary (the flows of the energy system, spare power with its shares,
the current it is enough for, whether it is enough to charge, the main source and the advice) on request,
and SHALL notify connected clients when it changes.

#### Scenario: Reading the summary
- **WHEN** a client requests the energy summary
- **THEN** it receives the current values in one response

#### Scenario: Advice appears
- **WHEN** new advice for a vehicle appears
- **THEN** connected clients are notified without polling

### Requirement: Today's production and consumption are available as a curve
The host SHALL provide, for the current local day, solar production and house consumption as averages over
fixed intervals of at most fifteen minutes, and the energy produced so far today.

#### Scenario: Afternoon
- **WHEN** a client requests today's curve at 14:00
- **THEN** it receives intervals from midnight to 14:00 and the kilowatt hours produced since midnight

#### Scenario: Gaps in the record
- **WHEN** no values were recorded for an interval
- **THEN** that interval is reported as having no value, not as zero
