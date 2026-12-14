import { describe, expect, it } from 'vitest';
import type { EnergySummary } from '../types';
import { describeSpare, MARKS } from './sparePower';

const summary = (over: Partial<EnergySummary>): EnergySummary => ({
  available: true, solarW: 0, houseW: 0, consumptionW: 0, batteryW: 0, batteryLevel: 50, gridW: 0,
  spareW: 0, toBatteryW: 0, toGridW: 0, fromGridW: 0, fromBatteryW: 0, spareAmps: 0, enough: false,
  mainSource: 'solar', advice: [], ...over,
});

const end = (view: ReturnType<typeof describeSpare>) =>
  view.segments.reduce((edge, s) => Math.max(edge, s.from + s.width), 0);

describe('describeSpare', () => {
  it('places the marks at 5, 10 and 16 A of a 16 A scale', () => {
    expect(MARKS.map((m) => m.at)).toEqual([31.25, 62.5, 100]);
  });

  it('draws the battery and the grid share of spare power', () => {
    const view = describeSpare(summary({ spareW: 4600, toBatteryW: 4300, toGridW: 300, spareAmps: 6, enough: true }));
    expect(view.mode).toBe('spare');
    expect(view.title).toBe('Spare power');
    expect(view.figure).toBe('4.6');
    expect(view.line).toBe('enough for 6 A');
    expect(view.enough).toBe(true);
    expect(view.segments.map((s) => s.kind)).toEqual(['to-battery', 'to-grid']);
    expect(view.segments.map((s) => s.label)).toEqual(['4.3 kW into the battery', '0.3 kW to the grid']);
    expect(view.segments[0].from).toBe(0);
    expect(view.segments[1].from).toBeCloseTo(view.segments[0].width);
    expect(view.segments[1].width).toBeLessThan(view.segments[0].width);
    // Together they end between the 5 A and the 10 A mark.
    expect(end(view)).toBeGreaterThan(31.25);
    expect(end(view)).toBeLessThan(62.5);
  });

  it('draws one grid segment when the battery is full', () => {
    const view = describeSpare(summary({ spareW: 7800, toGridW: 7800, batteryLevel: 100, spareAmps: 11, enough: true }));
    expect(view.segments).toHaveLength(1);
    expect(view.segments[0].kind).toBe('to-grid');
    expect(view.segments[0].label).toBe('7.8 kW to the grid, battery full');
    expect(view.line).toBe('enough for 11 A');
  });

  it('says when spare power is not enough to charge', () => {
    const view = describeSpare(summary({ spareW: 2000, toBatteryW: 2000, spareAmps: 2 }));
    expect(view.figure).toBe('2.0');
    expect(view.line).toBe('not enough to charge');
    expect(view.enough).toBe(false);
  });

  it('keeps the green line through a short dip the host still counts as enough', () => {
    const view = describeSpare(summary({ spareW: 3000, toBatteryW: 3000, spareAmps: 4, enough: true }));
    expect(view.enough).toBe(true);
    expect(view.line).toBe('below 5 A right now');
  });

  it('shows the house running on the battery without a problem', () => {
    const view = describeSpare(summary({ fromBatteryW: 900, batteryW: -900 }));
    expect(view.mode).toBe('idle');
    expect(view.title).toBe('Nothing spare');
    expect(view.figure).toBe('0');
    expect(view.segments.map((s) => s.kind)).toEqual(['from-battery']);
    expect(view.segments[0].label).toBe('0.9 kW from the battery');
  });

  it('states the bought power while buying', () => {
    const view = describeSpare(summary({ fromGridW: 1800, fromBatteryW: 600, gridW: 1800 }));
    expect(view.mode).toBe('buying');
    expect(view.title).toBe('Buying from the grid');
    expect(view.figure).toBe('1.8');
    expect(view.line).toBe('from the grid');
    expect(view.segments.map((s) => s.kind)).toEqual(['from-grid', 'from-battery']);
    expect(view.segments[0].width).toBeCloseTo(16.3, 1);
    expect(view.segments[1].from).toBeCloseTo(16.3, 1);
  });

  it('leaves out a share too small to read and has no segment when nothing flows', () => {
    expect(describeSpare(summary({ spareW: 3000, toBatteryW: 2990, toGridW: 10, spareAmps: 4 })).segments).toHaveLength(1);
    expect(describeSpare(summary({})).segments).toEqual([]);
    expect(describeSpare({ available: true, advice: [] }).mode).toBe('idle');
  });

  it('reads a summary whose figures are null as nothing spare', () => {
    const view = describeSpare({
      available: false, energySystemId: null, solarW: null, houseW: null, consumptionW: null, batteryW: null,
      batteryLevel: null, gridW: null, spareW: null, toBatteryW: null, toGridW: null, fromGridW: null,
      fromBatteryW: null, spareAmps: null, enough: false, mainSource: null, advice: [],
    });
    expect(view).toMatchObject({ mode: 'idle', figure: '0', enough: false, segments: [] });
  });

  it('never draws past the end of the scale', () => {
    const view = describeSpare(summary({ spareW: 14000, toBatteryW: 6000, toGridW: 8000, spareAmps: 16, enough: true }));
    expect(end(view)).toBeCloseTo(100);
    expect(view.segments[0].width / view.segments[1].width).toBeCloseTo(6000 / 8000);
    expect(view.line).toBe('enough for 16 A');
  });
});
