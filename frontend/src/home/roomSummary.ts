import type { CapabilityDescriptor, Device } from '../types';

// What a room tile and the room control know about a room. Everything here is read from what a
// capability means (its semantic type), never from the name of an integration or a capability
// key, so a device of a new integration is summarized correctly without a change in this file.

export type RunningKind = 'media' | 'vacuum' | 'fan';
export type ProblemKind = 'contact' | 'unreachable';

export interface RoomSummary {
  /** Mean of the room's temperature sources, to one decimal; null when the room has none. */
  temperature: number | null;
  /** True while a device of the room reports that it is calling for heat. */
  heating: boolean;
  lightsOn: number;
  hasLights: boolean;
  running: RunningKind[];
  problems: ProblemKind[];
}

export function capOf(device: Pick<Device, 'capabilities'>, type: string): CapabilityDescriptor | undefined {
  return device.capabilities.find((c) => c.type === type);
}

export function valueOf(device: Device, type: string): unknown {
  const cap = capOf(device, type);
  return cap ? device.state?.[cap.key] : undefined;
}

export function numberOf(device: Device, type: string): number | null {
  const v = valueOf(device, type);
  return typeof v === 'number' && Number.isFinite(v) ? v : null;
}

/** Effective health, joined with the owning integration server-side; legacy flag as fallback. */
export function isUnreachable(device: Device): boolean {
  return (device.health ?? (device.online === false ? 'unreachable' : 'online')) === 'unreachable';
}

/** A light is a composite `light`, or a plain switch the platform classifies as a light. */
export function isLight(device: Device): boolean {
  return !!capOf(device, 'light') || (device.deviceClass === 'light' && !!capOf(device, 'switch'));
}

export function lightIsOn(device: Device): boolean {
  const light = capOf(device, 'light');
  if (light) return (device.state?.[light.key] as Record<string, unknown> | undefined)?.on === true;
  return valueOf(device, 'switch') === true;
}

/** Brightness of a light in percent, or null when the light cannot be dimmed or reports none. */
export function brightnessOf(device: Device): number | null {
  const light = capOf(device, 'light');
  if (!light) return null;
  const b = (device.state?.[light.key] as Record<string, unknown> | undefined)?.brightness;
  return typeof b === 'number' ? b : null;
}

export function isWeatherDevice(device: Pick<Device, 'capabilities'>): boolean {
  return device.capabilities.some((c) => !!c.type && c.type.startsWith('weather.'));
}

export function isPlaying(device: Device): boolean {
  const v = valueOf(device, 'media.playback');
  return v === true || (typeof v === 'string' && v.toLowerCase() === 'playing');
}

function isCleaning(device: Device): boolean {
  const v = valueOf(device, 'vacuum.state');
  return typeof v === 'string' && v.toLowerCase() === 'cleaning';
}

export function summarizeRoom(devices: Device[]): RoomSummary {
  const temperatures: number[] = [];
  const running = new Set<RunningKind>();
  const problems = new Set<ProblemKind>();
  let heating = false;
  let lightsOn = 0;
  let hasLights = false;

  for (const device of devices) {
    if (isLight(device)) hasLights = true;

    // A device that cannot be reached has only stale values: it counts as a problem and
    // contributes nothing else.
    if (isUnreachable(device)) {
      problems.add('unreachable');
      continue;
    }

    // A weather station measures outdoors: its temperature is the outdoor one, not the room's.
    const temperature = isWeatherDevice(device) ? null : numberOf(device, 'temperature');
    if (temperature !== null) temperatures.push(temperature);

    if (isLight(device) && lightIsOn(device)) lightsOn++;
    if (isPlaying(device)) running.add('media');
    if (isCleaning(device)) running.add('vacuum');
    if (valueOf(device, 'fan') === true) running.add('fan');
    if (valueOf(device, 'climate.heating') === true) heating = true;
    // A contact reports true while closed; only an explicit false is "open".
    if (valueOf(device, 'contact') === false) problems.add('contact');
  }

  const mean = temperatures.length
    ? Math.round((temperatures.reduce((a, b) => a + b, 0) / temperatures.length) * 10) / 10
    : null;

  return {
    temperature: mean,
    heating,
    lightsOn,
    hasLights,
    running: [...running],
    problems: [...problems],
  };
}

/** The outdoor temperature: that of the first reachable weather device, or null without one. */
export function outdoorTemperature(devices: Device[]): number | null {
  for (const device of devices) {
    if (isUnreachable(device)) continue;
    if (!isWeatherDevice(device)) continue;
    const temperature = numberOf(device, 'temperature');
    if (temperature !== null) return temperature;
  }
  return null;
}
