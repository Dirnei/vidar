# frontend/capability-controls Specification

## Purpose

Lets the frontend build a working control for any commandable capability from its declared shape, and name a device's kind from its declared class, so that a capability the frontend was not written for is still usable.

## Requirements

### Requirement: Generic control follows the declared shape

For a commandable capability without a dedicated card, the frontend SHALL render a control chosen from the capability's shape: a toggle for boolean, a slider for a ranged number, a picker for labelled numeric choices, a picker for enum, a text input with a send control for text, and a button for trigger.

#### Scenario: Enum capability

- **WHEN** a device has a commandable enum capability with the values `eco`, `comfort` and `off`
- **THEN** a picker with those three values is shown, the current value is selected, and choosing another sends it as a command

#### Scenario: Text capability

- **WHEN** a device has a commandable text capability
- **THEN** a text input with a send control is shown and submitting it sends the entered text as a command

### Requirement: Read-only values follow the declared shape

For a capability that is not commandable, the frontend SHALL display its value according to its shape and unit, and SHALL display each field of a composite capability with that field's label and unit.

#### Scenario: Composite without a dedicated card

- **WHEN** a device has a read-only composite capability with two fields
- **THEN** both fields are shown with their labels and formatted values instead of a raw object

### Requirement: Composite commands are sent as objects

The frontend SHALL send commands to composite capabilities as an object containing only the fields being changed. It SHALL offer a control only for fields the capability declares as commandable.

#### Scenario: Light without colour temperature

- **WHEN** a light capability declares commandable `on` and `brightness` fields and no `color_temp` field
- **THEN** a toggle and a brightness slider are shown, no colour-temperature control is shown, and moving the slider sends an object containing only `brightness`

### Requirement: Device type comes from the device class

The frontend SHALL take a device's type label, icon and type filter from its device class. It SHALL NOT infer the type from capability keys.

#### Scenario: Class the frontend has no label for

- **WHEN** a device has a device class the frontend has no built-in label for
- **THEN** the class name itself is shown as the type and the device still appears under that type in the filter

### Requirement: Rejected commands are shown

When the platform rejects a command, the frontend SHALL show the returned message near the control and SHALL restore the control to the last known state.

#### Scenario: Out-of-range value

- **WHEN** a command is rejected with a range-violation message
- **THEN** the message is shown next to the control and the control returns to the device's actual value
