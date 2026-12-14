// How the dashboard writes its numbers.

/** Watts as kilowatts to one decimal, without the unit: 4600 becomes "4.6". */
export function kw(watts: number): string {
  const value = Math.round(Math.abs(watts) / 100) / 10;
  return value.toFixed(1);
}

/** True when a power is too small to show as anything but "0.0". */
export function negligible(watts: number | null | undefined): boolean {
  return watts == null || Math.abs(watts) < 50;
}
