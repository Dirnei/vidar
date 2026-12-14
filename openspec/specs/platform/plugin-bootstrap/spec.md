# platform/plugin-bootstrap Specification

## Purpose

Defines how an integration's worker joins the platform, so that a new integration starts from one call instead of copying cluster setup, and all nodes agree on that setup.

## Requirements

### Requirement: One call joins a worker to the platform

The platform SHALL provide a single bootstrap entry point that, given an integration id, a default port and the integration's main actor, joins the worker to the cluster with everything it needs to register, report state and receive commands.

#### Scenario: New integration

- **WHEN** a worker starts with only the bootstrap call and its main actor
- **THEN** it joins the cluster, registers with the platform and its application appears

#### Scenario: Environment overrides

- **WHEN** the seed address, host name or port are given through the environment
- **THEN** the worker uses them instead of the defaults

### Requirement: Existing workers keep their identity

Moving a worker to the shared bootstrap SHALL NOT change its integration id, its cluster role or the port it listens on.

#### Scenario: Upgraded worker

- **WHEN** an existing worker is rebuilt with the shared bootstrap
- **THEN** its devices, settings and status are the same as before and no device is re-onboarded

### Requirement: Platform messaging stays among platform nodes

Publish-subscribe messaging between the platform and its integrations SHALL only involve nodes that are part of the platform or one of its integrations. Infrastructure nodes that merely help the cluster form SHALL NOT receive those messages.

#### Scenario: Seed node

- **WHEN** the stack runs with its seed node
- **THEN** the seed node's log shows no serialization errors caused by platform messaging, and device discovery, state updates and health events still reach their subscribers
