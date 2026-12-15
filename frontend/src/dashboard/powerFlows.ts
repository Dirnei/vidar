import type { EnergySummary } from '../types';
import { kw, negligible } from './format';

// What the power card draws for a summary: every flow that is running as a segment of the card's
// fill, always in the order battery, roof, grid, and the few words that name the state.

/** Used when a summary names no inverter limit. */
export const DEFAULT_INVERTER_LIMIT_W = 12000;

export type SegmentKind = 'to-battery' | 'from-battery' | 'roof' | 'import' | 'export';

export interface PowerSegment {
  kind: SegmentKind;
  watts: number;
  /** Left edge and width in percent of the card. */
  from: number;
  width: number;
  /** The segment's name in the key. */
  label: string;
}

/** `importing`: power is bought. `battery`: the battery discharges. `spare`: power is spare. `solar`: the roof covers the house. */
export type PowerMode = 'importing' | 'battery' | 'spare' | 'solar';

export interface PowerView {
  mode: PowerMode;
  title: string;
  /** The house's whole consumption in kilowatts, without the unit. */
  figure: string;
  /** The host reports that there is enough to charge: green outline and glow. */
  enough: boolean;
  /** The house uses more than the inverter can deliver: orange outline and glow. */
  over: boolean;
  segments: PowerSegment[];
  /** The whole card in one sentence, values included, for a screen reader. */
  label: string;
}

const KEY: Record<SegmentKind, string> = {
  'to-battery': 'to battery',
  'from-battery': 'from battery',
  roof: 'roof',
  import: 'import',
  export: 'export',
};

const SPOKEN: Record<SegmentKind, string> = {
  'to-battery': 'into the battery',
  'from-battery': 'from the battery',
  roof: 'from the roof',
  import: 'from the grid',
  export: 'to the grid',
};

const TITLE: Record<PowerMode, string> = {
  importing: 'Importing',
  battery: 'On battery',
  spare: 'Power to spare',
  solar: 'Running on solar',
};

export function describePower(summary: EnergySummary): PowerView {
  const consumption = Math.max(0, summary.consumptionW ?? 0);
  const battery = summary.batteryW ?? 0;
  const grid = summary.gridW ?? 0;
  const toBattery = Math.max(0, battery);
  const fromBattery = Math.max(0, -battery);
  const imported = Math.max(0, grid);
  const exported = Math.max(0, -grid);
  // The roof power that reaches the house: what the house uses and neither the grid nor the
  // battery delivers.
  const roof = Math.max(0, consumption - imported - fromBattery);
  const limit = (summary.inverterLimitW ?? 0) > 0 ? summary.inverterLimitW! : DEFAULT_INVERTER_LIMIT_W;

  // Battery, roof, grid. The battery never charges and discharges at once, and the grid never
  // imports and exports at once, so there are at most three.
  const flows: { kind: SegmentKind; watts: number }[] = [
    { kind: 'to-battery', watts: toBattery },
    { kind: 'from-battery', watts: fromBattery },
    { kind: 'roof', watts: roof },
    { kind: 'import', watts: imported },
    { kind: 'export', watts: exported },
  ];
  const shown = flows.filter((f) => !negligible(f.watts));
  const total = shown.reduce((sum, f) => sum + f.watts, 0);
  // The full width is the inverter limit; with more than that flowing it is the sum, so the card
  // is full and the shares stay true.
  const scale = Math.max(limit, total);
  let from = 0;
  const segments = shown.map((f) => {
    const width = (f.watts / scale) * 100;
    const segment = { ...f, from, width, label: KEY[f.kind] };
    from += width;
    return segment;
  });

  const mode: PowerMode = !negligible(imported)
    ? 'importing'
    : !negligible(fromBattery)
      ? 'battery'
      : !negligible(summary.spareW)
        ? 'spare'
        : 'solar';

  const parts = segments.map((s) => `${kw(s.watts)} ${SPOKEN[s.kind]}`).join(', ');
  return {
    mode,
    title: TITLE[mode],
    figure: kw(consumption),
    enough: summary.enough === true,
    over: consumption > limit,
    segments,
    label: `${TITLE[mode]}. The house uses ${kw(consumption)} kilowatts${parts ? `. Flowing: ${parts}` : ''}`,
  };
}
