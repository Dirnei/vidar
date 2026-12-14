import { useCallback, useEffect, useRef, useState } from 'react';
import type React from 'react';
import { Gesture, HOLD_MS, valueAfterDrag, type GestureAxis, type GestureEffect } from './gesture';

interface Options {
  axis: GestureAxis;
  /** True for a control that slides only after it has been held (room control zones). */
  requireHold: boolean;
  /** False while the control cannot slide (device off, unreachable, nothing to adjust). */
  canSlide: boolean;
  /** The value a drag starts from. */
  value: number;
  min: number;
  max: number;
  step?: number;
  onTap?: () => void;
  /** Called once, on release, with the value the drag ended on. */
  onCommit?: (value: number) => void;
}

export interface ValueGesture<E extends HTMLElement> {
  ref: React.RefObject<E | null>;
  handlers: {
    onPointerDown: (e: React.PointerEvent<E>) => void;
    onPointerMove: (e: React.PointerEvent<E>) => void;
    onPointerUp: (e: React.PointerEvent<E>) => void;
    onPointerCancel: (e: React.PointerEvent<E>) => void;
    onClick: (e: React.MouseEvent<E>) => void;
    onContextMenu: (e: React.MouseEvent<E>) => void;
  };
  /** The value under the finger while dragging; nothing has been sent for it. */
  draft: number | null;
  /** True from the moment the control acts as a slider until the finger lifts. */
  sliding: boolean;
}

/**
 * Wires a control to the gesture in gesture.ts. A tap arrives as the element's click, so that a
 * keyboard and a pointer take the same path; a drag keeps its value here as a draft and hands it
 * over once, on release.
 */
export function useValueGesture<E extends HTMLElement>(options: Options): ValueGesture<E> {
  const ref = useRef<E | null>(null);
  const [draft, setDraft] = useState<number | null>(null);
  const [sliding, setSliding] = useState(false);

  // The handlers outlive a render; they read the options of the latest one.
  const latest = useRef(options);
  useEffect(() => { latest.current = options; });

  const run = useRef({
    gesture: new Gesture({ axis: options.axis, requireHold: options.requireHold }),
    start: 0,
    size: 0,
    draft: null as number | null,
    hold: null as ReturnType<typeof setTimeout> | null,
    // The click that follows a gesture which was not a tap must not count as one.
    swallowClick: false,
  });

  const reset = useCallback(() => {
    run.current.draft = null;
    setDraft(null);
    setSliding(false);
  }, []);

  const apply = useCallback((effect: GestureEffect) => {
    const r = run.current;
    const o = latest.current;
    switch (effect.type) {
      case 'arm':
        r.swallowClick = true;
        if (o.canSlide) setSliding(true);
        break;
      case 'drag': {
        r.swallowClick = true;
        if (!o.canSlide) break;
        const value = valueAfterDrag(r.start, effect.delta, r.size, o.min, o.max, o.step ?? 1);
        r.draft = value;
        setDraft(value);
        setSliding(true);
        break;
      }
      case 'commit': {
        const value = r.draft;
        reset();
        if (value !== null && o.canSlide) o.onCommit?.(value);
        break;
      }
      case 'abandon':
        r.swallowClick = true;
        reset();
        break;
      case 'release':
        reset();
        break;
      default:
        break;
    }
  }, [reset]);

  const clearHold = () => {
    if (run.current.hold) clearTimeout(run.current.hold);
    run.current.hold = null;
  };

  useEffect(() => () => clearHold(), []);

  // A zone slides up and down, the direction the page scrolls in. Once it has become a slider
  // the page must stay put, and only a non-passive touch listener can stop a scroll that
  // `touch-action` has already allowed.
  useEffect(() => {
    const el = ref.current;
    if (!el || !options.requireHold) return;
    const stopScroll = (e: TouchEvent) => {
      const phase = run.current.gesture.phase;
      if ((phase === 'armed' || phase === 'dragging') && e.cancelable) e.preventDefault();
    };
    el.addEventListener('touchmove', stopScroll, { passive: false });
    return () => el.removeEventListener('touchmove', stopScroll);
  }, [options.requireHold]);

  const handlers: ValueGesture<E>['handlers'] = {
    onPointerDown: (e) => {
      if (e.pointerType === 'mouse' && e.button !== 0) return;
      const r = run.current;
      const o = latest.current;
      const rect = e.currentTarget.getBoundingClientRect();
      r.start = o.value;
      r.size = o.axis === 'x' ? rect.width : rect.height;
      r.draft = null;
      r.swallowClick = false;
      try { e.currentTarget.setPointerCapture(e.pointerId); } catch { /* pointer already gone */ }
      r.gesture.down(e.clientX, e.clientY);
      clearHold();
      if (o.requireHold) r.hold = setTimeout(() => apply(r.gesture.holdElapsed()), HOLD_MS);
    },
    onPointerMove: (e) => {
      if (run.current.gesture.phase === 'idle') return;
      apply(run.current.gesture.move(e.clientX, e.clientY));
    },
    onPointerUp: () => {
      clearHold();
      apply(run.current.gesture.up());
    },
    onPointerCancel: () => {
      clearHold();
      apply(run.current.gesture.cancel());
    },
    onClick: (e) => {
      const r = run.current;
      if (r.swallowClick) {
        r.swallowClick = false;
        e.preventDefault();
        return;
      }
      latest.current.onTap?.();
    },
    // A long press must become a slider, not the browser's context menu.
    onContextMenu: (e) => {
      if (latest.current.requireHold) e.preventDefault();
    },
  };

  return { ref, handlers, draft, sliding };
}
