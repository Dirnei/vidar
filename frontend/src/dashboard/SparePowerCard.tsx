import { Battery, UtilityPole, Zap } from 'lucide-react';
import type { EnergySummary } from '../types';
import { describeSpare, MARKS, type SpareMode } from './sparePower';

const ICONS: Record<SpareMode, typeof Zap> = { spare: Zap, idle: Battery, buying: UtilityPole };

/**
 * How much power is spare, on a scale of the charging current it is enough for. The fill is in
 * two segments that say where the power goes, or, while nothing is spare, where it comes from.
 * The card is the same size in every state.
 */
interface Props {
  summary: EnergySummary;
  /** The energy system cannot be reached: the figures are the last it reported. */
  unreachable?: boolean;
}

export function SparePowerCard({ summary, unreachable = false }: Props) {
  const view = describeSpare(summary);
  const Icon = ICONS[view.mode];
  const classes = ['spare', view.mode, view.enough ? 'enough' : '', unreachable ? 'unreachable' : ''].filter(Boolean).join(' ');

  return (
    <section className={classes} aria-label={unreachable ? `${view.label}, last known values` : view.label}>
      {view.segments.map((s) => (
        <span key={s.kind} aria-hidden className={`spare-seg ${s.kind}`} style={{ left: `${s.from}%`, width: `${s.width}%` }} />
      ))}
      <div className="spare-main">
        <span className="spare-icon"><Icon aria-hidden size={24} strokeWidth={1.6} /></span>
        <div className="spare-text">
          <strong className="spare-title">{view.title}</strong>
          <span className="spare-keys">
            {view.segments.map((s) => (
              <span key={s.kind} className="spare-key"><i aria-hidden className={s.kind} />{s.label}</span>
            ))}
          </span>
        </div>
        <div className="spare-value">
          <b>{view.figure}<small>kW</small></b>
          <span className="spare-line">{view.line}</span>
        </div>
      </div>
      {/* The scale sits in a strip of its own under the text, so no mark runs through a word. */}
      <div aria-hidden className="spare-scale">
        {MARKS.map((m) => (
          <span key={m.amps} className={`spare-mark${m.at >= 100 ? ' end' : ''}`} style={{ left: `${m.at}%` }}>
            <em>{m.amps} A</em>
          </span>
        ))}
      </div>
    </section>
  );
}
