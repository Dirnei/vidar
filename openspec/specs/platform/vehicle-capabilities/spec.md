# platform/vehicle-capabilities Specification

## Purpose

The device class and semantic capability types by which the platform recognises a vehicle and its charging
values, independent of the integration the vehicle comes from.

## Requirements

### Requirement: A vehicle has its own device class
The platform SHALL define a device class for vehicles, and an integration that provides a vehicle SHALL
classify it with that class.

#### Scenario: A car from any integration
- **WHEN** an integration registers a car
- **THEN** the device is listed with the vehicle device class

### Requirement: A vehicle's values carry semantic types
The platform SHALL define semantic capability types for a vehicle's charge level, range, charging on/off,
charge power, charging current, charge limit, plugged-in state, at-home state, lock state and inside
temperature. An integration SHALL mark each of these values it provides with its type. The charging
current SHALL declare the minimum and maximum it accepts.

#### Scenario: Recognising the charging current
- **WHEN** a consumer looks for the charging current of a vehicle
- **THEN** it finds it by its semantic type, whatever the integration calls the capability

#### Scenario: A value the integration does not provide
- **WHEN** a vehicle's integration provides no inside temperature
- **THEN** the vehicle has no capability of that type, and consumers treat the value as absent

### Requirement: The Tesla integration applies the vehicle types
The Tesla integration SHALL classify each vehicle with the vehicle device class and mark its charge level,
range, charging, charge power, charging current, charge limit, plugged-in, at-home, lock and inside
temperature values with the vehicle types.

#### Scenario: Tesla vehicle
- **WHEN** a Tesla vehicle is registered
- **THEN** its charging current is commandable, typed as the vehicle charging current, and declares its
  range of accepted values
