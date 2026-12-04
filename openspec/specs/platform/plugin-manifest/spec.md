# platform/plugin-manifest Specification

## Purpose

Lets every integration describe itself to the platform — its identity, its settings and the actions it offers — so that the host and the user interface need no built-in knowledge of any particular integration.

## Requirements

### Requirement: Plugin declares a manifest

Each integration SHALL declare a manifest containing a display name, an icon, a description, a list of settings fields and a list of actions. An integration that declares nothing SHALL get a default manifest whose display name is its id and whose settings and actions are empty.

#### Scenario: Integration with settings

- **WHEN** an integration that needs a broker host and a password registers with the platform
- **THEN** its manifest lists both settings fields with their labels and types, and the password field is flagged as secret

#### Scenario: Integration that declares nothing

- **WHEN** an integration registers without declaring a manifest
- **THEN** the platform treats it as having a manifest with its id as display name, no settings fields and no actions

### Requirement: Settings fields are described by the manifest

Each settings field SHALL carry a key, a label, a type (`text`, `password`, `number` or `boolean`), and optionally a placeholder, a default value and help text. A field of type `password` SHALL always be treated as secret; any other field MAY be flagged secret explicitly.

#### Scenario: Default value offered

- **WHEN** a manifest declares a port field with default `1883` and no value has been saved yet
- **THEN** the applications API returns the field with its default so a client can prefill it

### Requirement: Manifests are exposed through the applications API

The applications API SHALL return each application's manifest together with its existing runtime fields (enabled flag, status, device count, settings, error message). The manifest SHALL be available both in the list response and in the single-application response.

#### Scenario: Listing applications

- **WHEN** a client requests the list of applications while three integrations are running
- **THEN** each of the three entries includes that integration's display name, icon, description, settings fields and actions

### Requirement: Last-known manifest survives a stopped plugin

The platform SHALL persist the most recent manifest of every integration and return it while the integration is not running. A newly registered manifest SHALL replace the persisted one.

#### Scenario: Worker is down

- **WHEN** an integration that registered earlier is stopped and a client requests the list of applications
- **THEN** the integration is still listed with its last-known display name, icon, settings fields and actions, and its status reflects that it is not running

#### Scenario: Worker restarts with a changed manifest

- **WHEN** an integration restarts with a manifest that adds a settings field
- **THEN** the applications API returns the new field without a host restart

### Requirement: Secret settings are redacted according to the manifest

Values of settings fields flagged secret SHALL never be returned in clear by the applications API; a fixed placeholder SHALL be returned instead. When a client saves settings containing that placeholder for a secret field, the stored value SHALL be kept unchanged. Settings whose key is not described by the manifest SHALL still be redacted when their key name indicates a credential.

#### Scenario: Reading a saved password

- **WHEN** a client reads an application whose manifest flags `mqttPassword` as secret and a password is stored
- **THEN** the response contains the placeholder instead of the password

#### Scenario: Saving without retyping the secret

- **WHEN** a client saves the settings it read, changing only the broker host and leaving the placeholder in the password field
- **THEN** the stored password is unchanged and the broker host is updated

#### Scenario: Undeclared credential-like key

- **WHEN** stored settings contain a key named `account.token` that the manifest does not describe
- **THEN** the applications API returns the placeholder for it

### Requirement: Actions are described by the manifest

Each action SHALL carry an id that is unique within the integration, a label, an optional description, a kind (`add-device` or `general`) and a list of input fields using the same field description as settings fields.

#### Scenario: Add-by-address action

- **WHEN** an integration lets the user add a device by network address and access code
- **THEN** its manifest contains an action of kind `add-device` with an address input and a secret access-code input

### Requirement: Actions are invoked through one generic endpoint

The platform SHALL offer a single way to invoke any action of any integration by application id and action id with a set of input values. The platform SHALL forward the invocation to the owning integration and return the integration's result, consisting of an outcome (`ok`, `pending` or `error`) and a human-readable message.

#### Scenario: Successful add-device action

- **WHEN** a client invokes an integration's add-device action with a reachable address
- **THEN** the response reports outcome `ok` or `pending` with a message, and the device subsequently appears in the list of discovered devices

#### Scenario: Integration reports a failure

- **WHEN** a client invokes an add-device action with an address where no device answers
- **THEN** the response reports outcome `error` with a message that explains the failure

### Requirement: Invalid action invocations are rejected by the platform

The platform SHALL reject an invocation without contacting the integration when the application or the action id is unknown, or when a required input is missing. The platform SHALL report an error when the integration is not running or does not answer within the invocation timeout.

#### Scenario: Unknown action

- **WHEN** a client invokes an action id that the application's manifest does not contain
- **THEN** the request is rejected as not found

#### Scenario: Missing required input

- **WHEN** a client invokes an action without a value for an input that the manifest marks as required
- **THEN** the request is rejected as invalid and names the missing input

#### Scenario: Integration not running

- **WHEN** a client invokes an action of an integration whose worker is stopped
- **THEN** the response reports outcome `error` stating that the integration is not available

### Requirement: Platform holds no per-integration discovery logic

Probing a device, reading its identity and deriving its capabilities SHALL happen inside the owning integration. The platform SHALL NOT contain discovery endpoints, probing code or discovery messages that are specific to one integration.

#### Scenario: Adding a relay by address

- **WHEN** a user adds a relay device by address through the owning integration's add-device action
- **THEN** the integration probes the device and publishes it as discovered with its capabilities, and the platform only stores what the integration published
