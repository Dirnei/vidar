# frontend/home-overview Specification

## Purpose

The home screen answers "how is the house" at a glance: one tile per room with its temperature and what is active there, plus the outdoor temperature. It holds no device-level detail and leads into a room for that.

## Requirements

### Requirement: Home shows one tile per room

The landing page SHALL show exactly one tile for every room and SHALL NOT show individual devices, device controls, sensor lists or descriptive status sentences. Each tile SHALL show the room's name.

#### Scenario: House with seven rooms

- **WHEN** the user opens the landing page of a house with seven rooms and thirty devices
- **THEN** seven tiles are shown and no device name, toggle or slider appears on the page

#### Scenario: Room without devices

- **WHEN** a room has no devices
- **THEN** its tile is still shown, with its name and no temperature or icons

### Requirement: Room tile shows the room temperature

A room tile SHALL show the room's temperature when at least one device in the room reports one. When several devices report a temperature, the tile SHALL show their average. When none does, the tile SHALL show no temperature rather than a placeholder value.

#### Scenario: One temperature sensor

- **WHEN** a room contains one device reporting 21.4 °C
- **THEN** the tile shows 21.4°

#### Scenario: No temperature source

- **WHEN** no device in the room reports a temperature
- **THEN** the tile shows no temperature and keeps its size

### Requirement: Room tile shows activity as icons only

A room tile SHALL show an icon for each kind of activity in the room and nothing for inactivity: a light icon with the count of lights that are on (the count omitted when it is one), one icon per running device kind (media playing, vacuum cleaning, printer printing, vehicle charging), and a problem icon for an open contact or an unreachable device. Icons SHALL carry an accessible text label.

#### Scenario: Two lights on and the TV playing

- **WHEN** a room has two lights on and a TV playing
- **THEN** the tile shows a light icon with "2" and a media icon, and no text describing them

#### Scenario: Quiet room

- **WHEN** nothing in a room is on, running or wrong
- **THEN** the tile shows no icons and has the same size as an active room's tile

#### Scenario: Unreachable device in the room

- **WHEN** a device in the room is unreachable
- **THEN** the tile shows a problem icon in the problem colour

### Requirement: Lit rooms are visually distinct

A room in which at least one light is on SHALL render its tile in the "lit" style, and a room with no light on SHALL render it in the normal style, so that lit rooms can be told from unlit ones without reading.

#### Scenario: Light switched off elsewhere

- **WHEN** the last light of a lit room is switched off from a wall switch
- **THEN** the tile changes to the normal style without a page reload

### Requirement: Room tile shows whether the room is heating

A room tile SHALL show a heating indicator next to the temperature while any device in the room reports that heating is active, and SHALL show none otherwise, including when no device in the room reports a heating state at all.

#### Scenario: Heating active

- **WHEN** a room's climate device reports heating active
- **THEN** a heating icon appears beside the room temperature

#### Scenario: No heating information

- **WHEN** no device in the room reports a heating state
- **THEN** no heating indicator is shown

### Requirement: Home shows the outdoor temperature

The home screen SHALL show the outdoor temperature when a weather device exists, taken from that device, and SHALL omit it when none exists.

#### Scenario: Weather station present

- **WHEN** a weather station reports 3.2 °C
- **THEN** the home header shows 3.2° labelled as outside

#### Scenario: No weather device

- **WHEN** no weather device is configured
- **THEN** the header shows no outdoor temperature

### Requirement: A room tile opens the room

Activating a room tile SHALL open that room's screen. A tile SHALL have no other action.

#### Scenario: Open the living room

- **WHEN** the user taps the living room tile
- **THEN** the living room screen opens and no device state changes

### Requirement: Home updates live

The home screen SHALL reflect changes of device state and device health without a page reload.

#### Scenario: Temperature changes

- **WHEN** a room's sensor reports a new temperature while home is open
- **THEN** the tile shows the new value without user action

### Requirement: Room management is not on the landing page

Creating a room and creating a group SHALL be reachable from home through an explicit entry and SHALL NOT occupy the landing page permanently.

#### Scenario: Adding a room

- **WHEN** the user wants to add a room
- **THEN** they open room management from home and add it there, and the landing page shows no room-name input before that
