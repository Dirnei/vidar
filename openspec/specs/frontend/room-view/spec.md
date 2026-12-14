# frontend/room-view Specification

## Purpose

The room screen is where a room is operated: its readings, one constant control for lights, blinds and volume, and every device of the room as a card.

## Requirements

### Requirement: Room screen shows the room's readings

The room screen SHALL show the room's sensor readings as icon-plus-value items: temperature, heating target while heating is active, humidity, contacts and motion, each only when the room has a source for it. A reading that signals a problem (an open contact) SHALL use the problem colour.

#### Scenario: Room with climate sensor and balcony door

- **WHEN** the user opens a room with a climate sensor at 21.4 °C / 48 % and an open balcony door
- **THEN** the readings show 21.4°, 48 % and "Open" in the problem colour, each with its icon

#### Scenario: Room without sensors

- **WHEN** a room has no sensors
- **THEN** no readings row is shown

### Requirement: Room control with a zone per function

The room screen SHALL show one room control with up to three zones: blinds, lights and volume. A zone SHALL be present only when the room has a device it can control; the remaining zones SHALL fill the control. Each zone SHALL show its icon, its name and its current value.

#### Scenario: Living room with all three

- **WHEN** a room has lights, blinds and a media device
- **THEN** the control shows three zones, lights in the middle and widest

#### Scenario: Bathroom with lights only

- **WHEN** a room has lights but no blinds and no media device
- **THEN** the control shows the lights zone alone

#### Scenario: Room with none

- **WHEN** a room has no lights, blinds or media device
- **THEN** no room control is shown

### Requirement: Lights zone steps scenes and dims

A tap on the lights zone SHALL step to the next light scene when the room has scenes, and SHALL toggle all lights of the room when it has none. Sliding the lights zone SHALL set the brightness of every light in the room that is on. The zone SHALL render in the lit style while any light in the room is on, and SHALL name the active scene or the number of lights on.

#### Scenario: Room with scenes

- **WHEN** the user taps the lights zone in a room whose lighting has the scenes Off, Bright, Evening
- **THEN** the next scene in that order becomes active and the zone names it

#### Scenario: Room without scenes

- **WHEN** the user taps the lights zone in a room with two plain lights that are off
- **THEN** both lights turn on

#### Scenario: Dimming

- **WHEN** the user slides the lights zone to 40 % while two of three lights are on
- **THEN** the two lights that are on are set to 40 % and the third stays off

### Requirement: Blinds zone sets position

Sliding the blinds zone SHALL set the position of all covers in the room. A tap SHALL open them fully when they are closed and close them fully otherwise.

#### Scenario: Tap while partly open

- **WHEN** the user taps the blinds zone while the blinds are 40 % open
- **THEN** the blinds are commanded to close fully

### Requirement: Volume zone controls the room's active media device

Sliding the volume zone SHALL set the volume of the room's media device. When the room has several, it SHALL control the one that is currently playing, and otherwise the first one.

#### Scenario: TV playing, receiver in standby

- **WHEN** the user slides the volume zone in a room where the TV plays and the receiver is in standby
- **THEN** the TV's volume changes and the receiver's does not

### Requirement: Devices of the room are shown as cards

Below the room control, the room screen SHALL show every device and group of the room as a card with its icon, name and current value. A card of a light that is on SHALL use the lit style. Activating the card's name SHALL NOT be required to operate it; opening the device page SHALL remain possible from the card.

#### Scenario: Mixed room

- **WHEN** a room has three lights, blinds, a radiator, a TV and a receiver
- **THEN** seven cards are shown, the lights that are on in the lit style

#### Scenario: Reaching the device page

- **WHEN** the user wants a device's history or settings
- **THEN** they can open the device page from its card

### Requirement: Room control and cards stay in sync

The room control and the device cards SHALL show the same state at all times, whichever of them, or an external source, caused a change.

#### Scenario: Scene changes the cards

- **WHEN** the user steps to a scene that turns one light off
- **THEN** that light's card shows off without a reload

#### Scenario: Card changes the zone

- **WHEN** the user switches a light on from its card while the zone named a scene
- **THEN** the lights zone shows the number of lights on instead of the scene name

### Requirement: Everything in the room can be switched off at once

The room screen SHALL offer one action that switches off every light and every switchable device of the room. It SHALL NOT move covers or change heating targets.

#### Scenario: Leaving the room

- **WHEN** the user activates "All off" in a room with two lights on, the TV playing and the blinds half open
- **THEN** the lights and the TV are switched off and the blinds stay where they are

### Requirement: Room screen returns to home

The room screen SHALL offer a way back to home, and SHALL have its own address so that it can be opened and reloaded directly.

#### Scenario: Reload

- **WHEN** the user reloads the browser on a room screen
- **THEN** the same room is shown
