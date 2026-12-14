# frontend/energy-dashboard Specification

## Purpose

The dashboard screen: what the house produces and consumes, how much power is spare, where the house's
power comes from, and the state of each car, at a glance on desktop and phone.

## Requirements

### Requirement: The dashboard is a screen of its own
The app SHALL offer a Dashboard screen, reachable from the main navigation directly below Home. It SHALL
show the date and, when a weather device provides it, the outdoor temperature.

#### Scenario: Opening the dashboard
- **WHEN** the user selects Dashboard in the navigation
- **THEN** the dashboard opens and Dashboard is marked as the current entry

### Requirement: A widget appears only when there is data for it
The dashboard SHALL need no configuration. Each widget SHALL appear when the system has what it shows and
SHALL be absent otherwise, without leaving a gap or a placeholder.

#### Scenario: No cars
- **WHEN** no device of the vehicle class exists
- **THEN** the dashboard shows no car cards and no charging notices

#### Scenario: Nothing at all
- **WHEN** there is neither an energy system nor a vehicle
- **THEN** the dashboard says that it fills in once an energy system or a car is connected, and names where
  integrations are set up

### Requirement: The energy widget shows the flows and today's curve
With an energy system present, the dashboard SHALL show current solar power as the leading figure; house
consumption, battery level with battery power, and grid power with its direction; the energy produced
today; and today's curve of solar production against consumption up to the present.

#### Scenario: Feeding in
- **WHEN** power is fed into the grid
- **THEN** the grid value is labelled as feeding in

#### Scenario: Buying
- **WHEN** power is drawn from the grid
- **THEN** the grid value is labelled as bought and shown in the problem colour

#### Scenario: Energy system unreachable
- **WHEN** the energy system is unreachable
- **THEN** the widget says so and shows no figures as if they were current

### Requirement: The spare power card shows how much is spare and where it goes
With an energy system present, the dashboard SHALL show a spare power card with the spare power in
kilowatts and the charging current it is enough for. The card SHALL fill along a scale from 0 to 16 A,
with marks at 5 A, 10 A and 16 A, in two segments: the share going into the battery and the share going to
the grid, each named with its value in a key. The card SHALL have the same size in every state.

#### Scenario: Into the battery and the grid
- **WHEN** 4.6 kW are spare, 4.3 kW of them going into the battery and 0.3 kW to the grid
- **THEN** the card shows "4.6 kW", "enough for 6 A", a battery segment and a smaller grid segment that
  together end between the 5 A and 10 A marks

#### Scenario: Battery full
- **WHEN** 7.8 kW are spare and all of it goes to the grid
- **THEN** the card shows one grid segment and "enough for 11 A"

#### Scenario: Not enough
- **WHEN** 2.0 kW are spare
- **THEN** the card shows "2.0 kW" and "not enough to charge"

### Requirement: The spare power card glows green while there is enough to charge
The spare power card SHALL have a green outline and glow, and SHALL show the "enough for" line in green,
exactly while the host reports that spare power is enough to charge.

#### Scenario: Enough
- **WHEN** the host reports that spare power is enough to charge
- **THEN** the card glows green

#### Scenario: Short dip
- **WHEN** spare power dips below the minimum for two minutes while the host still reports enough
- **THEN** the card keeps its glow

### Requirement: The spare power card shows when the house buys power or runs on the battery
While nothing is spare, the card SHALL show where the house's power comes from instead: the power from the
grid as a segment in the problem colour and the power from the battery as a neutral segment, each named in
the key. While power is bought, the card's title, icon and figure SHALL state the bought power in the
problem colour.

#### Scenario: Buying from the grid
- **WHEN** 1.8 kW come from the grid and 0.6 kW from the battery
- **THEN** the card reads "Buying from the grid", shows "1.8 kW" in the problem colour, and has a grid
  segment and a battery segment

#### Scenario: Evening on the battery
- **WHEN** nothing is spare, nothing is bought and 0.9 kW come from the battery
- **THEN** the card reads "Nothing spare", shows a battery segment, and has no problem colour

### Requirement: The main source is shown as an icon
With an energy system present, the dashboard header SHALL show the main source of the house's power as an
icon with its name: solar in the light accent, battery in the neutral tone, grid in the problem colour.

#### Scenario: Running on solar
- **WHEN** the host names solar as the main source
- **THEN** the header shows the sun icon and "Solar"

### Requirement: Each car has a card
The dashboard SHALL show one card per vehicle with its name and charge level in percent, the charge level
as the card's fill, its range, a status line (charging with current and power, plugged in and not
charging, or parked and not plugged in), whether it is at home, and whether it is locked. While a car
charges, the stretch between its charge level and its charge limit SHALL be drawn in the pending colour.
Car cards SHALL all have the same size.

#### Scenario: Charging
- **WHEN** a car at 64% charges at 8 A and 5.5 kW with a limit of 80%
- **THEN** its card is filled to 64%, shows the stretch to 80% in the pending colour, and reads "Charging
  at 8 A, 5.5 kW"

#### Scenario: Away
- **WHEN** a car is not at home
- **THEN** its card says that it is away and shows its last known charge level

#### Scenario: Car unreachable
- **WHEN** a car cannot be reached
- **THEN** its card is marked unreachable in the way device cards are, and its values do not look current

### Requirement: The dashboard follows live values
The dashboard SHALL update its figures, the spare power card, the main source and the car cards as values
change, without a reload.

#### Scenario: A cloud passes
- **WHEN** solar production changes
- **THEN** the energy widget and the spare power card show the new values within a few seconds

### Requirement: The dashboard works on a phone
On a narrow screen the widgets SHALL stack in one column in the order notices, energy, spare power, cars,
and the page SHALL NOT scroll sideways.

#### Scenario: Phone width
- **WHEN** the dashboard is opened at 390 px width
- **THEN** every widget is fully visible by scrolling down only
