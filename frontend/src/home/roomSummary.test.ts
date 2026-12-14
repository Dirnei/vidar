import { describe, expect, it } from 'vitest';
import type { CapabilityDescriptor, Device } from '../types';
import { outdoorTemperature, summarizeRoom } from './roomSummary';

function cap(key: string, type: string): CapabilityDescriptor {
  return { key, label: key, unit: 'Number', commandable: false, type, valueKind: 'Numeric' };
}

let nextId = 0;
function device(caps: [string, string][], state: Record<string, unknown>, extra: Partial<Device> = {}): Device {
  return {
    id: `d${nextId++}`, name: 'device', roomId: 'r', communicationType: 'test',
    capabilities: caps.map(([key, type]) => cap(key, type)),
    deviceClass: 'generic', state, metadata: {}, ...extra,
  };
}

const light = (on: boolean, brightness = 50) =>
  device([['light', 'light']], { light: { on, brightness } }, { deviceClass: 'light' });

describe('summarizeRoom', () => {
  it('summarizes an empty room as nothing', () => {
    expect(summarizeRoom([])).toEqual({
      temperature: null, heating: false, lightsOn: 0, hasLights: false, running: [], problems: [],
    });
  });

  it('takes the temperature of a single source', () => {
    expect(summarizeRoom([device([['t', 'temperature']], { t: 21.4 })]).temperature).toBe(21.4);
  });

  it('averages several temperature sources to one decimal', () => {
    const room = [device([['t', 'temperature']], { t: 21.4 }), device([['temp', 'temperature']], { temp: 20.1 })];
    expect(summarizeRoom(room).temperature).toBe(20.8);
  });

  it('does not take a weather station for a room thermometer', () => {
    const station = device([['outdoor', 'temperature'], ['wind', 'weather.wind_speed']], { outdoor: -6.7 });
    expect(summarizeRoom([station]).temperature).toBeNull();
    expect(summarizeRoom([station, device([['t', 'temperature']], { t: 23.6 })]).temperature).toBe(23.6);
  });

  it('has no temperature when the source reports none', () => {
    expect(summarizeRoom([device([['t', 'temperature']], {})]).temperature).toBeNull();
  });

  it('counts lights that are on, composite and plain switch alike', () => {
    const plainOn = device([['relay', 'switch']], { relay: true }, { deviceClass: 'light' });
    const socket = device([['relay', 'switch']], { relay: true }, { deviceClass: 'switch' });
    const summary = summarizeRoom([light(true), light(false), plainOn, socket]);
    expect(summary.lightsOn).toBe(2);
    expect(summary.hasLights).toBe(true);
  });

  it('reports each running kind once', () => {
    const tv = device([['playback', 'media.playback']], { playback: true });
    const speaker = device([['playback', 'media.playback']], { playback: 'playing' });
    const vacuum = device([['state', 'vacuum.state']], { state: 'cleaning' });
    const fan = device([['fan', 'fan']], { fan: true });
    expect(summarizeRoom([tv, speaker, vacuum, fan]).running.sort()).toEqual(['fan', 'media', 'vacuum']);
  });

  it('does not count a paused player or a docked vacuum as running', () => {
    const tv = device([['playback', 'media.playback']], { playback: false });
    const vacuum = device([['state', 'vacuum.state']], { state: 'docked' });
    expect(summarizeRoom([tv, vacuum]).running).toEqual([]);
  });

  it('reports an open contact as a problem and a closed or unknown one not', () => {
    expect(summarizeRoom([device([['c', 'contact']], { c: false })]).problems).toEqual(['contact']);
    expect(summarizeRoom([device([['c', 'contact']], { c: true })]).problems).toEqual([]);
    expect(summarizeRoom([device([['c', 'contact']], {})]).problems).toEqual([]);
  });

  it('reports an unreachable device as a problem and ignores its stale values', () => {
    const stale = device([['light', 'light'], ['t', 'temperature']], { light: { on: true }, t: 30 },
      { deviceClass: 'light', health: 'unreachable' });
    const summary = summarizeRoom([stale, device([['t', 'temperature']], { t: 20 })]);
    expect(summary.problems).toEqual(['unreachable']);
    expect(summary.lightsOn).toBe(0);
    expect(summary.hasLights).toBe(true);
    expect(summary.temperature).toBe(20);
  });

  it('falls back to the legacy online flag for health', () => {
    expect(summarizeRoom([device([], {}, { online: false })]).problems).toEqual(['unreachable']);
  });

  it('is heating only while a device says so', () => {
    expect(summarizeRoom([device([['h', 'climate.heating']], { h: true })]).heating).toBe(true);
    expect(summarizeRoom([device([['h', 'climate.heating']], { h: false })]).heating).toBe(false);
    expect(summarizeRoom([device([['target', 'climate.target_temperature']], { target: 22 })]).heating).toBe(false);
  });
});

describe('outdoorTemperature', () => {
  const station = (state: Record<string, unknown>, extra: Partial<Device> = {}) =>
    device([['t', 'temperature'], ['wind', 'weather.wind_speed']], state, extra);

  it('is the weather device temperature', () => {
    const indoor = device([['t', 'temperature']], { t: 21 });
    expect(outdoorTemperature([indoor, station({ t: 3.2 })])).toBe(3.2);
  });

  it('is absent without a weather device', () => {
    expect(outdoorTemperature([device([['t', 'temperature']], { t: 21 })])).toBeNull();
  });

  it('is absent while the weather device is unreachable', () => {
    expect(outdoorTemperature([station({ t: 3.2 }, { health: 'unreachable' })])).toBeNull();
  });
});
