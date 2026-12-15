# Spec Delta

## ADDED Requirements

### Requirement: Energy flows have colours of their own
Where the flow of energy is drawn, these colours SHALL apply, each with one meaning: green for the
house's own roof power in use and for "enough to charge", light blue for power into or out of the house
battery, the problem colour for power bought from the grid, and diagonal orange stripes for power fed
into the grid. An orange glow SHALL mark demand above the inverter's limit. The light blue SHALL be
distinguishable from the pending colour.

#### Scenario: Battery flow next to a pending value
- **WHEN** the power card shows a battery segment while a car card shows a pending stretch
- **THEN** the two blues are told apart at a glance

#### Scenario: Export is the only pattern
- **WHEN** power is fed into the grid
- **THEN** its segment is striped, and no other segment of the power card is

#### Scenario: Green outside energy
- **WHEN** a device that is merely on or running is shown
- **THEN** it does not use the green of the energy flows
