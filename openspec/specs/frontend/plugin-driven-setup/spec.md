# frontend/plugin-driven-setup Specification

## Purpose

Makes the applications and setup pages render every integration from the manifest it declares, so a new integration appears with its name, settings form and add-device form without a frontend change.

## Requirements

### Requirement: Application cards render from the manifest

The applications page SHALL show each application's display name, icon and description as given by its manifest. The frontend SHALL NOT contain a built-in list of integrations with their names, icons, descriptions or settings fields.

#### Scenario: Previously unknown integration

- **WHEN** an integration the frontend has never been built with registers and the user opens the applications page
- **THEN** its card shows the display name, icon and description from its manifest

### Requirement: Settings form is generated from the manifest

The applications page SHALL generate each application's settings form from the manifest's settings fields: one input per field with its label, placeholder and default value, a masked input with a reveal control for secret fields, a numeric input for number fields and a toggle for boolean fields. An application without settings fields SHALL show no settings form.

#### Scenario: Secret field

- **WHEN** a manifest flags a field as secret and a value is stored
- **THEN** the input is masked, shows that a value is set, and saving without editing it keeps the stored value

#### Scenario: Unsaved defaults

- **WHEN** an application has never been configured and its manifest declares defaults
- **THEN** the form is prefilled with those defaults

### Requirement: Add-device forms are generated from manifest actions

The setup page SHALL show one add-device form for every action of kind `add-device` across all enabled applications, labelled with the action's label and the application's display name, with one input per action input field. The frontend SHALL NOT contain add-device forms written for a specific integration.

#### Scenario: Two integrations offer add-by-address

- **WHEN** two enabled integrations each declare an add-device action
- **THEN** the setup page shows two forms, each with exactly the inputs its action declares

#### Scenario: Disabled integration

- **WHEN** an integration that declares an add-device action is disabled
- **THEN** its form is not shown on the setup page

### Requirement: General actions appear on the application card

Each action of kind `general` SHALL be offered on the owning application's card as a button. An action without input fields SHALL run on click; an action with input fields SHALL ask for them first.

#### Scenario: Rescan button

- **WHEN** an integration declares a general action "Rescan devices" without inputs and the user clicks it
- **THEN** the action is invoked and its result message is shown on the card

### Requirement: Action results are shown to the user

After invoking an action the frontend SHALL show the returned message, styled by outcome: success for `ok`, in-progress for `pending` and failure for `error`. After an add-device action with outcome `ok` or `pending`, the list of discovered devices SHALL refresh without a page reload.

#### Scenario: Device needs confirmation on the device itself

- **WHEN** an add-device action returns `pending` with a message asking the user to accept a prompt on the device
- **THEN** the message is shown as in-progress, and the device appears in the discovered list once the integration publishes it

#### Scenario: Failure

- **WHEN** an add-device action returns `error`
- **THEN** the message is shown as a failure next to the form and the entered values are kept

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
