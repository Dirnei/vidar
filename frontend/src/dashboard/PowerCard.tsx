import { Battery, Sun, UtilityPole } from 'lucide-react';
import type { EnergySummary } from '../types';
import { describePower, type PowerMode } from './powerFlows';

const ICONS: Record<PowerMode, typeof Sun> = { importing: UtilityPole, battery: Battery, spare: Sun, solar: Sun };

/**
 * Where the house's power comes from and where the roof's power goes, as the card's own fill:
 * battery, roof and grid, in that order. The full width stands for the inverter's limit. The
 * card is the same size in every state.
 */
interface Props {
  summary: EnergySummary;
  /** The energy system cannot be reached: the figures are the last it reported. */
  unreachable?: boolean;
}

export function PowerCard({ summary, unreachable = false }: Props) {
  const view = describePower(summary);
  const Icon = ICONS[view.mode];
  // Above the inverter limit there is nothing spare, whatever a held "enough" still says.
  const glow = unreachable ? '' : view.over ? 'over' : view.enough ? 'enough' : '';
  const classes = ['power', view.mode, glow, unreachable ? 'unreachable' : ''].filter(Boolean).join(' ');

  return (
    <section className={classes} aria-label={unreachable ? `${view.label}, last known values` : view.label}>
      {view.segments.map((s) => (
        <span key={s.kind} aria-hidden className={`power-seg ${s.kind}`} style={{ left: `${s.from}%`, width: `${s.width}%` }} />
      ))}
      <div aria-hidden className="power-main">
        <span className="power-icon"><Icon size={24} strokeWidth={1.6} /></span>
        <div className="power-text">
          <strong className="power-title">{view.title}</strong>
          <span className="power-keys">
            {view.segments.map((s) => (
              <span key={s.kind} className="power-key"><i className={s.kind} />{s.label}</span>
            ))}
          </span>
        </div>
        <div className="power-value"><b>{view.figure}<small>kW</small></b></div>
      </div>
    </section>
  );
}
