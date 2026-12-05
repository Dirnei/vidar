# platform/device-resources Specification

## Purpose

Lets an integration serve data of one of its devices that does not fit capability state or commands (images, lists that are not stored, uploads) through the platform, without the platform knowing what the data is.

## Requirements

### Requirement: The platform relays device resource requests to the owning integration

The platform SHALL offer one address per device under which a named resource can be read, added to or removed, and SHALL relay each such request, with its body, to the integration that owns the device and return that integration's answer, content and status unchanged. The platform SHALL NOT contain knowledge of any particular resource or integration.

#### Scenario: Reading a resource

- **WHEN** a client reads a resource of a device and the integration answers with content
- **THEN** the client receives that content with the content type the integration named

#### Scenario: Integration refuses

- **WHEN** the integration answers with an error status and a message
- **THEN** the client receives that status and message

#### Scenario: Integration without resources

- **WHEN** a resource is requested from a device whose integration serves none
- **THEN** the client is told the resource does not exist

### Requirement: Resource requests fail fast and stay within limits

The platform SHALL answer a resource request for an unknown device as not found, for an integration that is not running as unavailable, for a request body larger than 2 MB as too large without contacting the integration, and for an integration that does not answer in time as timed out.

#### Scenario: Integration stopped

- **WHEN** a resource is requested while the device's integration is not running
- **THEN** the client is told at once that it is unavailable

#### Scenario: Oversized upload

- **WHEN** a client sends a body larger than 2 MB
- **THEN** the request is refused and the integration is not contacted

### Requirement: Cards can address device resources

The card toolkit SHALL give a device card the address of a resource of a device, so that a card needs no knowledge of the platform's routes.

#### Scenario: Card shows an image served by its integration

- **WHEN** a card asks the toolkit for the address of a resource of its device and uses it as an image source
- **THEN** the image served by the integration is shown
