# platform/capability-model Specification

## Purpose

Defines what an integration tells the platform about each thing a device can report or do, so that user interfaces and automation can understand a device from its description alone, without knowing which integration provides it.

## Requirements

### Requirement: Capabilities carry a semantic type

Each capability SHALL carry a semantic type: a lowercase, dot-namespaced identifier stating what the capability means (for example `light`, `cover.position`, `climate.target_temperature`). The platform SHALL publish a set of well-known types. A capability whose type is not well-known SHALL be accepted and treated as generic.

#### Scenario: Same key, different meaning

- **WHEN** one device reports electrical power under the key `power` and another device has an on/off control under the key `power`
- **THEN** the first capability has type `power` and the second has type `switch`, and a client can tell them apart without looking at the integration

#### Scenario: Type the platform does not know

- **WHEN** an integration declares a capability with a type that is not in the well-known set
- **THEN** the capability is stored and returned unchanged and is presented as a generic capability

### Requirement: Capabilities declare their value shape

Each capability SHALL declare the shape of its value as one of: boolean, number, text, enum, composite or trigger. The shape SHALL be declared independently of the display unit. A trigger has no state and represents a momentary command.

#### Scenario: Number with a unit

- **WHEN** an integration declares a temperature capability
- **THEN** its shape is number and its unit is degrees Celsius

#### Scenario: Momentary action

- **WHEN** an integration declares a "return to dock" capability
- **THEN** its shape is trigger and it has no stored state

### Requirement: Number capabilities describe their range

A number capability MAY declare a minimum, a maximum and a step, or instead a list of labelled numeric choices. When choices are declared, the platform SHALL return them with the descriptor and only those values SHALL be meaningful for the capability.

#### Scenario: Labelled choices

- **WHEN** a fan mode is declared with the choices 1 "Straight", 2 "Natural" and 3 "Sleep"
- **THEN** the descriptor returned by the platform lists exactly those three value/label pairs

### Requirement: Enum capabilities list their choices

An enum capability SHALL list its allowed text values. The reported state of an enum capability and any command sent to it SHALL be one of those values.

#### Scenario: Operating state

- **WHEN** an appliance declares an operating-state capability with the values `idle`, `running` and `finished`
- **THEN** the descriptor lists those three values

### Requirement: Composite capabilities declare their fields

A composite capability SHALL list its fields. Each field SHALL have a key, a label and a shape of boolean, number, text or enum, and MAY have a unit, a range, choices and a commandable flag. The state of a composite capability is an object keyed by field key.

#### Scenario: Dimmable colour-temperature light

- **WHEN** an integration declares a light that can be switched, dimmed and tuned in colour temperature
- **THEN** the light capability is composite with a commandable boolean field `on`, a commandable number field `brightness` from 0 to 100 and a commandable number field `color_temp` with its supported range

#### Scenario: Read-only field

- **WHEN** a light reports its current colour mode but does not allow setting it
- **THEN** the `color_mode` field is listed and is not commandable

### Requirement: Devices carry a device class

Each device SHALL carry a device class stating what kind of thing it is (for example `light`, `cover`, `climate`, `vacuum`, `tv`, `sensor`). An integration MAY declare the class. When it does not, the platform SHALL infer the class from the device's capability types, and SHALL use `unknown` when nothing can be inferred.

#### Scenario: Declared class wins

- **WHEN** an integration declares a device as `tv` although it also has a `switch` capability
- **THEN** the device class is `tv`

#### Scenario: Inferred class

- **WHEN** an integration discovers a device with a `light` capability and declares no class
- **THEN** the device class is `light`

### Requirement: Descriptors from before this model are upgraded

A descriptor that carries no semantic type or shape SHALL be upgraded by the platform from its key and unit: well-known keys map to their semantic type, the shape follows from the unit, and a capability keyed `light` without declared fields becomes a composite with commandable `on` and `brightness` fields. The upgrade SHALL apply to devices already stored and to descriptors arriving from integrations, and SHALL never overwrite a type, shape or field list that an integration declared.

#### Scenario: Stored device after the update

- **WHEN** the platform starts with a stored relay device whose capabilities are `switch` (on/off), `power` (watts) and `energy` (watt-hours) and carry no types
- **THEN** the device is returned with types `switch`, `power` and `energy`, shapes boolean, number and number, and device class `switch`, without being onboarded again

#### Scenario: Integration built against the old model

- **WHEN** an integration that predates this model discovers a device with a capability keyed `temperature` in degrees Celsius
- **THEN** the capability is stored with type `temperature` and shape number

#### Scenario: Unknown legacy key

- **WHEN** a stored capability has a key that is not well-known
- **THEN** it gets the generic type and the shape that follows from its unit

### Requirement: Devices can be listed by meaning

The devices API SHALL allow listing devices filtered by capability type, by device class and by room, alone or combined.

#### Scenario: All lights in a room

- **WHEN** a client lists devices with capability type `light` in a given room
- **THEN** exactly the devices in that room that have a capability of type `light` are returned, whichever integration provides them
