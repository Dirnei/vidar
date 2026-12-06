# integrations/govee Specification

## Purpose

Lets the owner of Govee lamps see and control them in Vidar without Matter, locally where the lamp allows it and through the Govee account for functions the lamp only offers there.

## Requirements

### Requirement: A lamp can be added by its address

The integration SHALL offer an action that takes a lamp's network address, asks the lamp who it is, and offers it for onboarding identified by the lamp's own id and model. No Govee account SHALL be needed for this.

#### Scenario: Lamp answers

- **WHEN** the user enters the address of a lamp with local control enabled
- **THEN** the lamp appears among the discovered devices with its model, and once accepted can be switched and dimmed

#### Scenario: Nothing answers

- **WHEN** nothing at the address answers as a Govee lamp
- **THEN** no device is added and the user is told that the lamp did not answer and that local control must be enabled for it in the Govee app

#### Scenario: Lamp already known

- **WHEN** the address belongs to a lamp that is already a device
- **THEN** no second device is created and the existing device uses that address, unless the user has set an address on the device itself, which keeps winning and is pointed out in the answer

### Requirement: Account devices are offered for onboarding

When an API key is configured, the integration SHALL offer the account's lights for onboarding with the names they have in the account. Devices that are not lights SHALL NOT be offered.

#### Scenario: Valid key

- **WHEN** a valid API key is saved
- **THEN** the account's lights appear as discovered devices with their names, and the application card shows how many were found

#### Scenario: Invalid key

- **WHEN** the key is rejected by Govee
- **THEN** the application shows an error saying the key was rejected, and lamps added by address keep working

### Requirement: Lamps are found on the network

The integration SHALL look for lamps on the network ranges the user configures and SHALL attach a found address to the device with the same lamp id. It SHALL repeat the search so that a lamp whose address changes is followed without user action.

#### Scenario: Account lamp found locally

- **WHEN** a lamp onboarded from the account answers on a configured range
- **THEN** that device is controlled locally from then on

#### Scenario: Address changed

- **WHEN** a known lamp answers from a new address
- **THEN** the device uses the new address and stays the same device

#### Scenario: No range configured

- **WHEN** no range is configured
- **THEN** only lamps added by address are controlled locally, and nothing is searched

### Requirement: Basic control prefers the local route

On/off, brightness, colour and colour temperature SHALL be sent to the lamp directly whenever the lamp's address is known. When no address is known and an API key is configured, they SHALL be sent through the account. A command with no available route SHALL NOT be sent, and the device SHALL be shown as unhealthy with the reason.

#### Scenario: Local lamp

- **WHEN** the user dims a lamp whose address is known
- **THEN** the lamp dims without any request to Govee's servers

#### Scenario: Account-only lamp

- **WHEN** the user switches a lamp that has no known address while an API key is configured
- **THEN** the lamp switches through the account

#### Scenario: Internet down

- **WHEN** Govee's servers cannot be reached
- **THEN** lamps with a known address still switch, dim and change colour

### Requirement: State follows the lamp

The integration SHALL report on/off, brightness, colour and colour temperature as the lamp reports them, including changes made in the Govee app or by other means, within the polling interval.

#### Scenario: Changed in the Govee app

- **WHEN** a lamp's brightness is changed in the Govee app
- **THEN** Vidar shows the new brightness within the polling interval

#### Scenario: Lamp stops answering

- **WHEN** a lamp no longer answers
- **THEN** the device is shown as unreachable and returns to reachable when the lamp answers again

### Requirement: Separately switchable lights of a lamp

For a lamp whose account entry declares separately switchable lights, the integration SHALL expose each as its own on/off capability named after that light. After such a switch command the integration SHALL report all of the lamp's lights as the lamp then reports them. Without an API key these capabilities SHALL NOT be offered.

#### Scenario: Uplighter floor lamp

- **WHEN** an H60B0 is onboarded with an API key
- **THEN** the device has a ripple light, a side light and a bottom light that can each be switched

#### Scenario: Lamp turns another light off

- **WHEN** the user switches on a third light on a lamp that allows two at once
- **THEN** Vidar shows the requested light on and the light the lamp turned off as off

#### Scenario: No API key

- **WHEN** the same lamp is added by address only
- **THEN** it has on/off, brightness, colour and colour temperature, and no separate lights

### Requirement: Scenes and snapshots can be activated

With an API key, the integration SHALL offer a lamp's scenes and the snapshots saved in the Govee app as choices by name, and activating one SHALL apply it to the lamp.

#### Scenario: Activate a scene

- **WHEN** the user picks a scene
- **THEN** the lamp shows that scene

#### Scenario: New snapshot

- **WHEN** a snapshot is saved in the Govee app and the user refreshes the integration's device data
- **THEN** the snapshot appears among the choices

### Requirement: The account's request limit is respected

The integration SHALL keep its own requests to Govee's servers within the account's daily limit, and SHALL NOT use them for state that the lamp reports locally. When the limit is nearly used up, it SHALL stop background requests, keep user commands working, and say so on the application card.

#### Scenario: Normal day

- **WHEN** three lamps with known addresses run for a day without user commands
- **THEN** the requests made stay far below the daily limit

#### Scenario: Limit nearly reached

- **WHEN** the day's requests come close to the limit
- **THEN** background requests stop until the next day, the card says so, and a user command is still sent
