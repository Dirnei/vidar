import type { EnergyTodayPoint } from '../types';

// Today's curve of solar production against consumption, as SVG paths in a fixed box. The box
// spans the whole day, so the curve grows to the right as the day goes on.

export const CURVE_WIDTH = 600;
export const CURVE_HEIGHT = 130;
const TOP = 8;
const BASE = CURVE_HEIGHT - 4;
const DAY_MS = 24 * 60 * 60 * 1000;
/** The scale never zooms in further than this, so a dark day stays a flat line. */
const MIN_PEAK_WATTS = 1000;

export interface Curve {
  solarLine: string;
  /** The solar line closed down to the base line. */
  solarArea: string;
  consumptionLine: string;
  /** Where "now" is, or null when it is outside the day. */
  nowX: number | null;
  baseY: number;
}

type Series = 'solarW' | 'consumptionW';

const round = (n: number) => Math.round(n * 10) / 10;

export function buildCurve(points: EnergyTodayPoint[], start: string, now: Date): Curve {
  const startMs = Date.parse(start);
  const x = (ms: number) => round(((ms - startMs) / DAY_MS) * CURVE_WIDTH);
  const peak = points.reduce(
    (max, p) => Math.max(max, p.solarW ?? 0, p.consumptionW ?? 0),
    MIN_PEAK_WATTS,
  );
  const y = (watts: number) => round(BASE - (Math.max(0, watts) / peak) * (BASE - TOP));

  // An interval without values breaks the line instead of drawing through it.
  function runs(series: Series): [number, number][][] {
    const out: [number, number][][] = [];
    let run: [number, number][] = [];
    for (const p of points) {
      const value = p[series];
      const ms = Date.parse(p.t);
      if (value === null || Number.isNaN(ms) || ms < startMs || ms > startMs + DAY_MS) {
        if (run.length) out.push(run);
        run = [];
      } else {
        run.push([x(ms), y(value)]);
      }
    }
    if (run.length) out.push(run);
    return out;
  }

  const line = (run: [number, number][]) => run.map(([px, py], i) => `${i ? 'L' : 'M'}${px} ${py}`).join(' ');
  const solar = runs('solarW');
  const nowMs = now.getTime();

  return {
    solarLine: solar.map(line).join(' '),
    solarArea: solar
      .filter((run) => run.length > 1)
      .map((run) => `${line(run)} L${run[run.length - 1][0]} ${BASE} L${run[0][0]} ${BASE} Z`)
      .join(' '),
    consumptionLine: runs('consumptionW').map(line).join(' '),
    nowX: Number.isNaN(startMs) || nowMs < startMs || nowMs > startMs + DAY_MS ? null : x(nowMs),
    baseY: BASE,
  };
}
