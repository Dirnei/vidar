import type { CalendarEvent } from '../types';

// The month view of a calendar: which days it shows, which events fall on which day, and how an
// event is turned into the fields of its form and back. Timed events are instants and are placed
// by the browser's time zone; all-day events are dates and stay on their dates wherever it is.

export const WEEKDAY_COLUMNS = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'] as const;
/** Six weeks: every month fits, and the view keeps its height from month to month. */
export const MONTH_GRID_DAYS = 42;

const MONTHS = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'];
const WEEKDAYS = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];

const two = (n: number) => String(n).padStart(2, '0');

export function addDays(d: Date, days: number): Date {
  return new Date(d.getFullYear(), d.getMonth(), d.getDate() + days);
}

/** Local date as `YYYY-MM-DD`. */
export function keyOf(d: Date): string {
  return `${d.getFullYear()}-${two(d.getMonth() + 1)}-${two(d.getDate())}`;
}

/** The local midnight a day key names. */
export function dateOfKey(key: string): Date {
  const [y, m, d] = key.split('-').map(Number);
  return new Date(y, m - 1, d);
}

const clock = (d: Date) => `${two(d.getHours())}:${two(d.getMinutes())}`;

/** The Monday on or before the 1st of the month. */
export function monthGridStart(year: number, month: number): Date {
  const first = new Date(year, month, 1);
  return addDays(first, -((first.getDay() + 6) % 7));
}

/** "December 2026" */
export function monthTitle(year: number, month: number): string {
  return `${MONTHS[month]} ${year}`;
}

/** "Tuesday, 15 December" */
export function dayTitle(d: Date): string {
  return `${WEEKDAYS[d.getDay()]}, ${d.getDate()} ${MONTHS[d.getMonth()]}`;
}

/** A date-only value as local midnight; a full timestamp as the instant it is. */
function parse(value: string): Date {
  return /^\d{4}-\d{2}-\d{2}$/.test(value) ? dateOfKey(value) : new Date(value);
}

/** The first and the last local day an event is on. */
function span(event: CalendarEvent): { first: Date; last: Date } | null {
  const start = parse(event.start);
  const end = parse(event.end);
  if (Number.isNaN(start.getTime())) return null;
  const first = new Date(start.getFullYear(), start.getMonth(), start.getDate());
  if (Number.isNaN(end.getTime()) || end <= start) return { first, last: first };
  // The end is exclusive: an event that ends at midnight is not on the day that begins then.
  const before = new Date(end.getTime() - 1);
  return { first, last: new Date(before.getFullYear(), before.getMonth(), before.getDate()) };
}

/**
 * The events of each of `days` days from `first`, by day key. An event that spans days is on
 * each of them. All-day events come first, then by start.
 */
export function eventsByDay(events: CalendarEvent[], first: Date, days: number): Record<string, CalendarEvent[]> {
  const out: Record<string, CalendarEvent[]> = {};
  for (let i = 0; i < days; i++) out[keyOf(addDays(first, i))] = [];
  const seen = new Set<string>();
  for (const event of events) {
    // The same occurrence can arrive twice when the range is read in pieces.
    if (seen.has(event.id)) continue;
    seen.add(event.id);
    const on = span(event);
    if (!on) continue;
    for (let day = on.first; day <= on.last; day = addDays(day, 1)) out[keyOf(day)]?.push(event);
  }
  for (const list of Object.values(out)) {
    list.sort((a, b) =>
      Number(b.allDay) - Number(a.allDay)
      || parse(a.start).getTime() - parse(b.start).getTime()
      || a.title.localeCompare(b.title));
  }
  return out;
}

/** When an event is, as said on one of its days: "all day", "14:00 – 15:30", "from 22:00", "until 11:00". */
export function eventTime(event: CalendarEvent, dayKey: string): string {
  if (event.allDay) return 'all day';
  const on = span(event);
  const start = parse(event.start);
  const end = parse(event.end);
  if (!on) return '';
  const begins = keyOf(on.first) === dayKey;
  const ends = keyOf(on.last) === dayKey;
  if (begins && ends) return end > start ? `${clock(start)} – ${clock(end)}` : clock(start);
  if (begins) return `from ${clock(start)}`;
  if (ends) return `until ${clock(end)}`;
  return 'all day';
}

/** The fields of the event form. `endDate` is the last day of an all-day event, not the day after. */
export interface EventDraft {
  title: string;
  allDay: boolean;
  startDate: string;
  startTime: string;
  endDate: string;
  endTime: string;
  location: string;
  description: string;
}

/** A new event on a day: one hour from the next full hour today, from 09:00 on any other day. */
export function newDraft(dayKey: string, now: Date): EventDraft {
  const hour = dayKey === keyOf(now) ? Math.min(now.getHours() + 1, 23) : 9;
  return {
    title: '', allDay: false,
    startDate: dayKey, startTime: `${two(hour)}:00`,
    endDate: dayKey, endTime: hour === 23 ? '23:59' : `${two(hour + 1)}:00`,
    location: '', description: '',
  };
}

export function draftOf(event: CalendarEvent): EventDraft {
  const start = parse(event.start);
  const end = parse(event.end);
  const lastDay = event.allDay ? addDays(end, -1) : end;
  return {
    title: event.title,
    allDay: event.allDay,
    startDate: keyOf(start),
    startTime: event.allDay ? '09:00' : clock(start),
    endDate: keyOf(lastDay < start ? start : lastDay),
    endTime: event.allDay ? '10:00' : clock(end),
    location: event.location ?? '',
    description: event.description ?? '',
  };
}

/** What is wrong with a draft, or null. */
export function draftProblem(draft: EventDraft): string | null {
  if (!draft.title.trim()) return 'Give the event a title';
  if (!draft.startDate || !draft.endDate) return 'Choose the dates';
  if (draft.allDay) return draft.endDate < draft.startDate ? 'The event ends before it starts' : null;
  if (!draft.startTime || !draft.endTime) return 'Choose the times';
  return instant(draft.endDate, draft.endTime) < instant(draft.startDate, draft.startTime)
    ? 'The event ends before it starts'
    : null;
}

function instant(dayKey: string, time: string): Date {
  const [h, m] = time.split(':').map(Number);
  const day = dateOfKey(dayKey);
  return new Date(day.getFullYear(), day.getMonth(), day.getDate(), h, m);
}

/** A draft as the calendar's events resource takes it: instants, or dates with an exclusive end. */
export interface EventPayload {
  title: string;
  allDay: boolean;
  start: string;
  end: string;
  location?: string;
  description?: string;
}

export function payloadOf(draft: EventDraft): EventPayload {
  const payload: EventPayload = draft.allDay
    ? { title: draft.title.trim(), allDay: true, start: draft.startDate, end: keyOf(addDays(dateOfKey(draft.endDate), 1)) }
    : {
      title: draft.title.trim(), allDay: false,
      start: instant(draft.startDate, draft.startTime).toISOString(),
      end: instant(draft.endDate, draft.endTime).toISOString(),
    };
  if (draft.location.trim()) payload.location = draft.location.trim();
  if (draft.description.trim()) payload.description = draft.description.trim();
  return payload;
}
