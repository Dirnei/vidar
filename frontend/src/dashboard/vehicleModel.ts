import type { CapabilityDescriptor, Device } from '../types';
import { capOf, isUnreachable, numberOf, valueOf } from '../home/roomSummary';

// What a car looks like as a card. A car is recognised by its device class and its values by
// their semantic types, never by the integration that brought it or by a capability key.

export const VEHICLE_CLASS = 'vehicle';

export const VEHICLE = {
  level: 'vehicle.battery_level',
  range: 'vehicle.range',
  charging: 'vehicle.charging',
  chargePower: 'vehicle.charge_power',
  chargeCurrent: 'vehicle.charge_current',
  chargeLimit: 'vehicle.charge_limit',
  pluggedIn: 'vehicle.plugged_in',
  atHome: 'vehicle.at_home',
  locked: 'vehicle.locked',
  insideTemperature: 'vehicle.inside_temperature',
} as const;

export function isVehicle(device: Pick<Device, 'deviceClass'>): boolean {
  return device.deviceClass === VEHICLE_CLASS;
}

export type VehicleStatus = 'unreachable' | 'charging' | 'plugged' | 'parked';

export interface VehicleModel {
  /** Charge level in percent, or null when the car has not reported one. */
  level: number | null;
  /** The card's fill in percent. */
  fill: number;
  /** While charging: the stretch from the charge level to the charge limit, in percent. */
  pendingFrom: number;
  pendingWidth: number;
  status: VehicleStatus;
  statusText: string;
  /** Null where the car does not say. */
  atHome: boolean | null;
  locked: boolean | null;
  rangeKm: number | null;
  insideTemperature: number | null;
  unreachable: boolean;
  /** The card in one sentence, for a screen reader. */
  label: string;
}

const clamp = (value: number) => Math.max(0, Math.min(100, value));

function flag(device: Device, type: string): boolean | null {
  const v = valueOf(device, type);
  return typeof v === 'boolean' ? v : null;
}

/** "8 A, 5.5 kW", with whichever of the two the car reports. */
function chargingRate(amps: number | null, kilowatts: number | null): string {
  const parts: string[] = [];
  if (amps !== null) parts.push(`${Math.round(amps)} A`);
  if (kilowatts !== null) parts.push(`${kilowatts.toFixed(1)} kW`);
  return parts.join(', ');
}

export function describeVehicle(device: Device): VehicleModel {
  const unreachable = isUnreachable(device);
  const level = numberOf(device, VEHICLE.level);
  const limit = numberOf(device, VEHICLE.chargeLimit);
  const charging = flag(device, VEHICLE.charging) === true;
  const pluggedIn = flag(device, VEHICLE.pluggedIn);
  const atHome = flag(device, VEHICLE.atHome);

  let status: VehicleStatus;
  let statusText: string;
  if (unreachable) {
    status = 'unreachable';
    statusText = 'Unreachable';
  } else if (charging) {
    const rate = chargingRate(numberOf(device, VEHICLE.chargeCurrent), numberOf(device, VEHICLE.chargePower));
    status = 'charging';
    statusText = rate ? `Charging at ${rate}` : 'Charging';
  } else if (pluggedIn === true) {
    status = 'plugged';
    statusText = 'Plugged in, not charging';
  } else {
    status = 'parked';
    statusText = 'Parked, not plugged in';
  }

  const fill = level === null ? 0 : clamp(level);
  // The stretch still to charge is only known while the car charges towards a limit above its level.
  const target = status === 'charging' && level !== null && limit !== null ? clamp(limit) : fill;
  const pendingWidth = Math.max(0, target - fill);

  const said = [device.name];
  if (level !== null) said.push(`${Math.round(level)} percent`);
  said.push(statusText.toLowerCase());
  if (atHome === false) said.push('away');

  return {
    level,
    fill,
    pendingFrom: fill,
    pendingWidth,
    status,
    statusText,
    atHome,
    locked: flag(device, VEHICLE.locked),
    rangeKm: numberOf(device, VEHICLE.range),
    insideTemperature: numberOf(device, VEHICLE.insideTemperature),
    unreachable,
    label: said.join(', '),
  };
}

/** The capability a notice's button commands, when the car has it and accepts commands on it. */
export function commandable(device: Device | undefined, type: string): CapabilityDescriptor | null {
  const cap = device ? capOf(device, type) : undefined;
  return cap && cap.commandable ? cap : null;
}
