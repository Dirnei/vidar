import { describe, expect, it } from 'vitest';
import type { CapabilityDescriptor, Device } from '../types';
import { commandable, describeVehicle, isVehicle, VEHICLE } from './vehicleModel';

const cap = (key: string, type: string, commandable = false): CapabilityDescriptor =>
  ({ key, label: key, unit: 'Number', commandable, type, valueKind: 'Numeric' });

// Keys differ from the types on purpose: the model must find values by type.
const CAPS: CapabilityDescriptor[] = [
  cap('battery_level', VEHICLE.level), cap('range', VEHICLE.range), cap('charging', VEHICLE.charging, true),
  cap('charge_power', VEHICLE.chargePower), cap('charge_amps', VEHICLE.chargeCurrent, true),
  cap('charge_limit', VEHICLE.chargeLimit), cap('plugged_in', VEHICLE.pluggedIn), cap('home', VEHICLE.atHome),
  cap('locked', VEHICLE.locked), cap('inside_temp', VEHICLE.insideTemperature),
];

function car(state: Record<string, unknown>, extra: Partial<Device> = {}): Device {
  return {
    id: 'car', name: 'Model Y', roomId: null, communicationType: 'test', capabilities: CAPS,
    deviceClass: 'vehicle', state, metadata: {}, health: 'online', ...extra,
  };
}

describe('describeVehicle', () => {
  it('recognises a car by its device class', () => {
    expect(isVehicle(car({}))).toBe(true);
    expect(isVehicle(car({}, { deviceClass: 'sensor' }))).toBe(false);
  });

  it('fills to the charge level and marks the stretch to the limit while charging', () => {
    const model = describeVehicle(car({
      battery_level: 64, charging: true, charge_amps: 8, charge_power: 5.5, charge_limit: 80, plugged_in: true, home: true,
    }));
    expect(model.fill).toBe(64);
    expect(model.pendingFrom).toBe(64);
    expect(model.pendingWidth).toBe(16);
    expect(model.status).toBe('charging');
    expect(model.statusText).toBe('Charging at 8 A, 5.5 kW');
  });

  it('says charging with what the car reports', () => {
    expect(describeVehicle(car({ battery_level: 50, charging: true, charge_amps: 6 })).statusText).toBe('Charging at 6 A');
    expect(describeVehicle(car({ battery_level: 50, charging: true })).statusText).toBe('Charging');
  });

  it('marks nothing as on its way when the level has reached the limit or no limit is known', () => {
    expect(describeVehicle(car({ battery_level: 82, charging: true, charge_limit: 80 })).pendingWidth).toBe(0);
    expect(describeVehicle(car({ battery_level: 40, charging: true })).pendingWidth).toBe(0);
  });

  it('tells plugged in from parked', () => {
    const plugged = describeVehicle(car({ battery_level: 41, charging: false, plugged_in: true, charge_limit: 80 }));
    expect(plugged.status).toBe('plugged');
    expect(plugged.statusText).toBe('Plugged in, not charging');
    expect(plugged.pendingWidth).toBe(0);
    const parked = describeVehicle(car({ battery_level: 41, charging: false, plugged_in: false }));
    expect(parked.status).toBe('parked');
    expect(parked.statusText).toBe('Parked, not plugged in');
  });

  it('keeps the last known level of a car that is away', () => {
    const model = describeVehicle(car({ battery_level: 64, home: false, locked: true, range: 302, inside_temp: 19 }));
    expect(model.atHome).toBe(false);
    expect(model.fill).toBe(64);
    expect(model.locked).toBe(true);
    expect(model.rangeKm).toBe(302);
    expect(model.insideTemperature).toBe(19);
    expect(model.label).toBe('Model Y, 64 percent, parked, not plugged in, away');
  });

  it('leaves unknown what the car does not report', () => {
    const model = describeVehicle(car({}));
    expect(model.level).toBeNull();
    expect(model.fill).toBe(0);
    expect(model.atHome).toBeNull();
    expect(model.locked).toBeNull();
    expect(model.rangeKm).toBeNull();
  });

  it('marks an unreachable car, whatever it last reported', () => {
    const model = describeVehicle(car({ battery_level: 64, charging: true, charge_limit: 80 }, { health: 'unreachable' }));
    expect(model.unreachable).toBe(true);
    expect(model.status).toBe('unreachable');
    expect(model.statusText).toBe('Unreachable');
    expect(model.pendingWidth).toBe(0);
    expect(model.fill).toBe(64);
  });
});

describe('commandable', () => {
  it('finds the capability to command by type', () => {
    expect(commandable(car({}), VEHICLE.chargeCurrent)?.key).toBe('charge_amps');
    expect(commandable(car({}), VEHICLE.charging)?.key).toBe('charging');
  });

  it('is null for a value that cannot be commanded or a car that is not there', () => {
    expect(commandable(car({}), VEHICLE.level)).toBeNull();
    expect(commandable(undefined, VEHICLE.charging)).toBeNull();
  });
});
