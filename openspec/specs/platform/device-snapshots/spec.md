# platform/device-snapshots Specification

## Purpose

Lets a client fetch a current still image of any camera-capable device through one endpoint, with the image always produced by the integration that owns the device.

## Requirements

### Requirement: Snapshots are requested from the owning integration

The platform SHALL obtain a device's snapshot by asking the integration that owns the device, whichever integration that is. The platform SHALL NOT contact a camera or a vendor system itself and SHALL NOT decide by integration name whether a device supports snapshots.

#### Scenario: Camera of any integration

- **WHEN** a client requests the snapshot of a camera-capable device
- **THEN** the owning integration produces the image and the platform returns it as a JPEG

### Requirement: Missing snapshots are reported distinctly

The platform SHALL answer a snapshot request with a not-available error when the owning integration has no image to offer, including when the integration does not support snapshots at all, and with a timeout error when the integration does not answer in time or is not running.

#### Scenario: Device without a camera

- **WHEN** a client requests the snapshot of a device whose integration does not support snapshots
- **THEN** the request fails as not available

#### Scenario: Camera offline

- **WHEN** a client requests the snapshot of a camera that is switched off
- **THEN** the request fails as not available with a reason from the integration

#### Scenario: Integration not answering

- **WHEN** the owning integration does not answer within the snapshot timeout
- **THEN** the request fails as timed out
