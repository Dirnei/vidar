# Spec Delta

## ADDED Requirements

### Requirement: Actions with inputs run in a generic dialog

An action that has input fields SHALL open a dialog generated from those fields. When the result names a follow-up action, the dialog SHALL continue with that action's inputs, send the carried values along without showing them, and keep the previous step's message and detail lines visible. The dialog SHALL end when a result has no follow-up. The frontend SHALL NOT contain a sign-in or onboarding wizard written for a specific integration.

#### Scenario: Sign-in with an emailed code

- **WHEN** the user runs a sign-in action, enters the account address, and the result names a code-entry follow-up
- **THEN** the dialog shows the code input next, and submitting it sends the code together with the carried values

#### Scenario: Result with found devices

- **WHEN** the final step returns outcome `ok` with one detail line per found device
- **THEN** the dialog shows the message and the list of devices and offers to close

#### Scenario: Step fails

- **WHEN** a step returns outcome `error`
- **THEN** the dialog shows the message, stays on that step and keeps the entered values

### Requirement: Select inputs render as a choice list

A field of type `select` SHALL render as a list of its declared choices by label and submit the chosen value.

#### Scenario: Region choice

- **WHEN** an action declares a region field with two choices
- **THEN** the dialog shows both labels and submits the value of the chosen one

### Requirement: Status detail is shown on the application card

When an application's status carries a detail line, its card SHALL show it beneath the description.

#### Scenario: Connected account

- **WHEN** an integration reports the detail line "Connected as a@b.c · 3 devices"
- **THEN** the card shows that line

### Requirement: Authorize control follows the manifest

The application card SHALL offer an authorize control for exactly those applications whose manifest declares the OAuth redirect flow. Using it SHALL open the authorization address returned by the platform.

#### Scenario: Integration declaring OAuth

- **WHEN** an application's manifest declares the OAuth redirect flow
- **THEN** its card shows an authorize control

#### Scenario: Integration not declaring OAuth

- **WHEN** an application's manifest does not declare the OAuth redirect flow
- **THEN** its card shows no authorize control

### Requirement: Device settings form follows the manifest

The device page SHALL show an editable form for the per-device settings fields declared by the manifest of the device's integration, and no device settings form when none are declared. The frontend SHALL NOT show device settings chosen by integration name.

#### Scenario: Device with a declared address setting

- **WHEN** the user opens a device whose integration declares an address as per-device setting
- **THEN** the page shows the address in an editable field, and saving it stores the new address

### Requirement: Room mapping section follows the data

The application card SHALL show a room-mapping section for every application that has at least one external room, listing each external room with a choice of Vidar room. Applications without external rooms SHALL show no such section.

#### Scenario: Integration with external rooms

- **WHEN** an application has four external rooms of which one is mapped
- **THEN** its card lists the four rooms, shows the mapped Vidar room for one, and lets the user choose a Vidar room for the others

#### Scenario: Integration without external rooms

- **WHEN** an application has no external rooms
- **THEN** its card shows no room-mapping section
