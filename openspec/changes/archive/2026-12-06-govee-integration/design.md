# Design

## Context

See proposal.md for motivation. The host is vendor-neutral; a new integration is a worker with a manifest, actions and capability descriptors, and needs no host or frontend code. The nearest existing worker is `Vidar.Communication.Samsung` (native, local, add-by-address, no sidecar).

## What the lamps do (verified on a real H60B0, Wi-Fi firmware 1.06.24, from the Docker host)

Local protocol, JSON over UDP, no authentication. Every message is `{"msg":{"cmd":<name>,"data":{...}}}`.

| Message | Sent to | Answer |
| --- | --- | --- |
| `scan`, data `{"account_topic":"reserve"}` | lamp address port 4001 (unicast works; multicast `239.255.255.250:4001` is the documented form) | to the **sender's address, port 4002**: `{"ip","device":"15:9F:CA:54:01:C6:5A:7E","sku":"H60B0","bleVersionHard","bleVersionSoft","wifiVersionHard","wifiVersionSoft"}` |
| `devStatus`, data `{}` | lamp port 4003 | to sender port 4002: `{"onOff":1,"brightness":21,"color":{"r":255,"g":178,"b":54},"colorTemInKelvin":0}` |
| `ptReal`, data `{"command":[<base64>]}` | lamp port 4003 | none. Carries a 20-byte Bluetooth packet (19 bytes zero-padded plus XOR checksum). `33 04 <brightness>` changed the brightness, so raw packets are honoured. |
| `turn` `{"value":0|1}`, `brightness` `{"value":1..100}`, `colorwc` `{"color":{"r","g","b"},"colorTemInKelvin":n}` | lamp port 4003 | none. Verified: each was reflected by `devStatus` one second later. Colour is set with `colorTemInKelvin: 0`; a colour temperature with `color` 0/0/0 and e.g. `colorTemInKelvin: 4000`, after which the status reports colour 0/0/0 and 4000. `turn 0` keeps brightness and colour in the status. |

The lamp's source port differs per answer (62601, 62602). From a container on the compose network with `4002:4002/udp` published (verified), both answers arrive, but their sender address is the Docker gateway (`172.22.0.1`), not the lamp. A `devStatus` answer carries no lamp id, so it cannot be attributed by its content or its sender; see D2. A lamp only answers when "LAN Control" is switched on for it in the Govee app.

Cloud API, `https://openapi.api.govee.com/router/api/v1`, header `Govee-API-Key`:

| Call | Result |
| --- | --- |
| `GET /user/devices` | per device: `sku`, `device` (same id as the local scan), `deviceName`, `type` (`devices.types.light`), `capabilities` with `type`, `instance`, `parameters` |
| `POST /device/state` `{requestId, payload:{sku, device}}` | `payload.capabilities[]` with `state.value`: `online`, `powerSwitch`, `brightness`, `colorRgb` (integer), `colorTemperatureK`, toggles as 0/1; segment and scene values are empty strings |
| `POST /device/control` `{requestId, payload:{sku, device, capability:{type, instance, value}}}` | `code 200`, `capability.state.status: "success"` |
| `POST /device/scenes`, `POST /device/diy-scenes` | options with `name` and `value`; H60B0: 113 scenes, 0 DIY scenes |

H60B0 capabilities: `powerSwitch`, `brightness` 1..100, `colorRgb`, `colorTemperatureK` 2700..6500, `segmentedBrightness` and `segmentedColorRgb` (segments 0..7), `lightScene`, `diyScene`, `snapshot` (none saved), `musicMode`, toggles `dreamViewToggle`, `rippleLightToggle`, `sideLightToggle`, `bottomLightToggle`. The other account lamps (H6199, H6076) have `gradientToggle` and 15 segments.

Verified additionally: successful cloud answers carry no rate-limit headers. A scene is activated with capability type `devices.capabilities.dynamic_scene`, instance `lightScene` and the option's value object (`{"paramId":27868,"id":17706}` for "Forest"); the answer is `code 200`. The active scene cannot be read back: `lightScene` stays an empty string in the cloud state and the local status keeps reporting the last plain colour.

Observed on the H60B0: at most two of the three lights are on at once. Switching the bottom light on turned the ripple light off; switching the bottom light off again did not turn ripple back on. The cloud state showed the change 3 s after the command.

Two known segment packets sent through `ptReal` (`33 05 15 01 ...` and `33 05 0b ...`) had no visible effect on this model.

## Goals / Non-Goals

**Goals:**

- Everyday control and state without the internet for lamps with local control.
- One device per lamp regardless of how it was found; the two routes are an internal matter.
- Capabilities derived from what the account declares for a model, so other Govee lights work without per-model code.

**Non-Goals:**

- Segments, music mode, DIY scenes, ripple speed (see Open Questions).
- A model table for functions that only exist as undocumented raw packets.
- Push updates from Govee's cloud event channel.

## Decisions

### D1: Native worker, no sidecar

`src/Vidar.Communication.Govee`, cluster role and id `govee`, default port 4071 (4066, 4067, 4069 and 4070 are taken by integrations on unmerged branches), bridge actor `govee-bridge`, one child actor per lamp. The protocol is one UDP socket and four HTTPS calls; a sidecar such as govee2mqtt would add a second configuration and its own device model for no gain.

### D2: One UDP socket, one question at a time, port 4002 published

One socket bound to `0.0.0.0:4002` is used for sending and receiving, and `docker-compose.yml` publishes `4002:4002/udp` (verified to deliver the answers). Because an answer's sender address is the Docker gateway and a status answer names no lamp, the socket component asks one lamp at a time: it drops datagrams left over from earlier, sends the request, and takes the next datagram of the expected `cmd` within 1.5 s as that lamp's answer. Scan answers are additionally checked against their `ip` and `device` fields, so the address sweep (D4) can send many scans and collect answers freely; only `devStatus` is serialized. With a few lamps polled every 10 s the queue is never long. Commands (`turn`, `brightness`, `colorwc`) have no answer and are sent without waiting.

Alternative considered: `network_mode: host`, which keeps the real sender address but is unreliable on Docker Desktop for Windows and takes the worker out of the compose network.

### D3: Identity is the lamp's id

Native id = the `device` value (`15:9F:CA:54:01:C6:5A:7E`), identical in the local scan and the cloud list, so both routes meet on one device. Model (`sku`) and firmware go into device metadata. The address is a device setting `host`, filled by add-by-address or by the search, editable by the user.

### D4: Three ways in, one device

- **Add by address** (manifest action of kind AddDevice, field `host`): unicast `scan`, 3 s timeout, two attempts; answer yields id and model; the device is announced through the discovery manager and accepted directly, as the Samsung worker does. Name: the account's name when a key is present, otherwise "Govee <sku>".
- **Account** (settings field `apiKey`, secret): on save and every 6 hours `GET /user/devices`; entries with `type` `devices.types.light` are announced as discovered devices with their names. A General action "Refresh devices" does the same on demand.
- **Search** (settings field `scanRanges`, comma-separated CIDR, each at most /22): every 10 minutes a unicast `scan` to every address of each range, paced at 5 ms per packet. Learned addresses are kept in a plugin-owned settings key `addresses` (JSON object lamp id → address, stored with SaveSettings) and a lamp not yet known is announced as discovered. A non-empty device setting `host` wins over a learned address. Unicast sweep because multicast does not leave the compose bridge network.

### D5: Route per command

| Capability | Address known | No address, key present |
| --- | --- | --- |
| on/off, brightness, colour, colour temperature | local `turn` / `brightness` / `colorwc` | cloud `powerSwitch` / `brightness` / `colorRgb` / `colorTemperatureK` |
| a lamp's separate lights, scenes, snapshots | cloud | cloud |

A local command is fire-and-forget on the wire, so success is confirmed by a `devStatus` 400 ms later; if two polls in a row go unanswered the lamp is unreachable and, with a key present, the command is retried once through the cloud. No route: the command fails with "no address and no API key".

### D6: Capabilities

- `light` (type `light`, composite `on` boolean + `brightness` 1..100), `light_color` (type `light.color`, text `#rrggbb`), `light_color_temp` (type `light.color_temperature`, range from the account's declaration, 2700..6500 when unknown). Same keys and shapes as the Loxone and Zigbee lights, so the built-in light card applies. Device class `light`.
- Every cloud capability of type `devices.capabilities.toggle` except `dreamViewToggle` becomes a `switch` capability: key from the instance in snake case without the `Toggle` suffix (`ripple_light`, `side_light`, `bottom_light`, `gradient`), label from the same words. `dreamViewToggle` is left out because it belongs to the TV-backlight mode, not to lighting.
- `scene` and `snapshot` (type `scene`, kind Enum, values = names): the worker keeps name → cloud value per device, loaded with the device list and on "Refresh devices". A capability with no entries is not declared. The lamp does not report its active scene, so the state is the scene Vidar activated last and is cleared when a colour, a colour temperature or another scene or snapshot is set through Vidar, or when the polled colour or colour temperature changes.

Colour temperature 0 from the lamp means "colour mode"; then `light_color_temp` is not reported and `light_color` is. A non-zero temperature reports `light_color_temp` only.

### D7: Polling and the request budget

- Local: `devStatus` every 10 s per lamp with an address, and 400 ms after each local command. Unreachable after 3 unanswered polls; then every 30 s.
- Cloud state for lamps with an address: only the toggles are taken from it, every 10 minutes and 3 s after each cloud command.
- Cloud state for lamps without an address: everything, every 60 s.
- A counter per day (UTC) of all cloud requests, persisted with SaveSettings so a restart does not reset it. At 8,000 of the assumed 10,000 per day, background polling stops until midnight UTC and the status detail says so; commands continue. Three local lamps use about 450 requests a day; one cloud-only lamp about 1,440.

The limit of 10,000 a day is from Govee's published terms, from memory; real answers carry no rate-limit headers, so it could not be confirmed. The threshold is therefore a constant that is easy to change, and an HTTP 429 at any count is treated as "limit reached" for the rest of the day.

### D8: Health and status

Application status detail: "3 lamps, 2 local, account connected" or the reason for an error (key rejected, limit reached). Device health uses the existing reachability reporting: local lamp by answered polls, cloud-only lamp by the cloud's `online` value.

## Risks / Trade-offs

- [Answers to port 4002 do not reach the container through the published port] → task 1.2 checks it first; fallback `network_mode: host` or, last, cloud-only.
- [Another program on the Docker host already uses UDP 4002] → the port cannot be changed, because the lamp always answers to 4002; the worker reports the bind failure on the application card and works through the account only.
- [`turn`, `brightness`, `colorwc` behave differently than documented on some model] → verified on the H60B0 in task 1.1; a lamp that ignores a local command is caught by the confirming `devStatus` and retried through the cloud.
- [The lamp changes other lights on a switch command] → state is always re-read after a cloud command (D7), never assumed.
- [The API key is an account-wide secret] → stored as a secret settings field like other integrations' tokens; never logged.
- [Local protocol without authentication] → accepted; it is how the lamps work.

## As built

Deviations from the decisions above, found while building and during the live check on the H60B0:

- Add by address offers the lamp in the discovered list like every other worker; the user accepts it (D4 said it was accepted directly). The action answers with the real outcome within 6 s instead of `pending`.
- Add by address stores the address only in `addresses`. The device setting `host` is a manual override and is never filled by the worker, because a filled override would stop the search from following the lamp (D3 said it was filled).
- `DeviceCommand` has no reply, so "fails with a reason" is: the command is not sent, the device is reported unhealthy with "no address and no API key", and the failure is logged.
- The confirming poll looks twice (400 ms, then 600 ms later) before repeating a command through the account. Two unanswered confirming polls mark the lamp unreachable at once.
- A brightness command switches on a lamp that is off; `on: false` wins over a brightness in the same command.
- Lamps with an address and no separate lights never poll the account. The periodic account refresh counts as background; saving the key, start-up and "Refresh devices" count as commands.
- A 429 stops background requests until midnight UTC in memory only. A rejected key is not used again until the key changes or "Refresh devices" is run.
- Accepted lamps are not re-announced while a key is set but the account has not been read, so a start without internet does not take the lights and scenes away.
- The mode the lamp is not in (colour or colour temperature) is reported as no value, so a stored value from the earlier mode does not linger. Found in the live check.
- Separate lights are never shown optimistically; the card changes when the account is re-read 3 s after the command.

Verified live: add by address, the three account lamps offered with their names, the H60B0 as one device with local address and account capabilities, on/off, brightness, colour, colour temperature, side light on (the lamp turned the bottom light off and Vidar showed it), scene "Forest", a change made outside Vidar picked up by polling, and with a rejected key: status error on the card while local control kept working.

Not verified live: snapshots (none exist on the account), the request limit being reached, a lamp changing its address, and the H6199 and H6076 (offered, not accepted).

## Open Questions

- Which packets set a single segment or the ripple speed on the H60B0. Finding them needs a recording of the Govee app's Bluetooth traffic; they would be added as local raw commands in a later change.
- Which light the H60B0 turns off when a third is switched on (fixed or oldest). It does not affect the design, because state is re-read.
- Whether the H6199 and H6076 have local control enabled; they work through the account either way.
