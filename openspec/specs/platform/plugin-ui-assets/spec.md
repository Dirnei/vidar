# platform/plugin-ui-assets Specification

## Purpose

Lets an integration ship its own user-interface modules with its worker and have the platform serve them to the browser, so that a new integration can bring a custom presentation without the platform's frontend being rebuilt.

## Requirements

### Requirement: Plugins declare UI cards in the manifest

A manifest MAY declare UI cards. Each card SHALL name the asset that contains it and state which of the integration's devices it applies to, by device class, by required capability types, or for all of the integration's devices. A card declaration SHALL only ever apply to devices of the declaring integration.

#### Scenario: Card for one device class

- **WHEN** an integration declares a card for its devices of class `tv`
- **THEN** the applications API returns the card declaration with its asset name and the class `tv`

#### Scenario: Integration without cards

- **WHEN** an integration declares no cards
- **THEN** the applications API returns an empty list of cards for it

### Requirement: The platform serves plugin assets

The platform SHALL serve a declared asset of an integration under an address derived from the application id, the asset name and a version token that changes whenever the asset's content changes. The platform SHALL obtain the asset from the integration and SHALL NOT require the asset to be part of the platform's own build.

#### Scenario: First request

- **WHEN** a browser requests a declared asset for the first time
- **THEN** the platform obtains it from the integration and returns it with the content type for a script module

#### Scenario: Integration upgraded

- **WHEN** an integration restarts with a changed asset
- **THEN** the applications API reports a different version token and the new address returns the new content

### Requirement: Served assets are cacheable and survive a stopped plugin

Assets SHALL be served with caching headers that let a browser keep a versioned address indefinitely. Once the platform has obtained an asset, it SHALL keep serving it while the integration is stopped, until the platform itself restarts.

#### Scenario: Worker stopped after first load

- **WHEN** an asset was served once and its integration is then stopped
- **THEN** a further request for the same versioned address still returns the asset

### Requirement: Undeclared or unavailable assets are refused

The platform SHALL answer not-found for an asset name the integration's manifest does not declare, and SHALL answer unavailable when a declared asset has not been obtained yet and the integration does not answer.

#### Scenario: Undeclared name

- **WHEN** a browser requests an asset name that the manifest does not declare
- **THEN** the request is answered as not found and the integration is not contacted

#### Scenario: Integration down before first load

- **WHEN** a declared asset has never been obtained and the integration is not running
- **THEN** the request is answered as unavailable

### Requirement: Assets are limited in size

The platform SHALL refuse an asset larger than a fixed maximum size and report the refusal in its log with the application id and asset name.

#### Scenario: Oversized asset

- **WHEN** an integration offers an asset larger than the maximum
- **THEN** requests for it are answered as unavailable and a warning naming the integration and the asset is logged
