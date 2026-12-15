# platform/calendar-capabilities Specification

## Purpose

The device class and semantic capability types by which the platform recognises a calendar and its values,
independent of the integration the calendar comes from.

## Requirements

### Requirement: A calendar has its own device class
The platform SHALL define a device class for calendars, and an integration that provides a calendar SHALL
classify it with that class.

#### Scenario: A calendar from any integration
- **WHEN** an integration registers a calendar
- **THEN** the device is listed with the calendar device class

### Requirement: A calendar's values carry semantic types
The platform SHALL define semantic capability types for whether an event is running, the title of the next
event, the start of the next event and the number of events today. An integration SHALL mark each of these
values it provides with its type.

#### Scenario: Automating on a running event
- **WHEN** a consumer looks for "an event is running" on a calendar
- **THEN** it finds it by its semantic type, whatever the integration calls the capability
