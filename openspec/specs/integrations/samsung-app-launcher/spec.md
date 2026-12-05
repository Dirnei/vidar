# integrations/samsung-app-launcher Specification

## Purpose

Lets the owner of a Samsung TV see the apps installed on that TV, with the TV's own icons, on the device page and launch one.

## Requirements

### Requirement: The device page shows the apps installed on the TV

The device page of a Samsung TV SHALL show the apps the TV reports as installed as a grid of the apps' icons with their names, read from the TV at run time. Well-known apps SHALL come first, the others sorted by name. Entries the TV cannot launch through its application interface SHALL be hidden unless the user asks for all. Apps of the per-device extra-apps setting SHALL be included; an app without an icon SHALL be shown with a neutral placeholder and its name.

#### Scenario: TV answers the list request

- **WHEN** the device page is opened and the TV has answered the installed-app request
- **THEN** every launchable installed app appears once with its name and icon

#### Scenario: TV does not answer the list request

- **WHEN** the TV has not answered the installed-app request within the timeout
- **THEN** the apps found by probing the built-in list and the extra apps are shown, without icons

#### Scenario: Extra app that the TV does not list

- **WHEN** an extra app is configured whose id is not in the TV's list
- **THEN** it is shown with a placeholder and its configured name

### Requirement: The app grid uses the space beside the remote

On a card wide enough for both, the app grid SHALL be placed beside the remote controls; on a narrower card it SHALL follow directly under them.

#### Scenario: Wide card

- **WHEN** the device page is shown on a wide screen
- **THEN** the apps are beside the remote controls

#### Scenario: Phone

- **WHEN** the device page is shown on a phone
- **THEN** the apps follow directly under the remote controls

### Requirement: The owner can hide and reorder the apps of a TV

The device page SHALL offer an arrange mode in which each app can be hidden or shown again and moved, by dragging with mouse or touch and by buttons usable from the keyboard. Outside that mode hidden apps SHALL NOT be shown unless the user asks for all. Apps that are not part of the stored order SHALL appear after the ordered ones.

#### Scenario: Reorder and hide

- **WHEN** the user moves one app and hides another in arrange mode
- **THEN** the grid shows that order without the hidden app

#### Scenario: App installed later

- **WHEN** the TV reports an app that is not in the stored order
- **THEN** it appears after the ordered apps

### Requirement: The arrangement is stored per TV by the integration

The arrangement SHALL be stored per TV by the integration and be the same in every browser. It SHALL NOT be written to device state or history, and storing it SHALL NOT interrupt the connection to the TV. Only well-formed app ids within a fixed bound SHALL be stored. The arrangement SHALL NOT change which apps a command can launch.

#### Scenario: Another browser

- **WHEN** the device page is opened in another browser or after a restart
- **THEN** the apps appear in the stored arrangement

#### Scenario: Not an arrangement

- **WHEN** something is sent that contains anything but app ids or exceeds the bound
- **THEN** it is refused and the stored arrangement is unchanged

#### Scenario: Hidden app in an automation

- **WHEN** a launch command names an app the owner has hidden
- **THEN** the app is launched

### Requirement: An app can be launched by its id

The integration SHALL offer a commandable text capability whose command value is an app id of the TV and SHALL launch that app through the TV's application interface. A value that cannot be an app id SHALL be ignored. The existing numeric launch capability and its option values SHALL keep launching the same apps.

#### Scenario: Launch from the grid

- **WHEN** the user clicks an app in the grid
- **THEN** the TV is asked to launch the app with that id

#### Scenario: Stored numeric option

- **WHEN** a command for the numeric launch capability arrives with an option value offered before this change
- **THEN** the same app is launched as before

#### Scenario: Not an app id

- **WHEN** the command value contains characters no app id has
- **THEN** nothing is sent to the TV

### Requirement: Icons are passed through from the TV and not stored

App icons SHALL be fetched from the TV when first requested, kept only in the worker's memory within a fixed bound, and served with their image type and an address that changes with the icon's content. Icons and the app list SHALL NOT be written to the repository, the database, device state or history.

#### Scenario: First request for an icon

- **WHEN** an icon is requested that is not in memory and the TV is connected
- **THEN** it is fetched from the TV and served as an image

#### Scenario: Icon already known

- **WHEN** an icon is requested under the address carrying its content version
- **THEN** it is served from memory and the browser may keep it

#### Scenario: TV not connected

- **WHEN** an icon is requested that is not in memory while the TV is not connected
- **THEN** the request fails and the card shows the placeholder
