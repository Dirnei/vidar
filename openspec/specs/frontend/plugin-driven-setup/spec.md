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
