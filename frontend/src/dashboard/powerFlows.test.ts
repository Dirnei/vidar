import { describe, expect, it } from 'vitest';
import type { EnergySummary } from '../types';
import { describePower } from './powerFlows';

const summary = (over: Partial<EnergySummary>): EnergySummary => ({
  available: true, solarW: 0, houseW: 0, consumptionW: 0, batteryW: 0, batteryLevel: 50, gridW: 0,
  spareW: 0, toBatteryW: 0, toGridW: 0, fromGridW: 0, fromBatteryW: 0, spareAmps: 0, enough: false,
  mainSource: 'solar', inverterLimitW: 12000, advice: [], ...over,
});

const kinds = (view: ReturnType<typeof describePower>) => view.segments.map((s) => s.kind);
const widths = (view: ReturnType<typeof describePower>) => view.segments.map((s) => Math.round(s.width * 10) / 10);
const filled = (view: ReturnType<typeof describePower>) =>
  view.segments.reduce((edge, s) => Math.max(edge, s.from + s.width), 0);

describe('describePower', () => {
  it('sunny noon: battery, roof and export in that order and in proportion', () => {
    const view = describePower(summary({
      solarW: 6000, consumptionW: 1400, batteryW: 2000, gridW: -2600, spareW: 4600, enough: true,
    }));
    expect(kinds(view)).toEqual(['to-battery', 'roof', 'export']);
    expect(view.segments.map((s) => s.watts)).toEqual([2000, 1400, 2600]);
    expect(widths(view)).toEqual([16.7, 11.7, 21.7]);
    expect(view.segments[0].from).toBe(0);
    expect(view.segments[1].from).toBeCloseTo(view.segments[0].width);
    expect(view.segments[2].from).toBeCloseTo(view.segments[0].width + view.segments[1].width);
    // 6 of 12 kW: half of the card.
    expect(filled(view)).toBeCloseTo(50);
    expect(view.title).toBe('Power to spare');
    expect(view.mode).toBe('spare');
    expect(view.segments.map((s) => s.label)).toEqual(['to battery', 'roof', 'export']);
    expect(view.figure).toBe('1.4');
    expect(view.enough).toBe(true);
    expect(view.over).toBe(false);
  });

  it('a charging car is part of the figure', () => {
    const view = describePower(summary({
      solarW: 9000, houseW: 1200, consumptionW: 6700, batteryW: 1500, gridW: -800, spareW: 7800, enough: true,
    }));
    expect(view.figure).toBe('6.7');
    expect(kinds(view)).toEqual(['to-battery', 'roof', 'export']);
    expect(filled(view)).toBeCloseTo(75);
  });

  it('cloudy afternoon: roof first, then import', () => {
    const view = describePower(summary({ solarW: 1100, consumptionW: 1500, gridW: 400 }));
    expect(kinds(view)).toEqual(['roof', 'import']);
    expect(view.segments.map((s) => s.watts)).toEqual([1100, 400]);
    expect(view.title).toBe('Importing');
    expect(view.mode).toBe('importing');
    expect(view.segments.map((s) => s.label)).toEqual(['roof', 'import']);
    expect(view.figure).toBe('1.5');
    expect(filled(view)).toBeCloseTo(12.5);
  });

  it('evening: one battery segment, "On battery"', () => {
    const view = describePower(summary({ consumptionW: 900, batteryW: -900 }));
    expect(kinds(view)).toEqual(['from-battery']);
    expect(view.title).toBe('On battery');
    expect(view.mode).toBe('battery');
    expect(view.segments[0].label).toBe('from battery');
    expect(widths(view)).toEqual([7.5]);
  });

  it('night: one import segment', () => {
    const view = describePower(summary({ consumptionW: 1200, gridW: 1200 }));
    expect(kinds(view)).toEqual(['import']);
    expect(view.title).toBe('Importing');
    expect(widths(view)).toEqual([10]);
    expect(view.over).toBe(false);
  });

  it('two cars at 11 kW: the scale grows to the sum and the card is full', () => {
    const view = describePower(summary({ solarW: 12000, consumptionW: 23000, gridW: 11000 }));
    expect(kinds(view)).toEqual(['roof', 'import']);
    expect(widths(view)).toEqual([52.2, 47.8]);
    expect(filled(view)).toBeCloseTo(100);
    expect(view.title).toBe('Importing');
    expect(view.figure).toBe('23.0');
    expect(view.over).toBe(true);
  });

  it('surplus and shortfall at once: 17 kW from the panels, inverter at its limit', () => {
    const view = describePower(summary({ solarW: 17000, consumptionW: 20000, batteryW: 5000, gridW: 8000 }));
    expect(kinds(view)).toEqual(['to-battery', 'roof', 'import']);
    expect(view.segments.map((s) => s.watts)).toEqual([5000, 12000, 8000]);
    expect(widths(view)).toEqual([20, 48, 32]);
    expect(filled(view)).toBeCloseTo(100);
    expect(view.title).toBe('Importing');
    expect(view.over).toBe(true);
  });

  it('much sun and little use is no shortage', () => {
    // 17 kW from the panels: 5 into the battery, 3 used, 9 exported. More flows than the
    // inverter limit, but the house is well below it.
    const view = describePower(summary({ solarW: 17000, consumptionW: 3000, batteryW: 5000, gridW: -9000, spareW: 14000 }));
    expect(view.over).toBe(false);
    expect(filled(view)).toBeCloseTo(100);
    expect(view.title).toBe('Power to spare');
  });

  it('the roof just covers the house: "Running on solar"', () => {
    const view = describePower(summary({ solarW: 2000, consumptionW: 2000 }));
    expect(kinds(view)).toEqual(['roof']);
    expect(view.title).toBe('Running on solar');
    expect(view.mode).toBe('solar');
  });

  it('a flow too small to name has no segment and does not decide the title', () => {
    const view = describePower(summary({ solarW: 2000, consumptionW: 2000, batteryW: -30, gridW: 40 }));
    expect(kinds(view)).toEqual(['roof']);
    expect(view.title).toBe('Running on solar');
  });

  it('takes the scale from the inverter limit of the summary', () => {
    const view = describePower(summary({ solarW: 5000, consumptionW: 5000, inverterLimitW: 10000 }));
    expect(filled(view)).toBeCloseTo(50);
    expect(describePower(summary({ consumptionW: 10500, gridW: 10500, inverterLimitW: 10000 })).over).toBe(true);
    expect(describePower(summary({ consumptionW: 10500, gridW: 10500, inverterLimitW: 12000 })).over).toBe(false);
  });

  it('falls back to 12 kW when the summary names no usable limit', () => {
    for (const inverterLimitW of [undefined, null, 0, -5]) {
      const view = describePower(summary({ solarW: 6000, consumptionW: 6000, inverterLimitW }));
      expect(filled(view)).toBeCloseTo(50);
    }
  });

  it('keeps "enough" as the host reports it', () => {
    expect(describePower(summary({ enough: true })).enough).toBe(true);
    expect(describePower(summary({ enough: null })).enough).toBe(false);
  });

  it('says the whole state, values included, for a screen reader', () => {
    const view = describePower(summary({ solarW: 1100, consumptionW: 1500, gridW: 400 }));
    expect(view.label).toBe('Importing. The house uses 1.5 kilowatts. Flowing: 1.1 from the roof, 0.4 from the grid');
  });

  it('has no segments when nothing flows', () => {
    const view = describePower(summary({}));
    expect(view.segments).toEqual([]);
    expect(view.figure).toBe('0.0');
    expect(view.label).toBe('Running on solar. The house uses 0.0 kilowatts');
  });
});
