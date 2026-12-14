# frontend/visual-language Specification

## Purpose

One look for the whole frontend, so every page reads as the same product: a gray dark theme in which colour always means a state, and a clear statement of which views are designed for a phone.

## Requirements

### Requirement: Single dark theme in gray

The frontend SHALL have one theme: dark, with gray (not black, not brown) page and card surfaces and light text. There SHALL be no light theme and no theme switch.

#### Scenario: Any page

- **WHEN** the user opens any page
- **THEN** the page ground and the cards are shades of gray and the text is light

### Requirement: Colour carries state only

Colour SHALL be used only to signal state, each colour with one meaning across the whole frontend: warm white for lit and for the primary action, amber for lights, orange for heating, the problem colour for problems, and the pending colour for a value still on its way. A device that is merely on or running SHALL use the neutral light tone, not a colour of its own.

#### Scenario: Running TV

- **WHEN** a TV is playing
- **THEN** its icon and value use the neutral light tone and no accent colour

#### Scenario: Pending colour is exclusive

- **WHEN** the pending colour appears anywhere
- **THEN** it marks a requested value the device has not reported yet, and nothing else

### Requirement: Lit and primary share one treatment

A lit room tile, a card of a light that is on, the active scene or filter, and the one primary action of a page SHALL use the same warm-white surface with dark content. A page SHALL have at most one primary action.

#### Scenario: Problem needing action

- **WHEN** an integration needs a sign-in
- **THEN** its status is shown in the problem colour and its sign-in button is the warm-white primary action

### Requirement: Icons instead of descriptive text

State that recurs across devices SHALL be shown with an icon from one consistent icon set, with an accessible text label, and SHALL NOT be shown as a generated sentence or a list of capability names.

#### Scenario: Device card

- **WHEN** a device card is shown
- **THEN** it shows the device's icon, name and value and no list of its capabilities

### Requirement: All views use the visual language

Every view of the frontend SHALL use the same surfaces, card shape, controls, tables and colours: home, room, all devices, device, group, setup, applications, webhooks and thresholds, including dialogs.

#### Scenario: Device card outside a room

- **WHEN** a device appears on the all-devices view
- **THEN** it uses the same card as on its room screen, with the room named on the card

#### Scenario: Tables

- **WHEN** a view shows tabular data such as history or rules
- **THEN** it is shown in one rounded panel with hairline rows in the same surfaces as the cards

### Requirement: Contrast and focus

Text SHALL meet a contrast ratio of at least 4.5:1 against its surface in every state, including muted labels and content on the warm-white surface. Every interactive element SHALL show a visible focus indicator.

#### Scenario: Muted label

- **WHEN** a muted caption is shown on a gray card
- **THEN** its contrast against the card is at least 4.5:1

### Requirement: Phone design covers home and room only

Home and room SHALL be designed for a phone-sized screen: single-hand reach, touch targets of at least 44 px, no horizontal scrolling. On a phone, navigation SHALL be a single menu entry on home rather than a tab bar. The configuration views SHALL remain reachable and usable on a phone without a dedicated phone design: content stacks and wide tables scroll inside their panel.

#### Scenario: Home on a phone

- **WHEN** the user opens home on a phone
- **THEN** room tiles are laid out in two columns, no tab bar is shown, and a menu entry leads to the other views

#### Scenario: Configuration view on a phone

- **WHEN** the user opens the thresholds view on a phone
- **THEN** the page is usable, the rules table scrolls sideways inside its panel, and the page itself does not scroll sideways

### Requirement: Plugin-delivered cards keep working

A card delivered by an integration SHALL keep rendering and operating after the redesign without being rebuilt, and SHALL pick up the new theme through the values the host lends it.

#### Scenario: Existing plugin card

- **WHEN** a device whose integration delivers its own card is opened after the redesign
- **THEN** the card renders, operates the device, and appears in the new colours
