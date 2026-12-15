import { useEffect, useId, useRef, useState } from 'react';
import type { KeyboardEvent as ReactKeyboardEvent, PointerEvent as ReactPointerEvent } from 'react';
import { Clock } from 'lucide-react';
import { formatTime, hourAt, labelsOf, minuteAt, offsetOf, parseTime, positionOf, type DialMode } from './clockDial';
import './timeField.css';

// A time as a field that opens a clock face: first the hour is picked on the dial, then the
// minute, as on a phone. A tap on the minute dial takes steps of five; dragging the hand sets
// any minute. The numbers in the head switch between the two dials.

interface Props {
  /** "HH:MM", 24 hours. */
  value: string;
  onChange: (value: string) => void;
  /** Names the field for assistive technology, e.g. "Start time". */
  label: string;
  disabled?: boolean;
}

export function TimeField({ value, onChange, label, disabled }: Props) {
  const [open, setOpen] = useState(false);
  return (
    <>
      <button
        type="button"
        className="time-field"
        disabled={disabled}
        aria-haspopup="dialog"
        aria-label={`${label}, ${value}`}
        onClick={() => setOpen(true)}
      >
        <span>{value}</span>
        <Clock aria-hidden size={18} />
      </button>
      {open && (
        <ClockDialog
          title={label}
          value={value}
          onCancel={() => setOpen(false)}
          onConfirm={(next) => { setOpen(false); onChange(next); }}
        />
      )}
    </>
  );
}

interface DialogProps {
  title: string;
  value: string;
  onCancel: () => void;
  onConfirm: (value: string) => void;
}

function ClockDialog({ title, value, onCancel, onConfirm }: DialogProps) {
  const titleId = useId();
  const [{ hour, minute }, setTime] = useState(() => parseTime(value));
  const [mode, setMode] = useState<DialMode>('hour');
  const dial = useRef<HTMLDivElement>(null);
  // Whether the finger has moved since it went down: a tap on the minute dial snaps to five.
  const gesture = useRef<{ startX: number; startY: number; moved: boolean } | null>(null);

  useEffect(() => { dial.current?.focus(); }, [mode]);

  // Escape closes this dialog only, not the form beneath it.
  useEffect(() => {
    function onKey(e: KeyboardEvent) {
      if (e.key !== 'Escape') return;
      e.stopImmediatePropagation();
      onCancel();
    }
    window.addEventListener('keydown', onKey, true);
    return () => window.removeEventListener('keydown', onKey, true);
  }, [onCancel]);

  function read(e: ReactPointerEvent<HTMLDivElement>, tap: boolean) {
    const box = e.currentTarget.getBoundingClientRect();
    const radius = box.width / 2;
    const dx = e.clientX - (box.left + radius);
    const dy = e.clientY - (box.top + radius);
    const distance = Math.hypot(dx, dy) / radius;
    // The very centre points nowhere.
    if (distance < 0.12) return;
    if (mode === 'hour') setTime((t) => ({ ...t, hour: hourAt(dx, dy, distance) }));
    else setTime((t) => ({ ...t, minute: minuteAt(dx, dy, tap ? 5 : 1) }));
  }

  function onPointerDown(e: ReactPointerEvent<HTMLDivElement>) {
    e.currentTarget.setPointerCapture(e.pointerId);
    gesture.current = { startX: e.clientX, startY: e.clientY, moved: false };
    read(e, true);
  }

  function onPointerMove(e: ReactPointerEvent<HTMLDivElement>) {
    const g = gesture.current;
    if (!g) return;
    if (!g.moved && Math.hypot(e.clientX - g.startX, e.clientY - g.startY) > 6) g.moved = true;
    if (g.moved) read(e, false);
  }

  function onPointerUp() {
    if (!gesture.current) return;
    gesture.current = null;
    // The hour is settled when the finger lifts: on to the minutes.
    if (mode === 'hour') setMode('minute');
  }

  function onKeyDown(e: ReactKeyboardEvent<HTMLDivElement>) {
    const step = e.key === 'ArrowUp' || e.key === 'ArrowRight' ? 1 : e.key === 'ArrowDown' || e.key === 'ArrowLeft' ? -1 : 0;
    if (step !== 0) {
      e.preventDefault();
      if (mode === 'hour') setTime((t) => ({ ...t, hour: (t.hour + step + 24) % 24 }));
      else setTime((t) => ({ ...t, minute: (t.minute + step + 60) % 60 }));
    } else if (e.key === 'Enter') {
      e.preventDefault();
      if (mode === 'hour') setMode('minute');
      else onConfirm(formatTime(hour, minute));
    }
  }

  const selected = mode === 'hour' ? hour : minute;
  const hand = positionOf(mode, selected);
  const tip = offsetOf(hand.angle, hand.ring);
  const labels = labelsOf(mode);
  // A minute between two numbers has no number under the hand: the hand's end then shows a dot.
  const onLabel = labels.some((l) => l.value === selected);

  return (
    <div className="modal-overlay clock-overlay" onClick={(e) => e.target === e.currentTarget && onCancel()}>
      <div className="clock-dialog" role="dialog" aria-modal="true" aria-labelledby={titleId}>
        <div className="clock-title" id={titleId}>{title}</div>

        <div className="clock-head">
          <button type="button" className={`clock-part${mode === 'hour' ? ' active' : ''}`} aria-label={`Hour, ${hour}`} aria-pressed={mode === 'hour'} onClick={() => setMode('hour')}>
            {formatTime(hour, minute).slice(0, 2)}
          </button>
          <span aria-hidden>:</span>
          <button type="button" className={`clock-part${mode === 'minute' ? ' active' : ''}`} aria-label={`Minute, ${minute}`} aria-pressed={mode === 'minute'} onClick={() => setMode('minute')}>
            {formatTime(hour, minute).slice(3)}
          </button>
        </div>

        <div
          ref={dial}
          className="clock-dial"
          tabIndex={0}
          role="slider"
          aria-label={mode === 'hour' ? 'Hour' : 'Minute'}
          aria-valuemin={0}
          aria-valuemax={mode === 'hour' ? 23 : 59}
          aria-valuenow={selected}
          onPointerDown={onPointerDown}
          onPointerMove={onPointerMove}
          onPointerUp={onPointerUp}
          onPointerCancel={() => { gesture.current = null; }}
          onKeyDown={onKeyDown}
        >
          <svg className="clock-hand" viewBox="-1 -1 2 2" aria-hidden>
            <line x1={0} y1={0} x2={tip.x} y2={tip.y} />
            <circle cx={0} cy={0} r={0.03} />
            <circle className="clock-hand-end" cx={tip.x} cy={tip.y} r={0.14} />
            {!onLabel && <circle className="clock-hand-dot" cx={tip.x} cy={tip.y} r={0.025} />}
          </svg>
          {labels.map((l) => {
            const at = offsetOf(l.angle, l.ring);
            return (
              <span
                key={l.value}
                aria-hidden
                className={`clock-number${l.value === selected ? ' selected' : ''}${l.ring < 0.7 ? ' inner' : ''}`}
                style={{ left: `${50 + at.x * 50}%`, top: `${50 + at.y * 50}%` }}
              >
                {l.text}
              </span>
            );
          })}
        </div>

        <div className="clock-actions">
          <button type="button" className="btn-secondary" onClick={onCancel}>Cancel</button>
          <button type="button" className="btn-primary" onClick={() => onConfirm(formatTime(hour, minute))}>OK</button>
        </div>
      </div>
    </div>
  );
}
