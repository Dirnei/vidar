# Spec Delta

## ADDED Requirements

### Requirement: The energy summary names the inverter limit
The energy summary SHALL carry the most power the energy system's inverter can deliver to the
house, in watts. The value SHALL be a setting of the energy system device that the user can change
on the device page, given in kilowatts, and SHALL be 12 kW while it is not set or not a number
above zero.

#### Scenario: Not set
- **WHEN** the energy system device has no inverter limit set
- **THEN** the summary names 12000 W

#### Scenario: Set by the user
- **WHEN** the user sets the inverter limit of the energy system device to 10 kW
- **THEN** the summary names 10000 W without a restart of the host

#### Scenario: Nonsense value
- **WHEN** the setting holds "abc" or 0
- **THEN** the summary names 12000 W
