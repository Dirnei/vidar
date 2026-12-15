import type { CapabilityDescriptor, Device, PluginManifest, PluginUiCard } from '../types';

// Decides what to draw for a device, from what the device IS — never from the name of its
// integration or the key of a capability. The order is fixed:
//   1. a card the device's own integration delivers and declares for this device,
//   2. a built-in card matching the device's capability types,
//   3. the generic capability controls.

/** The first capability of the given semantic type; its `key` is what to read and command. */
export function byType(device: Pick<Device, 'capabilities'>, type: string): CapabilityDescriptor | undefined {
  return device.capabilities.find((c) => c.type === type);
}

function hasType(device: Device, type: string): boolean {
  return device.capabilities.some((c) => c.type === type);
}

function hasTypePrefix(device: Device, prefix: string): boolean {
  return device.capabilities.some((c) => !!c.type && c.type.startsWith(prefix));
}

export type BuiltinCardId = 'vacuum' | 'climate' | 'media-player' | 'calendar';

export type CardSelection =
  | { kind: 'plugin'; card: PluginUiCard }
  | { kind: 'builtin'; id: BuiltinCardId }
  | { kind: 'generic' };

// The capability types each built-in whole-device card presents. A trailing dot means "every
// type with this prefix".
export const VACUUM_PREFIX = 'vacuum.';
export const CALENDAR_PREFIX = 'calendar.';
export const CLIMATE_TYPES = ['temperature', 'climate.target_temperature', 'climate.mode', 'climate.valve'];
export const MEDIA_PLAYER_TYPES = [
  'media.power', 'media.playback', 'media.volume', 'media.mute',
  'media.track', 'media.now_playing', 'media.source',
];

function pluginCardMatches(card: PluginUiCard, device: Device): boolean {
  const hasClass = !!card.deviceClass;
  const hasTypes = !!card.capabilityTypes && card.capabilityTypes.length > 0;
  if (!hasClass && !hasTypes) return true;
  if (hasClass && card.deviceClass === device.deviceClass) return true;
  return hasTypes && card.capabilityTypes!.every((t) => hasType(device, t));
}

export function selectCard(device: Device, manifests: Record<string, PluginManifest>): CardSelection {
  // A card declaration only ever applies to devices of the integration that declared it.
  const cards = manifests[device.communicationType]?.ui?.cards ?? [];
  const pluginCard = cards.find((card) => pluginCardMatches(card, device));
  if (pluginCard) return { kind: 'plugin', card: pluginCard };

  if (hasTypePrefix(device, VACUUM_PREFIX)) return { kind: 'builtin', id: 'vacuum' };
  if (hasTypePrefix(device, CALENDAR_PREFIX)) return { kind: 'builtin', id: 'calendar' };
  if (hasType(device, 'climate.target_temperature')) return { kind: 'builtin', id: 'climate' };
  if (hasType(device, 'media.playback') || hasType(device, 'media.volume')) return { kind: 'builtin', id: 'media-player' };

  return { kind: 'generic' };
}

/**
 * The keys of the capabilities a selected card presents itself. Every other capability of the
 * device is drawn with the generic controls beneath the card.
 */
export function coveredKeys(selection: CardSelection, device: Device): Set<string> {
  const keys = new Set<string>();
  const addFirstOfEach = (types: string[]) => {
    // A built-in card binds to the first capability of each type; a second one stays visible.
    for (const type of types) {
      const cap = byType(device, type);
      if (cap) keys.add(cap.key);
    }
  };

  if (selection.kind === 'plugin') {
    const { card } = selection;
    for (const cap of device.capabilities) {
      if (card.coversAll || (!!cap.type && (card.covers ?? []).includes(cap.type))) keys.add(cap.key);
    }
  } else if (selection.kind === 'builtin') {
    if (selection.id === 'vacuum' || selection.id === 'calendar') {
      // These cards present everything of their kind the device has.
      const prefix = selection.id === 'vacuum' ? VACUUM_PREFIX : CALENDAR_PREFIX;
      for (const cap of device.capabilities) {
        if (cap.type?.startsWith(prefix)) keys.add(cap.key);
      }
    } else if (selection.id === 'climate') {
      addFirstOfEach(CLIMATE_TYPES);
    } else {
      addFirstOfEach(MEDIA_PLAYER_TYPES);
    }
  }
  return keys;
}

// --- Per-capability rich cards -------------------------------------------------------------

export type CapabilityCardId = 'light' | 'cover';

/** The flat siblings some lights declare next to the composite `light`; drawn inside its card. */
export const LIGHT_SIBLING_TYPES = ['light.color', 'light.white', 'light.color_temperature'];

/** The built-in rich card for one capability, by its semantic type; null for the generic control. */
export function selectCapabilityCard(cap: CapabilityDescriptor): CapabilityCardId | null {
  if (cap.type === 'light') return 'light';
  if (cap.type === 'cover.position') return 'cover';
  return null;
}

/** True for a light's sibling capability that the device's light card already presents. */
export function isFoldedIntoLight(cap: CapabilityDescriptor, device: Device): boolean {
  return !!cap.type && LIGHT_SIBLING_TYPES.includes(cap.type) && hasType(device, 'light');
}
