# platform/external-room-mapping Specification

## Purpose

Lets any integration that knows which room a device sits in on the external system report that room, and lets the user map external rooms to Vidar rooms once so that newly accepted devices land in the right room automatically.

## Requirements

### Requirement: Integrations label devices with an external room

An integration MAY report, for each discovered device, an external room id, an external room name and a scope identifying the external system instance the room belongs to. The platform SHALL keep these labels when the device is accepted.

#### Scenario: Controller with rooms

- **WHEN** an integration discovers a device that its controller places in the room "Kitchen"
- **THEN** the discovered device carries the room's external id, the name "Kitchen" and the controller's scope

### Requirement: External rooms are listed per integration

The platform SHALL list the distinct external rooms of an integration, gathered from its discovered and accepted devices, each with its scope, external id, name and the Vidar room it is mapped to, if any.

#### Scenario: Rooms from discovered and accepted devices

- **WHEN** one device of an external room is still in the discovered list and another device of the same room is already accepted
- **THEN** the room is listed once

#### Scenario: Integration without rooms

- **WHEN** an integration reports no external rooms
- **THEN** its list of external rooms is empty

### Requirement: External rooms can be mapped to Vidar rooms

A client SHALL be able to map an external room to an existing Vidar room, to a Vidar room created in the same request, and to remove the mapping. When a mapping is set, all accepted devices of that external room SHALL be moved to the mapped Vidar room. Removing a mapping SHALL NOT move any device.

#### Scenario: Mapping set

- **WHEN** a client maps the external room "Kitchen" to the Vidar room "Küche"
- **THEN** the mapping is stored and the accepted devices of that external room are in "Küche"

#### Scenario: Room created while mapping

- **WHEN** a client maps an external room and asks for a new Vidar room named "Garage"
- **THEN** the room "Garage" is created and the external room is mapped to it

#### Scenario: Mapping removed

- **WHEN** a client removes the mapping of an external room
- **THEN** the mapping no longer exists and its devices stay in the room they are in

### Requirement: Accepting a device applies the mapping

When a discovered device is accepted without an explicitly chosen room and its external room is mapped, the platform SHALL place it in the mapped Vidar room. An explicitly chosen room SHALL always win.

#### Scenario: Mapped room applied

- **WHEN** a client accepts a device from a mapped external room without choosing a room
- **THEN** the device is placed in the mapped Vidar room

#### Scenario: Explicit choice wins

- **WHEN** a client accepts a device from a mapped external room and chooses a different room
- **THEN** the device is placed in the chosen room

### Requirement: Existing room labels keep working

Devices and discovered devices that carry room labels in the form used before this capability SHALL be converted to the generic labels when the platform starts, and existing mappings SHALL continue to apply.

#### Scenario: Upgrade with existing mappings

- **WHEN** the platform starts with accepted devices labelled in the previous form and stored mappings for their rooms
- **THEN** the external rooms are listed with their existing mappings and no device changes room
