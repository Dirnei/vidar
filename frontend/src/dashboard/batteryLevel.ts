// The colour of the battery tile's fill: one flat tone that follows the level from red when the
// battery is empty through amber to green when it is full.

type Rgb = [number, number, number];

const EMPTY: Rgb = [255, 158, 140];
const MIDDLE: Rgb = [243, 190, 108];
const FULL: Rgb = [156, 203, 143];
/** The level at which the fill is plain amber. */
const MIDDLE_AT = 45;

const mix = (a: Rgb, b: Rgb, t: number): Rgb =>
  [0, 1, 2].map((i) => Math.round(a[i] + (b[i] - a[i]) * t)) as Rgb;

/** The fill colour for a battery level in percent, as a CSS colour. */
export function batteryLevelColor(level: number): string {
  const clamped = Math.max(0, Math.min(100, Number.isFinite(level) ? level : 0));
  const [r, g, b] = clamped <= MIDDLE_AT
    ? mix(EMPTY, MIDDLE, clamped / MIDDLE_AT)
    : mix(MIDDLE, FULL, (clamped - MIDDLE_AT) / (100 - MIDDLE_AT));
  return `rgb(${r} ${g} ${b})`;
}
