# platform/wire-contract Specification

## Purpose

Defines the contract for everything an integration and the platform send each other, so that the two can be built and changed independently and a mismatch is reported instead of failing silently.

## Requirements

### Requirement: Messages have stable versioned names

Every message exchanged between an integration and the platform SHALL be identified on the wire by a stable name that includes a version. The name SHALL NOT depend on how the message is named or located in the source code.

#### Scenario: Message type moved in the source

- **WHEN** a message's class is renamed or moved to another namespace without changing its wire name
- **THEN** an integration built before the rename and a platform built after it still exchange that message

#### Scenario: Unknown message name

- **WHEN** a node receives a message whose name it does not know
- **THEN** it logs an error that states the unknown name and its own protocol version

### Requirement: Capability values are typed

A command value and a reported state value SHALL be one of: a number, a boolean, a text, an object of named fields whose values are themselves capability values, or no value. Every whole number SHALL be treated as a number without distinction of integer width.

#### Scenario: Whole number command

- **WHEN** a client sends the command value `0` for a numeric capability
- **THEN** the integration receives the number zero and applies it

#### Scenario: Composite command

- **WHEN** a client sends `{"brightness": 50}` for a light
- **THEN** the integration receives an object with the field `brightness` holding the number 50

#### Scenario: Unsupported value

- **WHEN** an integration tries to report a value that is none of the supported kinds
- **THEN** the report fails with an error naming the unsupported type, and no state is changed

### Requirement: Stored state and the REST API are unaffected

Introducing the wire contract SHALL NOT change how device state and history are stored, nor the shapes of the REST API.

#### Scenario: Existing device after upgrade

- **WHEN** the platform starts with the wire contract for the first time
- **THEN** existing devices show their last known state without migration and API clients receive the same shapes as before

### Requirement: Protocol version handshake

An integration SHALL state the protocol version it was built for when it registers. The platform SHALL register it only when that version equals its own. Otherwise the platform SHALL refuse the registration and SHALL show the integration as failed with a message that states both versions.

#### Scenario: Matching version

- **WHEN** an integration registers with the platform's protocol version
- **THEN** it is registered and its devices are handed to it

#### Scenario: Mismatching version

- **WHEN** an integration registers with a different protocol version
- **THEN** it is not registered, its application shows an error stating its version and the platform's, and none of its devices receive commands

#### Scenario: Refused integration keeps trying slowly

- **WHEN** an integration's registration was refused
- **THEN** it logs the reason and retries no more often than once a minute

### Requirement: Additive changes are compatible

Within one version of a message, adding an optional member SHALL NOT break a reader built before the addition, and a missing optional member SHALL take its default. Collection contents and enumeration values SHALL be exchanged by content and by name.

#### Scenario: Newer sender

- **WHEN** a sender includes a member the reader does not know
- **THEN** the reader processes the message and ignores that member

#### Scenario: Older sender

- **WHEN** a sender omits an optional member the reader knows
- **THEN** the reader processes the message with the member's default

### Requirement: The contract is guarded by tests

Each message of the contract SHALL have a recorded sample. The build's tests SHALL fail when a message's serialized shape no longer matches its sample or when a message has no wire name.

#### Scenario: Accidental shape change

- **WHEN** a developer renames a member of a message without updating the contract
- **THEN** the tests fail and name the affected message
