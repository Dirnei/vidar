import { describe, expect, it } from 'vitest';
import { buildCurve, CURVE_WIDTH } from './curve';

const START = '2026-12-07T00:00:00Z';
const at = (hour: number, minute = 0) => new Date(Date.parse(START) + (hour * 60 + minute) * 60_000).toISOString();

describe('buildCurve', () => {
  it('spans the day from left to right and puts now where the time is', () => {
    const curve = buildCurve([
      { t: at(0), solarW: 0, consumptionW: 400 },
      { t: at(12), solarW: 6000, consumptionW: 1200 },
    ], START, new Date(at(18)));
    expect(curve.solarLine).toBe('M0 126 L300 8');
    expect(curve.nowX).toBe(CURVE_WIDTH * 0.75);
    expect(curve.solarArea).toBe('M0 126 L300 8 L300 126 L0 126 Z');
    expect(curve.consumptionLine.startsWith('M0 ')).toBe(true);
  });

  it('breaks the line at an interval without values', () => {
    const curve = buildCurve([
      { t: at(8), solarW: 1000, consumptionW: 500 },
      { t: at(8, 15), solarW: 1200, consumptionW: 500 },
      { t: at(8, 30), solarW: null, consumptionW: null },
      { t: at(8, 45), solarW: 1500, consumptionW: 500 },
      { t: at(9), solarW: 1600, consumptionW: 500 },
    ], START, new Date(at(9)));
    expect(curve.solarLine.match(/M/g)).toHaveLength(2);
    expect(curve.consumptionLine.match(/M/g)).toHaveLength(2);
  });

  it('keeps a dark day flat instead of zooming in on it', () => {
    const curve = buildCurve([{ t: at(10), solarW: 50, consumptionW: 100 }, { t: at(11), solarW: 50, consumptionW: 100 }], START, new Date(at(11)));
    expect(curve.solarLine).toBe('M250 120.1 L275 120.1');
  });

  it('draws nothing for a day whose intervals are all empty', () => {
    const curve = buildCurve([
      { t: at(0), solarW: null, consumptionW: null },
      { t: at(0, 15), solarW: null, consumptionW: null },
    ], START, new Date(at(0, 20)));
    expect(curve.solarLine).toBe('');
    expect(curve.consumptionLine).toBe('');
    expect(curve.nowX).not.toBeNull();
  });

  it('has no paths without points and no now outside the day', () => {
    const curve = buildCurve([], START, new Date(at(30)));
    expect(curve.solarLine).toBe('');
    expect(curve.solarArea).toBe('');
    expect(curve.nowX).toBeNull();
  });
});
