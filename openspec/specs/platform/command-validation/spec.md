# platform/command-validation Specification

## Purpose

Ensures a command only reaches an integration when it matches what the targeted capability declares, so that malformed commands fail early with a clear reason instead of failing silently inside an integration.

## Requirements

### Requirement: Commands target a declared, commandable capability

The platform SHALL reject a command whose capability key the device does not declare, and a command to a capability that is not commandable. A rejected command SHALL NOT be forwarded to the integration and SHALL NOT be recorded in the command history.

#### Scenario: Unknown capability

- **WHEN** a client sends a command for a capability key the device does not have
- **THEN** the command is rejected with a reason naming the key

#### Scenario: Read-only capability

- **WHEN** a client sends a command to a temperature sensor reading
- **THEN** the command is rejected with a reason stating that the capability is not commandable

### Requirement: Command values match the declared shape

The platform SHALL reject a command whose value does not match the capability's shape: a boolean for boolean, a number for number, text for text, one of the listed values for enum. A trigger capability SHALL accept a command with any or no value.

#### Scenario: Text sent to a switch

- **WHEN** a client sends the text `"on"` to a boolean capability
- **THEN** the command is rejected with a reason stating that a boolean is expected

#### Scenario: Trigger without a value

- **WHEN** a client sends a command without a value to a trigger capability
- **THEN** the command is accepted and forwarded

### Requirement: Number commands respect range and choices

The platform SHALL reject a number command below the declared minimum or above the declared maximum. When the capability declares labelled numeric choices, the platform SHALL reject any value that is not one of them.

#### Scenario: Out of range

- **WHEN** a client sends 150 to a capability declared from 0 to 100
- **THEN** the command is rejected with a reason stating the allowed range

#### Scenario: Not a listed choice

- **WHEN** a client sends 7 to a capability whose choices are 1, 2 and 3
- **THEN** the command is rejected with a reason listing the allowed choices

### Requirement: Composite commands are objects of commandable fields

A command to a composite capability SHALL be an object containing at least one field. The platform SHALL reject the command when it contains a field the capability does not declare, a field that is not commandable, or a field value that violates that field's shape, range or choices. Fields not contained in the command SHALL be left unchanged.

#### Scenario: Dim a light

- **WHEN** a client sends `{"brightness": 40}` to a light whose `brightness` field is commandable from 0 to 100
- **THEN** the command is accepted and the integration receives the field `brightness` with value 40

#### Scenario: Bare value to a composite

- **WHEN** a client sends the bare value `true` to a composite light capability
- **THEN** the command is rejected with a reason stating that an object of fields is expected

#### Scenario: Unsupported field

- **WHEN** a client sends `{"color_temp": 300}` to a light that declares no `color_temp` field
- **THEN** the command is rejected with a reason naming the field

### Requirement: Rejections explain themselves

Every rejected command SHALL be answered with a machine-readable reason code and a human-readable message that names the capability and, where applicable, the field and the allowed values or range.

#### Scenario: Client shows the reason

- **WHEN** a command is rejected for being out of range
- **THEN** the response contains the reason code for a range violation and a message with the capability label and the allowed range

### Requirement: Group commands are validated per member

A command sent to a device group SHALL be validated against each member separately. The command SHALL be forwarded to every member that accepts it. The command SHALL be rejected as a whole only when no member accepts it.

#### Scenario: Mixed group

- **WHEN** a client sends `{"brightness": 40}` to a group of two lights of which only one has a commandable `brightness` field
- **THEN** the dimmable light receives the command and the other light receives nothing

#### Scenario: No member accepts

- **WHEN** a client sends a command that every member rejects
- **THEN** the group command is rejected with the first member's reason

### Requirement: Validation can run in warn mode

The platform SHALL offer a deployment setting that switches command validation from enforcing to warning. In warning mode a command that would be rejected SHALL be forwarded unchanged and the violation SHALL be logged with device, capability and reason. Enforcing SHALL be the default.

#### Scenario: Warn mode

- **WHEN** validation runs in warning mode and a client sends an out-of-range value
- **THEN** the command is forwarded to the integration and a warning naming the device, the capability and the range violation is logged
