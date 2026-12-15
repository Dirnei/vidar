# Spec Delta

## MODIFIED Requirements

### Requirement: The energy widget shows the flows and today's curve
With an energy system present, the dashboard SHALL show current solar power as the leading figure; house
consumption, battery level with battery power, and grid power with its direction; the energy produced
today; and today's curve of solar production against consumption up to the present.

#### Scenario: Feeding in
- **WHEN** power is fed into the grid
- **THEN** the grid value is labelled "Export"

#### Scenario: Buying
- **WHEN** power is drawn from the grid
- **THEN** the grid value is labelled "Import" and shown in the problem colour

#### Scenario: Neither
- **WHEN** no power worth naming flows to or from the grid
- **THEN** the grid value is labelled "Grid" and shown in the neutral tone

#### Scenario: Energy system unreachable
- **WHEN** the energy system is unreachable
- **THEN** the widget says so and shows no figures as if they were current

### Requirement: The dashboard follows live values
The dashboard SHALL update its figures, the power card, the main source and the car cards as values
change, without a reload.

#### Scenario: A cloud passes
- **WHEN** solar production changes
- **THEN** the energy widget and the power card show the new values within a few seconds

### Requirement: The dashboard works on a phone
On a narrow screen the widgets SHALL stack in one column in the order notices, energy, power card, cars,
and the page SHALL NOT scroll sideways.

#### Scenario: Phone width
- **WHEN** the dashboard is opened at 390 px width
- **THEN** every widget is fully visible by scrolling down only

## ADDED Requirements

### Requirement: The power card shows every flow as a segment
With an energy system present, the dashboard SHALL show a power card whose fill runs through the whole
card in up to three segments, always in this order: the battery (light blue, charging or discharging),
the roof power used in the house (green), and the grid (import in the problem colour, export in diagonal
orange stripes). A flow too small to name SHALL have no segment. The card SHALL have the same size in
every state.

#### Scenario: Sunny noon
- **WHEN** the roof makes 6.0 kW, the house uses 1.4 kW, 2.0 kW go into the battery and 2.6 kW to the grid
- **THEN** the fill is a blue segment, a green segment and a striped orange segment, in that order, in the
  proportions 2.0 : 1.4 : 2.6

#### Scenario: Cloudy afternoon
- **WHEN** the house uses 1.5 kW, 1.1 kW of it from the roof and 0.4 kW from the grid
- **THEN** the fill is a green segment followed by a segment in the problem colour

#### Scenario: Evening on the battery
- **WHEN** the house uses 0.9 kW, all from the battery
- **THEN** the fill is one blue segment

#### Scenario: Surplus and shortfall at once
- **WHEN** the panels make 17 kW, 5 kW go into the battery, the house uses 20 kW and 8 kW come from the grid
- **THEN** the fill is blue, green and the problem colour in the proportions 5 : 12 : 8

### Requirement: The power card's scale is the inverter limit
The full width of the power card SHALL stand for the inverter limit the energy summary names. While the
flows shown add up to more than that, the full width SHALL stand for their sum instead, so that the card
is completely filled and the segments keep their proportions.

#### Scenario: Below the limit
- **WHEN** the flows add up to 6.0 kW and the inverter limit is 12 kW
- **THEN** half of the card is filled

#### Scenario: Above the limit
- **WHEN** the flows add up to 23 kW and the inverter limit is 12 kW
- **THEN** the whole card is filled

#### Scenario: Another limit
- **WHEN** the inverter limit is 10 kW and the flows add up to 5.0 kW
- **THEN** half of the card is filled

### Requirement: The power card's title names the state
The power card's title SHALL be "Importing" in the problem colour while power is bought; otherwise
"On battery" while the battery discharges; otherwise "Power to spare" while spare power exists; otherwise
"Running on solar".

#### Scenario: Sunny noon
- **WHEN** nothing is bought, the battery charges and spare power exists
- **THEN** the card reads "Power to spare"

#### Scenario: Importing although the roof delivers
- **WHEN** 12 kW come from the roof and 11 kW from the grid
- **THEN** the card reads "Importing" in the problem colour

#### Scenario: Evening
- **WHEN** nothing is bought and the battery discharges
- **THEN** the card reads "On battery" in the neutral tone

#### Scenario: The roof just covers the house
- **WHEN** nothing is bought, the battery does not discharge and nothing is spare
- **THEN** the card reads "Running on solar"

### Requirement: The power card shows a key and one figure, and no explanations
Besides its title the power card SHALL show a key that names each segment shown, in their order, by a
swatch and one of "to battery", "from battery", "roof", "import", "export", without values; and one
figure, the house's whole consumption in kilowatts, cars included. It SHALL show nothing else in words.

#### Scenario: Sunny noon
- **WHEN** the house uses 1.4 kW, the battery charges and power is exported
- **THEN** the key reads "to battery", "roof", "export" and the figure is "1.4 kW"

#### Scenario: A car charges
- **WHEN** the house uses 1.2 kW and a car charges at 5.5 kW
- **THEN** the figure is "6.7 kW"

#### Scenario: No explanations
- **WHEN** the power card is shown in any state
- **THEN** it has no subtitle, no values in the key, no ampere scale and no line under the figure

### Requirement: The battery tile shows level and direction by colour
The battery tile's fill SHALL be as wide as the battery level and SHALL take one flat colour that follows
the level from red when empty through amber to green when full. The battery power next to the level SHALL
be green while the battery charges and in the problem colour while it discharges. The tile SHALL have the
same size in every state.

#### Scenario: Battery level colours
- **WHEN** the battery is at 95%, at 38% and at 4%
- **THEN** its fill is green, amber and red respectively, each as wide as the level

#### Scenario: Battery charging and discharging
- **WHEN** the battery charges at 2.0 kW, and later discharges at 0.9 kW
- **THEN** the tile shows "+2.0 kW" in green, and later "−0.9 kW" in the problem colour

### Requirement: The power card glows green while there is enough to charge
The power card SHALL have a green outline and glow exactly while the host reports that spare power is
enough to charge.

#### Scenario: Enough
- **WHEN** the host reports that spare power is enough to charge
- **THEN** the card glows green

#### Scenario: Short dip
- **WHEN** spare power dips below the minimum for two minutes while the host still reports enough
- **THEN** the card keeps its glow

### Requirement: The power card glows orange above the inverter limit
The power card SHALL have an orange outline and glow exactly while the house's consumption is above the
inverter limit. The orange glow SHALL take precedence over the green one.

#### Scenario: Two cars charging
- **WHEN** the house uses 23 kW and the inverter limit is 12 kW
- **THEN** the card glows orange

#### Scenario: Much sun, little use
- **WHEN** the panels make 17 kW, 5 kW of it going into the battery, and the house uses 3 kW
- **THEN** the card does not glow orange

### Requirement: The power card does not look current while the energy system is unreachable
While the energy system is unreachable, the power card SHALL be marked the way the energy widget is and
SHALL NOT glow.

#### Scenario: Unreachable
- **WHEN** the energy system is unreachable
- **THEN** the card shows the last known values dimmed, and neither glow

## REMOVED Requirements

### Requirement: The spare power card shows how much is spare and where it goes
**Reason**: Replaced by the power card, which shows every flow instead of the spare power on a scale of
charging current.
**Migration**: The spare power in kW, "enough for N A" and the 5/10/16 A marks are no longer on the
dashboard. The charging notices say which car to plug in and which current to set; the energy summary
still carries the spare power and current.

### Requirement: The spare power card glows green while there is enough to charge
**Reason**: Renamed with the card; the "enough for" line it coloured is gone.
**Migration**: See "The power card glows green while there is enough to charge".

### Requirement: The spare power card shows when the house buys power or runs on the battery
**Reason**: Covered by the power card's segments and titles.
**Migration**: See "The power card shows every flow as a segment" and "The power card names the state in
a few words".
