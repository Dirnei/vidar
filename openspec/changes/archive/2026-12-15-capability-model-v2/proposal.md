# Proposal

## Why

A capability today is a key, a label, a unit and a range. What it *means* lives only in the key string, which the frontend matches by hand (`light`, `cover`, `vacuum.state`, `target_temp`) and which is not even unique: `power` is watts on a Shelly and on/off on a Samsung TV. Descriptors also misdescribe their values (`light` is declared `OnOff` but its state is an object and its command is a boolean, a number or a JSON string), and the host forwards any command key and value unchecked. Without a machine-readable meaning and shape, neither the UI nor the future decision engine can work from capabilities alone. This is the first change of Track B; `plugin-ui-templates` builds on it.

## What Changes

- Every capability gets a **semantic type** (an open, namespaced string such as `light`, `cover.position`, `climate.target_temperature`, `media.volume`, `vacuum.state`); unknown types are allowed and treated as generic.
- Every capability declares its **value shape** explicitly: boolean, number, text, enum (string choices), composite (named fields, each with its own shape, unit, range and commandable flag) or trigger. The value kind is no longer derived from the unit.
- Every device gets a **device class** (`light`, `cover`, `climate`, `vacuum`, `tv`, `printer`, `sensor`, …), declared by the plugin or inferred by the platform from its capability types.
- Descriptors that predate this change (persisted devices, plugins on unmerged branches) are **upgraded automatically** from well-known keys and units, so nothing has to be re-onboarded.
- The host **validates commands** against the descriptor: unknown capability, non-commandable capability, wrong shape, out-of-range number, unknown choice or unknown composite field are rejected with a reason. A `warn` mode forwards and logs instead of rejecting.
- **BREAKING** (HTTP API): commands to composite capabilities take a JSON object of fields (`{"on": true}`, `{"brightness": 40}`, `{"color": {...}}`). The bare boolean/number and JSON-in-a-string forms for `light` are removed; the frontend is updated in the same change.
- Devices can be listed by capability type and device class.
- Frontend: generic controls for string enums and commandable text; device type comes from the device class instead of key heuristics.

Out of scope: choosing device cards by type and plugin-served cards (`plugin-ui-templates`); unifying Loxone's flat `light_color`/`light_white`/`light_color_temp` siblings with the nested light fields used elsewhere (both become describable here, merging them is a later change); validating reported state; renaming capability keys.

## Capabilities

### New Capabilities
- `platform/capability-model`: what a capability descriptor and a device class express, and how descriptors from before this model are upgraded.
- `platform/command-validation`: how the platform checks a command against the capability it targets before it reaches a plugin.
- `frontend/capability-controls`: how the frontend derives generic controls and device type from descriptors.

### Modified Capabilities

None.

## Impact

- `src/Vidar.Core/Capabilities`: `CapabilityDescriptor` extended, new `CapabilityField`, `CapabilityTypes`, `DeviceClasses`, `CapabilityUpgrade`, `CommandValidator`; `ValueKind` gains members and becomes declared rather than computed.
- `src/Vidar.Core/Messages/DeviceDiscovered.cs`, `Model/DeviceConfiguration.cs`, `Model/DiscoveredDevice.cs`: optional device class.
- `src/Vidar.Host`: `DiscoveryManagerActor` (upgrade on discovery, signature), `DataMigration` (one-time upgrade of stored descriptors), `DevicesController` and `GroupsController` (validation, object values, listing filters), DTOs.
- Workers: Zigbee2Mqtt, Dreo, Loxone, Samsung, Spotify, Bambu, Roborock, Dyson, HomeConnect, UniFi, E3dc, Ecowitt declare types, shapes and device class where inference is not enough; the four light command builders accept an object.
- `frontend`: `types/index.ts`, `utils/deviceType.ts`, `DeviceRow.tsx`, `DeviceDetailPage.tsx`, `GroupDetailPage.tsx`, `EnumPicker.tsx`, the custom cards where they send commands.
- Parallel work: runs alongside `plugin-manifest`. Shelly needs no descriptor edits here (inference covers it), which avoids colliding with that change's move of the Shelly probe. Overlaps are limited to `frontend/src/types/index.ts` and bridge actor files and are resolved by rebase.
- Unmerged integration branches (Onkyo, SmartThings, Tesla, Bambu worktree) keep working through the automatic upgrade.
