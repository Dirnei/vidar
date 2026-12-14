import type { EnergySummary } from '../types';
import { kw, negligible } from './format';

// What the spare power card draws for a summary. The card is a scale of the charging current the
// spare power is enough for; this maps the host's figures onto that scale and words the card.

export const MAX_AMPS = 16;
export const MIN_AMPS = 5;
/** Three phases at 230 V: one ampere of charging current is 690 W. */
export const WATTS_PER_AMP = 690;
export const SCALE_WATTS = MAX_AMPS * WATTS_PER_AMP;

/** The marks on the scale, as a share of its width. */
export const MARKS = [5, 10, 16].map((amps) => ({ amps, at: (amps / MAX_AMPS) * 100 }));

export type SegmentKind = 'to-battery' | 'to-grid' | 'from-grid' | 'from-battery';

export interface SpareSegment {
  kind: SegmentKind;
  watts: number;
  /** Left edge and width in percent of the scale. */
  from: number;
  width: number;
  /** The segment named with its value, for the key. */
  label: string;
}

export type SpareMode = 'spare' | 'idle' | 'buying';

export interface SpareView {
  /** `spare`: something is spare. `idle`: nothing spare, nothing bought. `buying`: power is bought. */
  mode: SpareMode;
  title: string;
  /** The leading figure in kilowatts, without the unit. */
  figure: string;
  /** The line under the figure. */
  line: string;
  /** The host reports that there is enough to charge: green outline, glow and line. */
  enough: boolean;
  segments: SpareSegment[];
  /** The whole card in one sentence, for a screen reader. */
  label: string;
}

const BATTERY_FULL = 99;

function layOut(parts: { kind: SegmentKind; watts: number; label: string }[]): SpareSegment[] {
  const shown = parts.filter((p) => !negligible(p.watts));
  const total = shown.reduce((sum, p) => sum + p.watts, 0);
  // More than the scale holds: every segment shrinks alike, so the shares stay true.
  const scale = total > SCALE_WATTS ? SCALE_WATTS / total : 1;
  let from = 0;
  return shown.map((p) => {
    const width = ((p.watts * scale) / SCALE_WATTS) * 100;
    const segment = { ...p, from, width };
    from += width;
    return segment;
  });
}

export function describeSpare(summary: EnergySummary): SpareView {
  const spare = Math.max(0, summary.spareW ?? 0);
  const fromGrid = Math.max(0, summary.fromGridW ?? 0);
  const fromBattery = Math.max(0, summary.fromBatteryW ?? 0);
  const toBattery = Math.max(0, summary.toBatteryW ?? 0);
  const toGrid = Math.max(0, summary.toGridW ?? 0);
  const amps = Math.max(0, Math.min(MAX_AMPS, Math.floor(summary.spareAmps ?? 0)));
  const enough = summary.enough === true;

  const sources = () => layOut([
    { kind: 'from-grid', watts: fromGrid, label: `${kw(fromGrid)} kW from the grid` },
    { kind: 'from-battery', watts: fromBattery, label: `${kw(fromBattery)} kW from the battery` },
  ]);

  if (!negligible(fromGrid)) {
    return {
      mode: 'buying',
      title: 'Buying from the grid',
      figure: kw(fromGrid),
      line: 'from the grid',
      enough,
      segments: sources(),
      label: `Buying ${kw(fromGrid)} kilowatts from the grid`,
    };
  }

  if (negligible(spare)) {
    return {
      mode: 'idle',
      title: 'Nothing spare',
      figure: '0',
      line: 'not enough to charge',
      enough,
      segments: sources(),
      label: negligible(fromBattery)
        ? 'Nothing spare'
        : `Nothing spare, ${kw(fromBattery)} kilowatts come from the battery`,
    };
  }

  const batteryFull = negligible(toBattery) && (summary.batteryLevel ?? 0) >= BATTERY_FULL;
  // While the host still holds "enough" through a short dip, the current itself is below the
  // minimum: the line says so and keeps its green.
  const line = amps >= MIN_AMPS
    ? `enough for ${amps} A`
    : enough ? `below ${MIN_AMPS} A right now` : 'not enough to charge';

  return {
    mode: 'spare',
    title: 'Spare power',
    figure: kw(spare),
    line,
    enough,
    segments: layOut([
      { kind: 'to-battery', watts: toBattery, label: `${kw(toBattery)} kW into the battery` },
      { kind: 'to-grid', watts: toGrid, label: `${kw(toGrid)} kW to the grid${batteryFull ? ', battery full' : ''}` },
    ]),
    label: amps >= MIN_AMPS
      ? `Spare power ${kw(spare)} kilowatts, enough to charge at ${amps} amperes`
      : `Spare power ${kw(spare)} kilowatts, not enough to charge`,
  };
}
