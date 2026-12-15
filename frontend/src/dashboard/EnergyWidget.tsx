import { Battery, House, Sun, UtilityPole } from 'lucide-react';
import type { EnergySummary, EnergyToday } from '../types';
import { batteryLevelColor } from './batteryLevel';
import { buildCurve, CURVE_HEIGHT, CURVE_WIDTH } from './curve';
import { kw, negligible } from './format';

interface Props {
  summary: EnergySummary;
  today: EnergyToday | null;
  /** The name of the energy system, shown small in the head. */
  systemName?: string | null;
  /** The energy system cannot be reached: the figures are the last it reported. */
  unreachable: boolean;
  now: Date;
}

/** What the roof produces and where the house's power goes, with today's curve. */
export function EnergyWidget({ summary, today, systemName, unreachable, now }: Props) {
  const grid = summary.gridW ?? 0;
  const buying = !negligible(grid) && grid > 0;
  const feeding = !negligible(grid) && grid < 0;
  const batteryW = summary.batteryW ?? 0;
  const level = summary.batteryLevel;
  const curve = today ? buildCurve(today.points, today.start, now) : null;

  return (
    <section className={`widget energy${unreachable ? ' unreachable' : ''}`} aria-label="Energy">
      <div className="widget-head">
        <Sun aria-hidden size={20} strokeWidth={1.6} />
        <h2>Energy</h2>
        {systemName && <span>{systemName}</span>}
      </div>

      <div className="energy-now">
        <div>
          <div className="energy-big">{kw(summary.solarW ?? 0)}<small>kW</small></div>
          {unreachable
            ? <div className="energy-caption is-problem">Unreachable, last known values</div>
            : <div className="energy-caption">from the roof right now</div>}
        </div>
        {today && (
          <div className="energy-side">
            <b>{today.producedKwh.toFixed(1)} kWh</b>
            produced today
          </div>
        )}
      </div>

      <div className="energy-flow">
        <div className="energy-node">
          <div className="energy-node-top"><House aria-hidden size={16} strokeWidth={1.6} />House</div>
          <div className="energy-node-value">{kw(summary.houseW ?? summary.consumptionW ?? 0)}<small>kW</small></div>
        </div>
        <div className="energy-node battery">
          {level != null && (
            <span
              aria-hidden
              className="energy-node-fill"
              style={{ width: `${Math.max(0, Math.min(100, level))}%`, background: batteryLevelColor(level) }}
            />
          )}
          <div className="energy-node-top"><Battery aria-hidden size={16} strokeWidth={1.6} />Battery</div>
          <div className="energy-node-value">
            {level != null ? `${Math.round(level)}%` : ''}
            {!negligible(batteryW) && (
              <small className={batteryW > 0 ? 'charging' : 'discharging'}>{batteryW > 0 ? '+' : '−'}{kw(batteryW)} kW</small>
            )}
          </div>
        </div>
        <div className={`energy-node${buying ? ' is-problem' : ''}`}>
          <div className="energy-node-top">
            <UtilityPole aria-hidden size={16} strokeWidth={1.6} />
            {buying ? 'Import' : feeding ? 'Export' : 'Grid'}
          </div>
          <div className="energy-node-value">{kw(grid)}<small>kW</small></div>
        </div>
      </div>

      <svg
        className="energy-chart"
        viewBox={`0 0 ${CURVE_WIDTH} ${CURVE_HEIGHT}`}
        preserveAspectRatio="none"
        role="img"
        aria-label="Solar production and consumption today"
      >
        {curve && (
          <>
            <path className="curve-solar-area" d={curve.solarArea} />
            <path className="curve-solar" d={curve.solarLine} vectorEffect="non-scaling-stroke" />
            <path className="curve-consumption" d={curve.consumptionLine} vectorEffect="non-scaling-stroke" />
            {curve.nowX !== null && (
              <path className="curve-now" d={`M${curve.nowX} 4 V${curve.baseY}`} vectorEffect="non-scaling-stroke" />
            )}
          </>
        )}
        <path className="curve-base" d={`M0 ${CURVE_HEIGHT - 4} H${CURVE_WIDTH}`} vectorEffect="non-scaling-stroke" />
      </svg>
      <div aria-hidden className="energy-axis"><span>00</span><span>06</span><span>12</span><span>18</span><span>24</span></div>
      <div className="energy-legend">
        <span><i className="solar" />Solar</span>
        <span><i className="consumption" />Consumption</span>
      </div>
    </section>
  );
}
