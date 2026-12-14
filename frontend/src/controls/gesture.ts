// The gesture of a value control, kept apart from rendering and from the DOM so that it can be
// tested with plain numbers.
//
//   idle --down--> pressed
//   pressed --up--> tap
//   pressed --moves along its axis (no hold needed)--> dragging        cards
//   pressed --held--> armed --moves--> dragging                        room control zones
//   pressed --moves before the hold--> abandoned (the page scrolls)    room control zones
//   dragging --up--> commit
//   anything --cancel--> idle, nothing is sent
//
// A control that slides sideways needs no hold: a sideways drag cannot be mistaken for
// scrolling. One that slides up and down would fight the page for every swipe, so it only
// becomes a slider after it has been held.

export type GestureAxis = 'x' | 'y';

export interface GestureConfig {
  axis: GestureAxis;
  /** True for a control that must be held before it slides. */
  requireHold: boolean;
}

/** How far a finger may wander and still count as a tap. */
export const TAP_SLOP_PX = 6;
/** How far along its axis a card must be dragged before it starts to slide. */
export const DRAG_START_PX = 8;
/** How long a zone must be held before it becomes a slider. */
export const HOLD_MS = 250;

export type GesturePhase = 'idle' | 'pressed' | 'armed' | 'dragging' | 'abandoned';

export type GestureEffect =
  | { type: 'none' }
  | { type: 'tap' }
  /** The control became a slider; nothing has moved yet. */
  | { type: 'arm' }
  /** The finger is `delta` pixels from where it went down; positive means "more". */
  | { type: 'drag'; delta: number }
  /** The drag ended: the one moment a value is sent. */
  | { type: 'commit' }
  /** The gesture ended without a tap or a value: back to what was shown before. */
  | { type: 'release' }
  /** The gesture is not for this control (the page is scrolling). */
  | { type: 'abandon' };

const NONE: GestureEffect = { type: 'none' };

export class Gesture {
  phase: GesturePhase = 'idle';
  private x = 0;
  private y = 0;
  private readonly config: GestureConfig;

  constructor(config: GestureConfig) {
    this.config = config;
  }

  down(x: number, y: number): GestureEffect {
    this.phase = 'pressed';
    this.x = x;
    this.y = y;
    return NONE;
  }

  /** Called once the control has been held for HOLD_MS without moving away. */
  holdElapsed(): GestureEffect {
    if (this.phase !== 'pressed' || !this.config.requireHold) return NONE;
    this.phase = 'armed';
    return { type: 'arm' };
  }

  move(x: number, y: number): GestureEffect {
    const dx = x - this.x;
    const dy = this.y - y; // up is "more"
    const along = this.config.axis === 'x' ? dx : dy;
    const across = this.config.axis === 'x' ? dy : dx;

    switch (this.phase) {
      case 'pressed':
        if (this.config.requireHold) {
          // Moving before the hold has elapsed is a swipe, not a press.
          if (Math.hypot(dx, dy) > TAP_SLOP_PX) {
            this.phase = 'abandoned';
            return { type: 'abandon' };
          }
          return NONE;
        }
        if (Math.abs(along) > DRAG_START_PX && Math.abs(along) >= Math.abs(across)) {
          this.phase = 'dragging';
          return { type: 'drag', delta: along };
        }
        if (Math.abs(across) > DRAG_START_PX) {
          this.phase = 'abandoned';
          return { type: 'abandon' };
        }
        return NONE;
      case 'armed':
        this.phase = 'dragging';
        return { type: 'drag', delta: along };
      case 'dragging':
        return { type: 'drag', delta: along };
      default:
        return NONE;
    }
  }

  up(): GestureEffect {
    const phase = this.phase;
    this.phase = 'idle';
    if (phase === 'pressed') return { type: 'tap' };
    if (phase === 'dragging') return { type: 'commit' };
    if (phase === 'armed') return { type: 'release' };
    return NONE;
  }

  cancel(): GestureEffect {
    const phase = this.phase;
    this.phase = 'idle';
    return phase === 'armed' || phase === 'dragging' ? { type: 'release' } : NONE;
  }
}

/** The value a drag of `delta` pixels over a control of `size` pixels leads to. */
export function valueAfterDrag(start: number, delta: number, size: number, min: number, max: number, step = 1): number {
  if (size <= 0) return start;
  const raw = start + (delta / size) * (max - min);
  const stepped = Math.round(raw / step) * step;
  return Math.max(min, Math.min(max, stepped));
}
