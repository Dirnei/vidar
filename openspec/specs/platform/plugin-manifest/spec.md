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

Each settings field SHALL carry a key, a label, a type (`text`, `password`, `number`, `boolean` or `select`), and optionally a placeholder, a default value and help text. A field of type `select` SHALL list its choices, each with a value and a label. A field of type `password` SHALL always be treated as secret; any other field MAY be flagged secret explicitly.

#### Scenario: Default value offered

- **WHEN** a manifest declares a port field with default `1883` and no value has been saved yet
- **THEN** the applications API returns the field with its default so a client can prefill it

#### Scenario: Select field

- **WHEN** a manifest declares a region field of type `select` with the choices "Europe" and "United States"
- **THEN** the applications API returns the field with both choices and their values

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

Each action SHALL carry an id that is unique within the integration, a label, an optional description, a kind (`add-device`, `general` or `step`) and a list of input fields using the same field description as settings fields. An action of kind `step` is only reachable as the follow-up of another action.

#### Scenario: Add-by-address action

- **WHEN** an integration lets the user add a device by network address and access code
- **THEN** its manifest contains an action of kind `add-device` with an address input and a secret access-code input

#### Scenario: Second step of a sign-in

- **WHEN** an integration signs in with an emailed code after the user entered an address
- **THEN** its manifest contains a `general` action asking for the address and a `step` action asking for the code

### Requirement: Actions are invoked through one generic endpoint

The platform SHALL offer a single way to invoke any action of any integration by application id and action id with a set of input values. The platform SHALL forward the invocation to the owning integration and return the integration's result, consisting of an outcome (`ok`, `pending` or `error`), a human-readable message, optional detail lines, and an optional follow-up naming another action of the same integration together with values to carry into it.

#### Scenario: Successful add-device action

- **WHEN** a client invokes an integration's add-device action with a reachable address
- **THEN** the response reports outcome `ok` or `pending` with a message, and the device subsequently appears in the list of discovered devices

#### Scenario: Integration reports a failure

- **WHEN** a client invokes an add-device action with an address where no device answers
- **THEN** the response reports outcome `error` with a message that explains the failure

#### Scenario: Result with a follow-up

- **WHEN** a client invokes a sign-in action that requires a code sent to the user
- **THEN** the response reports outcome `ok`, names the code-entry action as follow-up and carries the values that action needs besides the code

#### Scenario: Result with detail lines

- **WHEN** a sign-in completes and three devices were found on the account
- **THEN** the response contains one detail line per device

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

### Requirement: Carried values are accepted for follow-up actions

When invoking an action, the platform SHALL accept values for keys that the action does not declare as inputs and forward them to the integration unchanged, so that values carried from a previous step reach the follow-up. Required-input checks SHALL apply to declared inputs only.

#### Scenario: Challenge id carried into the second step

- **WHEN** a client invokes a `step` action with its declared code input and an undeclared challenge id carried from the first step
- **THEN** the integration receives both values

### Requirement: Plugins can store their own settings

An integration SHALL be able to ask the platform to store a set of changes to its own settings, optionally together with its enabled flag. The platform SHALL merge the changes into the stored settings, removing keys the integration asks to remove, and SHALL then notify the integration of its resulting settings in the same way as for a change made by a user.

#### Scenario: Sign-in stores a token

- **WHEN** an integration completes a sign-in and asks the platform to store the account address and token and to enable it
- **THEN** both values are stored with the integration's other settings, the integration is enabled, and it receives its updated settings

#### Scenario: Stored values survive a restart

- **WHEN** the integration's worker restarts after storing a token
- **THEN** it receives the token again with its settings at registration

### Requirement: Saving settings keeps undeclared keys

When a client saves an application's settings, the platform SHALL replace only the keys that the application's manifest declares as settings fields and SHALL keep every other stored key unchanged.

#### Scenario: Toggling an account-based integration

- **WHEN** a client disables and re-enables an integration whose manifest declares no settings fields but which has a stored account token
- **THEN** the stored token is unchanged

#### Scenario: Editing one declared field

- **WHEN** a client saves a changed broker host for an integration that also stored an undeclared device list
- **THEN** the broker host is updated and the device list is unchanged

### Requirement: A running plugin can replace its manifest

An integration SHALL be able to announce a new manifest while it is running. The platform SHALL replace the stored manifest and return the new one from the applications API without a restart of the platform or the integration.

#### Scenario: Choices follow the stored data

- **WHEN** an integration that offers a "remove controller" action with a `select` input gains a second controller
- **THEN** the action's input lists both controllers the next time the applications API is read

### Requirement: Status carries an optional detail line

An integration MAY attach a short detail line to its status. The applications API SHALL return it alongside the status, and SHALL return none when the integration is not running.

#### Scenario: Connected account

- **WHEN** an integration is signed in to an account with three devices
- **THEN** the applications API returns a detail line stating the account and the device count

### Requirement: OAuth redirect flow is declared by the manifest

An integration that uses the OAuth redirect flow SHALL declare it in its manifest together with its default authorization endpoint and scopes. The platform SHALL offer the authorize and callback endpoints for every integration that declares it and SHALL refuse them for any integration that does not. The platform SHALL NOT contain a built-in list of OAuth integrations.

#### Scenario: Integration that declares OAuth

- **WHEN** a client requests the authorize address for an integration whose manifest declares OAuth and whose client id is configured
- **THEN** the platform returns an authorization address built from the declared endpoint and scopes, unless the integration's settings override them

#### Scenario: Integration that does not declare OAuth

- **WHEN** a client requests the authorize address for an integration whose manifest does not declare OAuth
- **THEN** the request is rejected as not found

### Requirement: Per-device settings are declared by the manifest

A manifest MAY declare per-device settings fields. The devices API SHALL allow changing exactly those fields for a device of that integration, and the platform SHALL then hand the device's updated settings to the integration. The platform SHALL NOT treat any integration's device settings specially.

#### Scenario: Changing a device's address

- **WHEN** a client changes the declared address setting of a device after it got a new network address
- **THEN** the integration receives the device's registration again with the new address and resumes communicating with it

#### Scenario: Undeclared device setting

- **WHEN** a client tries to change a device setting its integration's manifest does not declare
- **THEN** the request is rejected and nothing is stored

### Requirement: Platform holds no per-integration sign-in logic

Signing in to a vendor account or controller, exchanging credentials for tokens and listing the account's devices SHALL happen inside the owning integration. The platform SHALL NOT contain endpoints, clients or stored-settings handling that are specific to one integration.

#### Scenario: Account sign-in

- **WHEN** a user signs in to a vendor account through the owning integration's action
- **THEN** the integration contacts the vendor, stores what it needs through the platform's settings storage, and the platform only relays the action and stores the settings
