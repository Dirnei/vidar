# frontend/device-cards Specification

## Purpose

Defines how the frontend decides what to draw for a device: a card delivered by the device's integration, a built-in card matching what the device is, or generic controls generated from its capabilities.

## Requirements

### Requirement: Card selection follows a fixed order

For each device the device page SHALL use the first that applies: a card declared by the device's integration that matches the device; otherwise a built-in card matching the device's class and capability types; otherwise the generic capability controls. The frontend SHALL NOT choose a card by integration name or by capability key.

#### Scenario: Integration delivers a card

- **WHEN** a device's integration declares a card matching the device
- **THEN** that card is shown

#### Scenario: No plugin card, known meaning

- **WHEN** a device has no plugin card and has the capability types of a vacuum
- **THEN** the built-in vacuum card is shown

#### Scenario: Nothing matches

- **WHEN** a device has no plugin card and no built-in card matches
- **THEN** the generic capability controls are shown

### Requirement: Built-in cards bind to capability types

The built-in light, cover, climate, vacuum and media-player cards SHALL find the capabilities they present by semantic type, SHALL work for a device of any integration that declares the required types, and SHALL omit controls for optional types the device does not declare.

#### Scenario: Thermostat from another integration

- **WHEN** a device of any integration declares a current temperature and a commandable target temperature under keys of its own choosing
- **THEN** the climate card shows both and commands the target temperature under the device's key

#### Scenario: Media player without mute

- **WHEN** a device declares playback and volume types but no mute type
- **THEN** the media-player card shows playback and volume controls and no mute control

### Requirement: Capabilities not covered by a card stay visible

When a built-in card is shown, every capability the card does not present SHALL still be shown with the generic capability controls beneath it. A plugin card declares whether it presents all of the device's capabilities or which ones; the rest SHALL be shown generically.

#### Scenario: Vacuum with an extra sensor

- **WHEN** a vacuum device also declares a temperature capability the vacuum card does not present
- **THEN** the vacuum card is shown and the temperature appears beneath it as a generic value

### Requirement: Plugin cards are loaded on demand

The frontend SHALL load a plugin card's module only when a device that uses it is displayed, and SHALL show a loading placeholder until it is ready.

#### Scenario: Page without such devices

- **WHEN** the user views pages that show no device of an integration with a card
- **THEN** that integration's card module is not requested

### Requirement: Plugin cards receive a defined contract

A plugin card SHALL receive the device with its descriptors, the device's live state, a function to send a command to a capability, and a toolkit with the host's shared controls, theme values and the address of the device's snapshot. The card SHALL be updated whenever the device's state changes and SHALL be asked to clean up when it is removed.

#### Scenario: State change

- **WHEN** the device's state changes while its plugin card is shown
- **THEN** the card receives the new state without being reloaded

#### Scenario: Command from a card

- **WHEN** the user operates a control inside a plugin card
- **THEN** the command is sent through the platform to the device's capability and is validated like any other command

### Requirement: A failing plugin card falls back to generic controls

When a plugin card cannot be loaded, does not provide the expected entry point, or fails while drawing or updating, the frontend SHALL show the generic capability controls for the device together with a notice that the integration's card is unavailable. The failure SHALL NOT affect the rest of the page.

#### Scenario: Module not available

- **WHEN** the card module cannot be fetched because the integration has never been reachable
- **THEN** the device page shows the generic controls and the notice

#### Scenario: Card throws

- **WHEN** a plugin card throws while handling a state update
- **THEN** the card is removed, the generic controls and the notice are shown, and other parts of the page keep working

### Requirement: Device rows choose inline controls by type

Device rows in room and device lists SHALL choose their inline control and value summary from the device's capability types and class. The frontend SHALL NOT choose them by capability key.

#### Scenario: Switch under another key

- **WHEN** a device declares a commandable capability of type `switch` under the key `power`
- **THEN** its row shows a toggle that commands the `power` key

#### Scenario: Composite light

- **WHEN** a device declares a composite capability of type `light`
- **THEN** its row shows a toggle that commands the light's `on` field
