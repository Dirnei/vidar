import type React from 'react';
import { Link } from 'react-router-dom';
import { ChevronRight } from 'lucide-react';
import { CapabilityIcon } from '../components/CapabilityIcon';
import { useValueGesture } from './useValueGesture';

// The one card for a device, a group or a reading. Where the value can be adjusted the card
// itself is the slider: a drag anywhere along it changes the value, a tap switches. Its size is
// the same in every state; state shows as colour, fill and text inside the box.

export interface CardSlider {
  /** What the device reports. */
  reported: number;
  /** What was asked for and has not been reported yet, or null. */
  requested: number | null;
  min: number;
  max: number;
  step?: number;
  format: (value: number) => string;
}

export interface ValueCardProps {
  icon: string;
  name: string;
  /** A second line under the name (a room, an error). */
  caption?: string | null;
  captionIsProblem?: boolean;
  valueText: string;
  /** `fixed`: neither on nor off (a blind, a reading). */
  state: 'on' | 'off' | 'fixed';
  /** The warm-white treatment of a light that is on. */
  lit?: boolean;
  /** The value is a problem in itself (an open contact). */
  problem?: boolean;
  unreachable?: boolean;
  slider?: CardSlider | null;
  /** The on/off that was asked for and is not reported yet, or null. */
  pendingOn?: boolean | null;
  /** Present when a tap switches the device. */
  onTap?: () => void;
  onCommit?: (value: number) => void;
  /** Where the details of the device are. */
  to?: string;
}

const pct = (value: number, min: number, max: number) =>
  max > min ? Math.max(0, Math.min(100, ((value - min) / (max - min)) * 100)) : 0;

export function ValueCard({
  icon, name, caption, captionIsProblem, valueText, state, lit = false, problem = false,
  unreachable = false, slider, pendingOn = null, onTap, onCommit, to,
}: ValueCardProps) {
  const canSlide = !!slider && !!onCommit && state !== 'off' && !unreachable;
  // A drag starts from what was last asked for, so a second drag continues the first.
  const base = slider ? slider.requested ?? slider.reported : 0;

  const { ref, handlers, draft } = useValueGesture<HTMLButtonElement>({
    axis: 'x',
    requireHold: false,
    canSlide,
    value: base,
    min: slider?.min ?? 0,
    max: slider?.max ?? 100,
    step: slider?.step,
    onTap: unreachable ? undefined : onTap,
    onCommit,
  });

  // While a finger is down the target is the draft; afterwards it is what was sent.
  const target = slider ? draft ?? slider.requested : null;
  const showsValue = !!slider && state !== 'off' && !unreachable;
  const differs = showsValue && target !== null && target !== slider.reported;

  let fill = 0;
  let pendingFrom = 0;
  let pendingWidth = 0;
  if (showsValue) {
    const reported = pct(slider.reported, slider.min, slider.max);
    const wanted = differs ? pct(target!, slider.min, slider.max) : reported;
    fill = Math.min(reported, wanted);
    pendingFrom = fill;
    pendingWidth = Math.abs(wanted - reported);
  }

  // A switch that was asked for and is not reported yet: the card stays in the reported state
  // and marks, in the pending colour, the stretch that is about to go or to come.
  const switching = pendingOn !== null && state !== 'fixed' && !unreachable && pendingOn !== (state === 'on');
  if (switching) {
    const level = slider ? pct(slider.reported, slider.min, slider.max) : 0;
    fill = 0;
    pendingFrom = 0;
    pendingWidth = level > 0 ? level : 100;
  }

  const text = unreachable
    ? 'Unreachable'
    : switching
      ? pendingOn
        ? `Off → ${slider && slider.reported > slider.min ? slider.format(slider.reported) : 'On'}`
        : `${valueText} → Off`
      : differs
        ? `${slider.format(slider.reported)} → ${slider.format(target!)}`
        : valueText;

  const classes = ['vcard', state, lit && !unreachable ? 'lit' : '', problem ? 'problem' : '', unreachable ? 'unreachable' : '']
    .filter(Boolean).join(' ');

  function onKeyDown(e: React.KeyboardEvent<HTMLButtonElement>) {
    if (!canSlide || !slider) return;
    const step = slider.step ?? Math.max(1, Math.round((slider.max - slider.min) / 20));
    const up = e.key === 'ArrowRight' || e.key === 'ArrowUp';
    const down = e.key === 'ArrowLeft' || e.key === 'ArrowDown';
    if (!up && !down) return;
    e.preventDefault();
    onCommit!(Math.max(slider.min, Math.min(slider.max, base + (up ? step : -step))));
  }

  const interactive = (!!onTap || canSlide) && !unreachable;
  const label = `${name}, ${text}`;

  const body = (
    <>
      <span className="vcard-icon"><CapabilityIcon capability={icon} size={24} /></span>
      <span className="vcard-text">
        <span className="vcard-name">{name}</span>
        {caption && <span className={`vcard-caption${captionIsProblem ? ' is-problem' : ''}`}>{caption}</span>}
      </span>
      <span className="vcard-value">{text}</span>
    </>
  );

  return (
    <div className={classes}>
      {showsValue && <span aria-hidden className="vcard-fill" style={{ width: `${fill}%` }} />}
      {(differs || switching) && <span aria-hidden className="vcard-pending" style={{ left: `${pendingFrom}%`, width: `${pendingWidth}%` }} />}
      {interactive ? (
        <button
          ref={ref}
          type="button"
          className="vcard-main"
          aria-label={label}
          aria-pressed={onTap && state !== 'fixed' ? state === 'on' : undefined}
          onKeyDown={onKeyDown}
          {...handlers}
        >
          {body}
        </button>
      ) : to ? (
        <Link to={to} className="vcard-main" aria-label={label}>{body}</Link>
      ) : (
        <div className="vcard-main is-static">{body}</div>
      )}
      {interactive && to && (
        <Link to={to} className="vcard-more" aria-label={`Open ${name}`}>
          <ChevronRight aria-hidden size={18} />
        </Link>
      )}
    </div>
  );
}
