# Device Health UI

## Purpose

Makes broken devices unmistakable in the frontend: stale values must never look live, and an unhealthy device must be noticeable from anywhere in the app.

## Requirements

### Requirement: Unhealthy devices show de-emphasized stale values with a badge

When a device's effective health is `unreachable`, its device card and detail page SHALL render the last-known values visually de-emphasized (dimmed/greyed) — never in the normal live style — together with a clearly visible unreachable marker. The detail page SHALL additionally show a relative last-updated time and the health reason. An unreachable device's card SHALL NOT be operable. Healthy devices SHALL render in the normal live style.

#### Scenario: Broken device on the detail page

- **WHEN** a user opens the detail page of a device whose integration has been failing for days
- **THEN** the values are dimmed, an error badge is shown, and "last updated 6 days ago" with the failure reason is visible without further interaction

#### Scenario: Device card at a glance

- **WHEN** a user views a room containing an unreachable device's card
- **THEN** the card is visually distinct from healthy cards at a glance: dimmed, marked "Unreachable" in the problem colour, the same size as the others, and not operable

#### Scenario: Reason is one step away

- **WHEN** the user opens the device page from an unreachable device's card
- **THEN** the last-updated time and the failure reason are shown there

#### Scenario: Room tile on home

- **WHEN** a room contains an unreachable device
- **THEN** the room's tile on home shows a problem icon

#### Scenario: Recovery restores normal rendering

- **WHEN** a displayed device's health returns to `online`
- **THEN** the marker and dimming disappear and values render in the normal live style, updating in real time without a page reload

### Requirement: Applications page shows real integration health

The Applications page SHALL display each integration's semantic status (`starting`, `running`, `degraded`, `error`, `stopped`, or unreachable) and its reason. An integration whose connection is failing SHALL NOT be displayed as running.

#### Scenario: Failing integration visible

- **WHEN** an integration's transport has been failing (e.g. no data received for 6 days)
- **THEN** the Applications page shows it in an error state with the reason, not as "running"

### Requirement: Global unreachable-devices indicator

The app SHALL display a globally visible indicator whenever one or more devices are unreachable, showing the count (e.g. "2 devices unreachable"). Activating the indicator SHALL lead to a list of exactly those devices. The indicator SHALL be absent when all devices are healthy, and SHALL update in real time as health changes. On a phone, where the navigation is a single menu entry, the indicator SHALL be visible on home without opening the menu.

#### Scenario: Indicator appears on failure

- **WHEN** a device becomes unreachable while the user is anywhere in the app
- **THEN** the global indicator appears (or its count increments) without a page reload

#### Scenario: Navigating to the broken devices

- **WHEN** the user activates the indicator showing "2 devices unreachable"
- **THEN** they see a list containing exactly those two devices with their health reasons

#### Scenario: Indicator on a phone

- **WHEN** two devices are unreachable and the user opens home on a phone
- **THEN** the indicator with the count is visible on home and leads to the list of those two devices
