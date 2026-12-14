# frontend/charging-notices Specification

## Purpose

How the app tells the user what to do with spare solar power: plug a car in, start or stop charging, or
change the charging current, and how the user acts on it with one tap.

## Requirements

### Requirement: Charging advice is shown as a notice
For each piece of charging advice from the host the app SHALL show one notice that names the car and what
to do, and states the spare power in plain words. A notice SHALL disappear by itself when the host
withdraws the advice. Without advice there SHALL be no notice area.

#### Scenario: Plug in
- **WHEN** the advice for the Model 3 is "plug in" with 4.6 kW spare, enough for 6 A
- **THEN** a notice reads "Plug in the Model 3" and says that 4.6 kW are spare, enough to charge at 6 A

#### Scenario: Advice withdrawn
- **WHEN** the car is plugged in and the host withdraws the advice
- **THEN** the notice disappears without a reload

#### Scenario: Two cars
- **WHEN** there is advice for two cars
- **THEN** there are two notices, one per car

### Requirement: A notice that asks for attention stands out
A notice to plug a car in SHALL use the warm-white treatment of something that is on. A notice marked
urgent by the host SHALL additionally say that the house battery is almost full.

#### Scenario: Battery almost full
- **WHEN** the advice to plug in is marked urgent
- **THEN** the notice says that the battery is almost full and that the car should be plugged in now

### Requirement: A notice offers the one action that follows from it
A notice to start charging, or to raise or reduce the current, SHALL offer one button that names the
current and sets it on the car; for "start" it SHALL also start charging. A notice to stop SHALL offer one
button that stops charging. A notice to plug in SHALL offer no button. The app SHALL NOT act without the
button being pressed.

#### Scenario: Reduce with one tap
- **WHEN** the user presses "Set 8 A" on the notice "Reduce the Model Y to 8 A"
- **THEN** the car is asked to charge at 8 A

#### Scenario: Command rejected
- **WHEN** the car rejects the request or cannot be reached
- **THEN** the notice stays and says why the request failed

#### Scenario: Waiting for the car
- **WHEN** the button was pressed and the car has not yet reported the new current
- **THEN** the notice shows that the request is on its way and its button cannot be pressed again

### Requirement: Notices are shown on the dashboard and on Home
Charging notices SHALL be shown at the top of the dashboard and on the Home screen, with the same wording
and the same button in both places.

#### Scenario: Opening Home
- **WHEN** there is advice to plug a car in and the user opens Home
- **THEN** the notice is shown on Home without visiting the dashboard

#### Scenario: Phone
- **WHEN** notices are shown at phone width
- **THEN** each notice takes the full width, and its button remains reachable with a thumb
