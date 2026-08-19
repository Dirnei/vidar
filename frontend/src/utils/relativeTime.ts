// Coarse relative time for "last updated" labels: seconds under a minute,
// then the largest single unit ("6 days ago"), matching the backend's coarse reasons.
// Trailing 'Z' or a +/-HH:MM (or +/-HHMM) offset — anything else is a naive timestamp the backend
// means as UTC. Matching '+' alone mangled negative offsets ("…-05:00" + "Z" => NaN => no label).
const HAS_TIMEZONE = /(?:Z|[+-]\d{2}:?\d{2})$/;

export function relativeTimeAgo(iso: string | null | undefined): string | null {
  if (!iso) return null;
  const then = Date.parse(HAS_TIMEZONE.test(iso) ? iso : `${iso}Z`);
  if (Number.isNaN(then)) return null;
  const seconds = Math.max(0, Math.floor((Date.now() - then) / 1000));
  if (seconds < 60) return 'just now';
  const minutes = Math.floor(seconds / 60);
  if (minutes < 60) return `${minutes} minute${minutes === 1 ? '' : 's'} ago`;
  const hours = Math.floor(minutes / 60);
  if (hours < 24) return `${hours} hour${hours === 1 ? '' : 's'} ago`;
  const days = Math.floor(hours / 24);
  return `${days} day${days === 1 ? '' : 's'} ago`;
}
