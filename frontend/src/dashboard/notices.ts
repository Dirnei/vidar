import type { ChargingAdvice, ChargingAdviceKind, EnergySummary } from '../types';
import { kw } from './format';

// What a charging notice says. The host decides that there is advice and which; this is only its
// wording, the same on the dashboard and on Home.

export type NoticeAction =
  /** Set the charging current. */
  | { kind: 'set'; amps: number; label: string }
  /** Set the charging current, then start charging. */
  | { kind: 'start'; amps: number; label: string }
  | { kind: 'stop'; label: string };

export interface NoticeText {
  kind: ChargingAdviceKind;
  title: string;
  text: string;
  /** The warm-white treatment of something that is on. */
  lit: boolean;
  /** The one thing the notice offers to do, or null when there is nothing to tap. */
  action: NoticeAction | null;
}

/** "the Model 3", but "Anna's car" stays as it is. */
export function carName(name: string): string {
  const trimmed = name.trim();
  return /^the\s/i.test(trimmed) || /['’]s\b/.test(trimmed) ? trimmed : `the ${trimmed}`;
}

export function describeNotice(advice: ChargingAdvice, summary: Pick<EnergySummary, 'spareW' | 'spareAmps'>): NoticeText {
  const car = carName(advice.name);
  const spare = kw(summary.spareW ?? 0);
  // Only a notice without a button may fall back on the summary: a button sends what the advice names.
  const amps = advice.amps ?? (advice.kind === 'plug_in' ? summary.spareAmps ?? null : null);
  const almostFull = advice.urgent ? 'The house battery is almost full. ' : '';
  const enoughFor = amps !== null && amps > 0
    ? `${spare} kW to spare from the roof, enough to charge at ${amps} A.`
    : `${spare} kW to spare from the roof.`;

  switch (advice.kind) {
    case 'plug_in':
      return {
        kind: advice.kind,
        title: advice.urgent ? `Plug in ${car} now` : `Plug in ${car}`,
        text: almostFull + enoughFor,
        lit: true,
        action: null,
      };
    case 'start':
      return {
        kind: advice.kind,
        title: advice.urgent ? `Start charging ${car} now` : `Start charging ${car}`,
        text: almostFull + enoughFor,
        lit: false,
        action: amps !== null && amps > 0 ? { kind: 'start', amps, label: `Start at ${amps} A` } : null,
      };
    case 'raise':
      return {
        kind: advice.kind,
        title: amps !== null ? `Raise ${car} to ${amps} A` : `Raise the current of ${car}`,
        text: almostFull + enoughFor,
        lit: false,
        action: amps !== null ? { kind: 'set', amps, label: `Set ${amps} A` } : null,
      };
    case 'reduce':
      return {
        kind: advice.kind,
        title: amps !== null ? `Reduce ${car} to ${amps} A` : `Reduce the current of ${car}`,
        text: `Only ${spare} kW to spare from the roof now.`,
        lit: false,
        action: amps !== null ? { kind: 'set', amps, label: `Set ${amps} A` } : null,
      };
    case 'stop':
      return {
        kind: advice.kind,
        title: `Stop charging ${car}`,
        text: `Only ${spare} kW to spare from the roof, not enough to charge.`,
        lit: false,
        action: { kind: 'stop', label: 'Stop charging' },
      };
  }
}
