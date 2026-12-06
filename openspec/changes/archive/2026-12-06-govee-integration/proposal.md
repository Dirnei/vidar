# Proposal

## Why

The household has Govee lamps (an Uplighter Floor Lamp H60B0, a Floor Lamp Basic H6076 and an H6199) that Vidar cannot see or control. They speak Matter, but Vidar has no Matter support, and the lamps offer two simpler routes that were verified against the real H60B0: a local UDP protocol for everyday control and Govee's cloud API for what the local protocol lacks.

## What Changes

- A new integration "Govee" with its own worker, following the onboarding convention.
- Lamps are controlled locally where the lamp allows it: on/off, brightness, colour and colour temperature, with state read by polling the lamp.
- With an optional Govee API key, the account's devices are offered for onboarding with their names, and functions the local protocol lacks become available: the separately switchable lights of a lamp (ripple, side and bottom light on the H60B0), scenes and saved snapshots.
- A lamp works with only an address (local only), with only the API key (cloud only), or with both (local first, cloud for the extras).
- The worker finds lamps on configured network ranges and keeps following a lamp whose address changes.
- A lamp that restricts how many of its lights are on at once (the H60B0 allows two of three) is shown as the lamp reports it after each command.

Out of scope: per-segment colour and brightness, music mode, DIY scenes, ripple speed, Matter, Bluetooth, non-light Govee devices.

## Capabilities

### New Capabilities

- `integrations/govee`: what Vidar offers for Govee lamps: onboarding by address and by account, local and cloud control and which one is used when, state reporting, sub-lights, scenes, and behaviour when a route is unavailable.

### Modified Capabilities

None.

## Impact

- New project `src/Vidar.Communication.Govee` with tests in `tests/Vidar.Communication.Govee.Tests`, added to `Vidar.slnx`.
- `docker-compose.yml`: new service `vidar-comm-govee` (cluster port 4071) with UDP port 4002 published, because lamps answer to that port on the sender's address.
- Outbound HTTPS to `openapi.api.govee.com` when an API key is set; the account has a daily request limit.
- No host or frontend code: manifest, actions and capability-driven cards cover it.
- The local protocol has no authentication; anything on the network can control the lamps. That is a property of the lamps, not something this change adds.
