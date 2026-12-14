# Design

## Context

See proposal.md for motivation. Facts from the code:

- `CapabilityDescriptor` (`Vidar.Core/Capabilities`) has `Key`, `Label`, `Unit`, `Commandable`, `Min`, `Max`, `Options` (numeric value + label). `ValueKind` is a computed property derived from `Unit` (`Units.KindOf`), with members `Numeric`, `Boolean`, `String`.
- Descriptors are persisted inside `DeviceConfiguration` and `DiscoveredDevice` (Mongo, auto-mapped) and travel in `DeviceDiscovered` and `RegisterDeviceForPolling`.
- `light` is declared `Unit = OnOff` by Zigbee2Mqtt, Shelly, Dreo and Loxone, but its state is a dictionary (`on`, `brightness`, `color_temp`, `color_h`, `color_s`, `color_x`, `color_y`, `color_mode`). The frontend commands it with a boolean, a number (brightness) or a JSON string (`JSON.stringify({ color_temp })`), and each worker's light builder sniffs the type. Zigbee2Mqtt keeps what the light supports in metadata `light_features`.
- Loxone models colour as sibling capabilities `light_color` (text), `light_white`, `light_color_temp`.
- `power` is `Watts` (Shelly, Zigbee2Mqtt) and `OnOff` (Samsung). `mode` (Dreo fan, Loxone moods) and `climate_mode` exist because keys collide.
- `DevicesController.SendCommand` unwraps a `JsonElement` to `long`/`double`/`bool`/`string` and forwards anything; a JSON object is passed through as a `JsonElement`. `GroupsController` does the same per member; a group's capabilities are the key intersection of its members.
- `frontend/src/utils/deviceType.ts` infers the device type from capability keys and UniFi `features` metadata.
- `DataMigration.MigrateIfNeededAsync` already runs idempotent document migrations at host start, including one over capability lists.
- Unmerged branches (Onkyo, SmartThings, Tesla) emit today's descriptors.

## Goals / Non-Goals

**Goals:**
- A descriptor says what a capability means and what its value looks like, truthfully.
- No re-onboarding, no change to stored state documents, no capability key renames.
- Old descriptors (stored, or from workers built before this change) keep working unmodified.
- The host is the single place that validates commands.

**Non-Goals:**
- Card selection by type and plugin-served cards (`plugin-ui-templates`). Key-based card dispatch in `DeviceDetailPage.tsx` stays as is.
- Merging Loxone's sibling light capabilities into the composite `light`.
- Validating reported state against the descriptor.
- Replacing `object` values on the wire (`plugin-wire-contract`).

## Decisions

### D1. Descriptor shape

```csharp
public sealed class CapabilityDescriptor
{
    // existing
    public required string Key { get; init; }
    public required string Label { get; init; }
    public UnitType Unit { get; init; }
    public bool Commandable { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public IReadOnlyList<CapabilityOption>? Options { get; init; }
    // new
    public string? Type { get; init; }            // semantic type, null = not declared
    public ValueKind? Kind { get; init; }         // declared shape, null = not declared
    public double? Step { get; init; }
    public List<string>? Values { get; init; }    // Kind == Enum
    public List<CapabilityField>? Fields { get; init; } // Kind == Composite

    public ValueKind ValueKind => Kind ?? Units.KindOf(Unit);   // stays, now a fallback
}

public sealed class CapabilityField
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    public ValueKind Kind { get; init; }          // Boolean | Numeric | String | Enum only
    public UnitType Unit { get; init; }
    public bool Commandable { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Step { get; init; }
    public List<string>? Values { get; init; }
    public List<CapabilityOption>? Options { get; init; }
}

public enum ValueKind { Numeric, Boolean, String, Enum, Composite, Trigger }
```

`ValueKind` keeps its three existing members in place so stored and serialized values do not shift; `Enum`, `Composite`, `Trigger` are appended. New collection properties are `List<T>` (see the Newtonsoft type-name hazard at `LoxoneControlMapper.cs:78`). All additions are nullable, so descriptors from old workers and old Mongo documents deserialize unchanged.

*Alternative considered:* a v2 descriptor type next to the old one. Rejected: doubles every consumer and needs a real data migration.

### D2. Semantic types are strings with a well-known catalogue

`Vidar.Core/Capabilities/CapabilityTypes.cs` holds constants; anything else is legal and generic.

| Type | Typical key(s) today |
|---|---|
| `switch` | `switch`, Samsung `power`, HomeConnect `switch` |
| `light`, `light.color`, `light.white`, `light.color_temperature` | `light`, Loxone `light_color`, `light_white`, `light_color_temp` |
| `level` | `dimmer` |
| `cover.position` | `cover` |
| `temperature`, `humidity`, `illuminance`, `pressure`, `battery` | same; Loxone `brightness` (lux) → `illuminance` |
| `power`, `energy` | `power` (watts), `energy` |
| `motion`, `contact`, `presence`, `smoke`, `tamper` | same |
| `button` | `action` |
| `climate.target_temperature`, `climate.mode`, `climate.valve` | `target_temp`, `climate_mode`, `valve` |
| `fan`, `fan.speed`, `fan.mode` | Dreo/Dyson fan keys |
| `scene` | Loxone `mode` (moods) |
| `vacuum.<role>` | `vacuum.*` (key is already namespaced) |
| `media.power`, `media.playback`, `media.volume`, `media.mute`, `media.track`, `media.now_playing`, `media.source`, `media.app` | Samsung, Spotify |
| `camera.snapshot`, `update` | `camera`, `update` |
| `energy.solar_power`, `energy.grid_power`, `energy.consumption_power`, `energy.battery_power`, `energy.battery_level`, `energy.autarky`, `energy.self_consumption` | E3/DC keys |
| `weather.<quantity>` | Ecowitt keys without a plain sensor type |
| `generic` | everything else |

Strings rather than an enum because a worker built after the host must be able to introduce a type without breaking deserialization on the host, and because plugins are meant to extend the vocabulary.

### D3. Device class

`DeviceClasses` constants: `light`, `switch`, `cover`, `sensor`, `motion_sensor`, `contact_sensor`, `remote`, `presence`, `power_meter`, `climate`, `fan`, `vacuum`, `tv`, `media_player`, `printer`, `camera`, `appliance`, `energy_system`, `weather_station`, `network_switch`, `network_router`, `network_access_point`, `unknown`.

- `DeviceDiscovered` gains `string? DeviceClass = null`; `PluginActorBase.Discover` gains an optional `deviceClass` parameter.
- `DiscoveredDevice` and `DeviceConfiguration` gain `string? DeviceClass`; the API always returns a non-null class.
- `DeviceClassInference.Infer(capabilities, metadata)` in Core is a port of `deriveDeviceType` expressed over capability *types* (plus the UniFi `features` metadata rule), extended with `climate` (has `climate.target_temperature`), `vacuum` (any `vacuum.*`), `fan`, `media_player` (any `media.*`), `camera`, `energy_system` (any `energy.*` power type), `weather_station`.

### D4. Upgrade of undeclared descriptors

`CapabilityUpgrade.Upgrade(descriptor)` in Core returns the descriptor with gaps filled, never touching declared values:

- `Type` null → lookup by `(Key, unit family)` in a table built from the "typical key" column above; `power` resolves by unit (`OnOff` → `switch`, otherwise `power`); keys starting with `vacuum.` map to themselves; otherwise `generic`.
- `Kind` null → `Unit == Action` → `Trigger`; `Options` present → `Numeric`; else `Units.KindOf(Unit)`.
- Type `light` with `Fields` null → `Kind = Composite`, fields `on` (Boolean, commandable when the descriptor is) and `brightness` (Numeric, Percent, 0–100, commandable when the descriptor is). This matches what every existing light accepts today and means Shelly needs no descriptor edit.

Applied in three places:

1. `DiscoveryManagerActor` on `DeviceDiscovered`, before persisting and before the configured-device sync. `CapabilitiesSignature` is extended with `Type`, `Kind`, `Step`, `Values` and `Fields`.
2. `DataMigration`: a new idempotent pass over `devices` and `discovered_devices` that upgrades descriptors and fills `DeviceClass` where missing. Unlike the existing BSON-level passes it loads typed documents through the repositories, since the upgrade logic lives in Core.
3. Nowhere else: API responses and validation read what is stored.

*Alternative considered:* upgrade on read in every controller. Rejected: several read paths, and validation would see different descriptors than the UI.

### D5. Command validation

Pure function in Core so it is unit-testable and reusable:

```csharp
public static class CommandValidator
{
    public static CommandCheck Check(IReadOnlyList<CapabilityDescriptor> caps, string key, object? value);
}
public sealed record CommandCheck(bool Ok, string? Code, string? Message, object? Normalized);
```

Codes: `unknown_capability`, `not_commandable`, `wrong_type`, `out_of_range`, `not_an_option`, `unknown_field`, `field_not_commandable`, `empty_composite`.

`Normalized` is what gets forwarded: numbers stay `long`/`double` as today, a trigger becomes `true`, a composite becomes a flat `Dictionary<string, object>` of primitives. Composite fields never nest; see D6 for how colour is expressed as flat fields.

`DevicesController.SendCommand`: convert the body value (`JsonElement` → primitive or dictionary), run `Check`, return `400 { code, message, capabilityKey }` on failure before the twin is told, so nothing reaches command history. `GroupsController`: check per member, forward to accepting members, `400` with the first reason only if none accepts.

Mode: environment variable `VIDAR_COMMAND_VALIDATION` = `enforce` (default) or `warn`. In `warn`, a failing command is logged at warning level and forwarded with the *original* value. Documented in `docker-compose.yml` as a commented line on `vidar-host`.

### D6. Light becomes a declared composite, commanded by object

Fields, declared only when supported: `on` (Boolean), `brightness` (Numeric, Percent, 0–100), `color_temp` (Numeric, with the device's range when known), `color_h` (0–360), `color_s` (0–100), read-only `color_x`, `color_y`, `color_mode` (String). These are exactly the state keys the mappers already produce, so state documents do not change.

- Zigbee2Mqtt: `ExposesMapper` builds `Fields` from the light's `features` (the data it already extracts for `light_features` metadata).
- Dreo: `DreoModelRegistry` declares fields per model.
- Loxone: composite `light` gets `on` + `brightness` (via D4 default or explicit); siblings get types `light.color`, `light.white`, `light.color_temperature` and stay separate capabilities.
- Shelly: D4 default.
- Every worker that handles a `light` command accepts `Dictionary<string, object>` with those field keys. The existing boolean/number/JSON-string branches may stay as dead-tolerant code; they are no longer reachable through the API.
- Frontend sends `{ on }`, `{ brightness }`, `{ color_temp }`, `{ color_h, color_s }`. Today's `{ color: { hue, saturation } }` JSON string becomes the flat pair, so composite fields never nest.

*Alternative considered:* keep the scalar shorthand (`true` → `on`). Rejected: it is the ambiguity this change removes, and only the bundled frontend sends it.

### D7. Explicit declarations per worker

Inference covers plain sensors and switches. Workers declare explicitly where it cannot:

- Samsung: `power` → `media.power`; volume/mute/app/keys → `media.*`; class `tv`.
- Spotify: `media.*`; `zone` → `Kind = Enum` is not possible (zones are dynamic), stays text with type `media.source`; class `media_player`.
- Bambu: class `printer`; targets and fan keep generic types with correct kinds.
- Roborock: class `vacuum` (types follow from keys).
- Dreo, Dyson: `fan`, `fan.speed`, `fan.mode`; class `fan`.
- Loxone: `scene` for moods, climate types, class per control type.
- HomeConnect: `operationState` → `Kind = Enum` with its known values; class `appliance`.
- UniFi: class from the existing `features` metadata; camera → `camera.snapshot`, class `camera`.
- E3dc: `energy.*`; class `energy_system`. Ecowitt: sensor and `weather.*` types; class `weather_station`.

Custom cards send commands by key. Every key a card sends must exist as a commandable capability on that device, or validation would break the card. This is checked per card (tasks 3.x) before enforcement is relied on, and `warn` mode exists as the live safety net.

### D8. Listing by meaning

`GET /api/devices` gains optional query parameters `capabilityType`, `deviceClass`, `roomId`, combined with AND. Filtering happens in memory over the already-loaded device list, as the controller does today.

### D9. Frontend

- `types/index.ts`: `CapabilityDescriptor` gains `type`, `valueKind` (now six members), `step`, `values`, `fields`; `Device` and `DiscoveredDevice` gain `deviceClass`.
- `utils/deviceType.ts`: `deriveDeviceType` is replaced by a label/icon lookup keyed by `deviceClass`, falling back to the class string.
- `DeviceDetailPage.tsx` generic renderer: switch on `valueKind` instead of unit tests; add the enum picker (`EnumPicker` generalised to string values), the text input with send, and field-wise read-only rendering for composites without a card. The light card reads `fields` to decide which controls to show (replacing the `!== undefined` state sniffing) and sends objects.
- `DeviceRow.tsx`, `GroupDetailPage.tsx`: light commands as objects.
- Command errors: `sendCommand` already throws on non-2xx; the detail page and row catch it, show the message next to the control and drop the optimistic override.

## Risks / Trade-offs

- [Enforced validation rejects a command that works today because a descriptor is incomplete] → per-card key audit and builder tests in this change; `VIDAR_COMMAND_VALIDATION=warn` forwards and logs; the live check runs once in `warn` to collect violations, then in `enforce`.
- [Inference assigns a wrong type to an unusual legacy key] → wrong only until the worker declares it; unknown keys become `generic`, never a wrong well-known type. The table is unit-tested key by key.
- [`DiscoveryManagerActor` re-syncs every configured device once because signatures now include new fields] → expected, one write per device at first rediscovery.
- [Parallel `plugin-manifest` work moves the Shelly probe and edits every bridge actor] → this change does not touch Shelly descriptors or the manifest overrides; conflicts are limited to adjacent edits in bridge files and `types/index.ts`.
- [Automations or scripts outside the frontend send bare booleans to `light`] → none are known; the rejection message says an object of fields is expected.
- [Group with members of differing fields] → per-member validation skips non-supporting members silently; the response stays `202`.

## Migration Plan

1. Core: descriptor fields, catalogue, upgrade, inference, validator (additive).
2. Host: upgrade on discovery, startup migration, API fields and filters, validation in `warn` by default during development.
3. Workers: explicit declarations and object-accepting light builders.
4. Frontend: object commands and new controls.
5. Switch the default to `enforce`.
6. Full-stack rebuild. First start upgrades stored descriptors in place; state documents are untouched.

Rollback: revert and rebuild. Upgraded descriptors carry extra fields older code ignores; `DeviceClass` likewise.

## Open Questions

- Exact colour-temperature unit and range per integration (mired vs kelvin) are taken from what each mapper reports today and recorded per worker during implementation; a unified unit is left to the later light-merging change.
