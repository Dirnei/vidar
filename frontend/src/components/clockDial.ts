// The geometry of the clock-face time picker: which hour or minute a point on the dial means,
// and where a value sits on it. Angles are measured clockwise from twelve o'clock.

export type DialMode = 'hour' | 'minute';

/** Radii as fractions of the dial's radius. Hours 1–12 sit on the outer ring, 13–00 on the inner. */
export const OUTER_RING = 0.8;
export const INNER_RING = 0.52;
/** Nearer to the centre than this, a point means the inner ring. */
const RING_SPLIT = (OUTER_RING + INNER_RING) / 2;

const two = (n: number) => String(n).padStart(2, '0');

/** Degrees clockwise from twelve o'clock of a point relative to the centre (y grows downwards). */
function angleOf(dx: number, dy: number): number {
  const degrees = (Math.atan2(dx, -dy) * 180) / Math.PI;
  return (degrees + 360) % 360;
}

/**
 * The hour (0–23) a point means. `distance` is the point's distance from the centre as a
 * fraction of the dial's radius.
 */
export function hourAt(dx: number, dy: number, distance: number): number {
  const step = Math.round(angleOf(dx, dy) / 30) % 12; // 0 = twelve o'clock
  if (distance < RING_SPLIT) return step === 0 ? 0 : step + 12; // inner ring: 00, 13 … 23
  return step === 0 ? 12 : step; // outer ring: 12, 1 … 11
}

/** The minute (0–59) a point means; `snap` rounds to that many minutes (5 for a tap). */
export function minuteAt(dx: number, dy: number, snap = 1): number {
  const exact = angleOf(dx, dy) / 6;
  return (Math.round(exact / snap) * snap) % 60;
}

/** Where a value sits: its angle in degrees and its ring as a fraction of the dial's radius. */
export function positionOf(mode: DialMode, value: number): { angle: number; ring: number } {
  if (mode === 'minute') return { angle: value * 6, ring: OUTER_RING };
  return { angle: (value % 12) * 30, ring: value === 0 || value > 12 ? INNER_RING : OUTER_RING };
}

/** The offset from the centre of a position, as fractions of the dial's radius. */
export function offsetOf(angle: number, ring: number): { x: number; y: number } {
  const radians = (angle * Math.PI) / 180;
  return { x: Math.sin(radians) * ring, y: -Math.cos(radians) * ring };
}

/** The numbers drawn on the dial. */
export function labelsOf(mode: DialMode): { value: number; text: string; angle: number; ring: number }[] {
  if (mode === 'minute') {
    return Array.from({ length: 12 }, (_, i) => ({ value: i * 5, text: two(i * 5), ...positionOf('minute', i * 5) }));
  }
  const outer = Array.from({ length: 12 }, (_, i) => i + 1);
  const inner = [0, ...Array.from({ length: 11 }, (_, i) => i + 13)];
  return [...outer, ...inner].map((value) => ({
    value,
    text: value === 0 ? '00' : String(value),
    ...positionOf('hour', value),
  }));
}

/** "HH:MM" as its parts; anything unreadable is midnight. */
export function parseTime(value: string): { hour: number; minute: number } {
  const match = /^(\d{1,2}):(\d{2})/.exec(value);
  if (!match) return { hour: 0, minute: 0 };
  return { hour: Math.min(23, Number(match[1])), minute: Math.min(59, Number(match[2])) };
}

export function formatTime(hour: number, minute: number): string {
  return `${two(hour)}:${two(minute)}`;
}
