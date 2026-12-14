import type { CapabilityDescriptor, CommandPayload, Device } from '../types';
import { deviceIconName } from '../components/iconMap';
import { capOf, isLight, isPlaying, isUnreachable, lightIsOn, numberOf, valueOf } from '../home/roomSummary';
import { COVER_TIMEOUT_MS, DEFAULT_TIMEOUT_MS } from './pendingStore';

// What a device looks like as a card: its value, whether a tap switches it, and which of its
// capabilities the card slides. Decided by what the capabilities mean, as everywhere else.

export interface ModelSlider {
  /** The capability whose pending value this is (the key in the pending store). */
  capabilityKey: string;
  reported: number;
  min: number;
  max: number;
  step: number;
  format: (value: number) => string;
  command: (value: number) => CommandPayload;
  timeoutMs: number;
}

export interface CardModel {
  icon: string;
  valueText: string;
  state: 'on' | 'off' | 'fixed';
  lit: boolean;
  problem: boolean;
  slider: ModelSlider | null;
  /** The command a tap sends, or null when a tap only opens the device. */
  toggle: CommandPayload | null;
}

export const percent = (value: number) => `${Math.round(value)}%`;
const degrees = (value: number) => `${value.toFixed(1)}°`;

/** True when a field of a composite capability can be commanded (all of them when undeclared). */
function fieldCommandable(cap: CapabilityDescriptor, field: string): boolean {
  if (!cap.fields) return cap.commandable;
  return cap.fields.some((f) => f.key === field && f.commandable);
}

/** The command that switches a light, composite or plain switch, on or off. */
export function lightSwitchCommand(device: Device, on: boolean): CommandPayload | null {
  const light = capOf(device, 'light');
  if (light) return fieldCommandable(light, 'on') ? { capabilityKey: light.key, value: { on } } : null;
  const sw = capOf(device, 'switch');
  return sw?.commandable ? { capabilityKey: sw.key, value: on } : null;
}

/** The brightness slider of a light, or null when it cannot be dimmed. */
export function brightnessSlider(device: Device): ModelSlider | null {
  const light = capOf(device, 'light');
  if (!light || !fieldCommandable(light, 'brightness')) return null;
  const state = device.state?.[light.key] as Record<string, unknown> | undefined;
  const field = light.fields?.find((f) => f.key === 'brightness');
  return {
    capabilityKey: light.key,
    reported: typeof state?.brightness === 'number' ? state.brightness : 0,
    min: field?.min ?? 0,
    max: field?.max ?? 100,
    step: field?.step ?? 1,
    format: percent,
    command: (value) => ({ capabilityKey: light.key, value: { brightness: value } }),
    timeoutMs: DEFAULT_TIMEOUT_MS,
  };
}

function plainSlider(cap: CapabilityDescriptor, device: Device, format: (v: number) => string, timeoutMs: number): ModelSlider | null {
  if (!cap.commandable) return null;
  const raw = device.state?.[cap.key];
  return {
    capabilityKey: cap.key,
    reported: typeof raw === 'number' ? raw : cap.min ?? 0,
    min: cap.min ?? 0,
    max: cap.max ?? 100,
    step: cap.step ?? 1,
    format,
    command: (value) => ({ capabilityKey: cap.key, value }),
    timeoutMs,
  };
}

export function coverSlider(device: Device): ModelSlider | null {
  const cap = capOf(device, 'cover.position');
  return cap ? plainSlider(cap, device, percent, COVER_TIMEOUT_MS) : null;
}

export function volumeSlider(device: Device): ModelSlider | null {
  const cap = capOf(device, 'media.volume');
  return cap ? plainSlider(cap, device, (v) => String(Math.round(v)), DEFAULT_TIMEOUT_MS) : null;
}

function switchCommand(device: Device, type: string, on: boolean): CommandPayload | null {
  const cap = capOf(device, type);
  return cap?.commandable ? { capabilityKey: cap.key, value: on } : null;
}

/** The commands that switch a device off as part of "all off"; none for covers and heating. */
export function offCommand(device: Device): CommandPayload | null {
  if (isLight(device)) return lightIsOn(device) ? lightSwitchCommand(device, false) : null;
  for (const type of ['switch', 'media.power', 'fan']) {
    if (valueOf(device, type) === true) return switchCommand(device, type, false);
  }
  return null;
}

const capitalize = (s: string) => (s ? s[0].toUpperCase() + s.slice(1) : s);

/** The first reading worth showing for a device that is not operated from its card. */
function reading(device: Device): { text: string; problem: boolean } {
  const temperature = numberOf(device, 'temperature');
  if (temperature !== null) return { text: degrees(temperature), problem: false };
  const contact = valueOf(device, 'contact');
  if (typeof contact === 'boolean') return { text: contact ? 'Closed' : 'Open', problem: !contact };
  const motion = valueOf(device, 'motion');
  if (typeof motion === 'boolean') return { text: motion ? 'Motion' : 'Clear', problem: false };
  const presence = valueOf(device, 'presence');
  if (typeof presence === 'boolean') return { text: presence ? 'Home' : 'Away', problem: false };
  const humidity = numberOf(device, 'humidity');
  if (humidity !== null) return { text: percent(humidity), problem: false };
  const power = numberOf(device, 'power');
  if (power !== null) return { text: `${Math.round(power)} W`, problem: false };
  const battery = numberOf(device, 'battery');
  if (battery !== null) return { text: percent(battery), problem: battery < 20 };
  return { text: '', problem: false };
}

export function describeDevice(device: Device): CardModel {
  const icon = deviceIconName(device);
  const base = { icon, lit: false, problem: false, slider: null, toggle: null } satisfies Partial<CardModel>;

  if (isUnreachable(device)) return { ...base, valueText: 'Unreachable', state: 'fixed' };

  if (isLight(device)) {
    const on = lightIsOn(device);
    const slider = brightnessSlider(device);
    return {
      ...base, icon: 'light', lit: on, state: on ? 'on' : 'off', slider,
      valueText: on ? (slider ? percent(slider.reported) : 'On') : 'Off',
      toggle: lightSwitchCommand(device, !on),
    };
  }

  const cover = coverSlider(device);
  if (cover) return { ...base, state: 'fixed', slider: cover, valueText: percent(cover.reported) };

  if (device.capabilities.some((c) => !!c.type && c.type.startsWith('media.'))) {
    const power = valueOf(device, 'media.power');
    const on = typeof power === 'boolean' ? power : isPlaying(device);
    const slider = volumeSlider(device);
    return {
      ...base, state: on ? 'on' : 'off', slider,
      valueText: on ? (slider ? slider.format(slider.reported) : 'On') : 'Off',
      toggle: typeof power === 'boolean' ? switchCommand(device, 'media.power', !on) : null,
    };
  }

  const target = numberOf(device, 'climate.target_temperature');
  if (target !== null) return { ...base, icon: 'climate', state: 'fixed', valueText: degrees(target) };

  const vacuum = valueOf(device, 'vacuum.state');
  if (typeof vacuum === 'string') return { ...base, state: 'fixed', valueText: capitalize(vacuum) };

  const fan = valueOf(device, 'fan');
  if (typeof fan === 'boolean') {
    return { ...base, icon: 'fan', state: fan ? 'on' : 'off', valueText: fan ? 'On' : 'Off', toggle: switchCommand(device, 'fan', !fan) };
  }

  const level = capOf(device, 'level');
  const sw = valueOf(device, 'switch');
  if (level || typeof sw === 'boolean') {
    const on = typeof sw === 'boolean' ? sw : true;
    const slider = level ? plainSlider(level, device, percent, DEFAULT_TIMEOUT_MS) : null;
    return {
      ...base, state: typeof sw === 'boolean' ? (on ? 'on' : 'off') : 'fixed', slider,
      valueText: on ? (slider ? percent(slider.reported) : 'On') : 'Off',
      toggle: typeof sw === 'boolean' ? switchCommand(device, 'switch', !on) : null,
    };
  }

  const r = reading(device);
  return { ...base, state: 'fixed', valueText: r.text, problem: r.problem };
}
