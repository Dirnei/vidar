import type { CalendarEvent } from '../types';

// The agenda of the calendar widget: the events of the next days across all calendars, grouped
// by local day. Timed events are instants and are placed by the browser's time zone; all-day
// events are dates and stay on their dates wherever the browser is.

export const CALENDAR_CLASS = 'calendar';
export const AGENDA_DAYS = 3;

/** Used for a calendar whose server gives it no colour; all six read on the card gray. */
export const CALENDAR_COLORS = ['#F3BE6C', '#7FB2E5', '#9CCB8F', '#D9A4D4', '#7CCFC2', '#B3A6F0'] as const;

/** The colour of a calendar: its own when it has a usable one, else one of six, stable for its id. */
export function calendarColor(deviceId: string, own?: string | null): string {
  const hex = own?.trim() ?? '';
  // CalDAV servers also send #RRGGBBAA; the alpha is dropped.
  if (/^#[0-9a-f]{6}([0-9a-f]{2})?$/i.test(hex)) return hex.slice(0, 7).toUpperCase();
  let hash = 0x811c9dc5;
  for (let i = 0; i < deviceId.length; i++) {
    hash ^= deviceId.charCodeAt(i);
    hash = Math.imul(hash, 0x01000193);
  }
  return CALENDAR_COLORS[(hash >>> 0) % CALENDAR_COLORS.length];
}

export interface AgendaSource {
  calendarId: string;
  calendarName: string;
  color: string;
  events: CalendarEvent[];
}

export interface AgendaEvent {
  /** Unique within the agenda: an event that spans days appears once per day. */
  key: string;
  calendarId: string;
  calendarName: string;
  color: string;
  title: string;
  location: string | null;
  allDay: boolean;
  /** "14:00", "all day", or "until 11:00" on the last day of an event that began earlier. */
  time: string;
  /** The end, when the event has one that is worth a second line. */
  endTime: string | null;
  /** Today only: the event is over. */
  past: boolean;
  /** Today only: the event has begun and is not over. */
  running: boolean;
}

export interface AgendaDay {
  /** Local date, `YYYY-MM-DD`. */
  key: string;
  /** "Today", "Tomorrow", then the weekday. */
  label: string;
  /** The weekday for today and tomorrow, the date after that. */
  sub: string;
  events: AgendaEvent[];
}

const WEEKDAYS = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];
const MONTHS = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'];

const two = (n: number) => String(n).padStart(2, '0');
const clock = (d: Date) => `${two(d.getHours())}:${two(d.getMinutes())}`;
const dayKey = (d: Date) => `${d.getFullYear()}-${two(d.getMonth() + 1)}-${two(d.getDate())}`;

export function startOfDay(d: Date): Date {
  return new Date(d.getFullYear(), d.getMonth(), d.getDate());
}

export function addDays(d: Date, days: number): Date {
  return new Date(d.getFullYear(), d.getMonth(), d.getDate() + days);
}

/** "Monday, 7 December" */
export function longDate(d: Date): string {
  return `${WEEKDAYS[d.getDay()]}, ${d.getDate()} ${MONTHS[d.getMonth()]}`;
}

/** A date-only value as local midnight; a full timestamp as the instant it is. */
function parse(value: string): Date {
  const date = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value);
  return date ? new Date(Number(date[1]), Number(date[2]) - 1, Number(date[3])) : new Date(value);
}

interface Placed {
  event: AgendaEvent;
  order: number;
}

export function buildAgenda(sources: AgendaSource[], now: Date, days: number = AGENDA_DAYS): AgendaDay[] {
  const today = startOfDay(now);
  const out: AgendaDay[] = [];

  for (let i = 0; i < days; i++) {
    const dayStart = addDays(today, i);
    const dayEnd = addDays(today, i + 1);
    const placed: Placed[] = [];

    for (const source of sources) {
      for (const event of source.events) {
        const start = parse(event.start);
        const parsedEnd = parse(event.end);
        if (Number.isNaN(start.getTime())) continue;
        // An event without a usable end is a moment.
        const end = Number.isNaN(parsedEnd.getTime()) || parsedEnd < start ? start : parsedEnd;
        const moment = end.getTime() === start.getTime();

        const onThisDay = moment
          ? start >= dayStart && start < dayEnd
          : start < dayEnd && end > dayStart;
        if (!onThisDay) continue;

        const beganEarlier = start < dayStart;
        const endsLater = end > dayEnd;
        // A timed event that covers the whole day reads as one that lasts all day.
        const wholeDay = event.allDay || (beganEarlier && endsLater);

        let time: string;
        let endTime: string | null = null;
        if (wholeDay) {
          time = 'all day';
        } else if (beganEarlier) {
          time = `until ${clock(end)}`;
        } else {
          time = clock(start);
          if (!moment && !endsLater) endTime = clock(end);
        }

        const isToday = i === 0;
        placed.push({ event: {
          key: `${source.calendarId}/${event.id}/${dayKey(dayStart)}`,
          calendarId: source.calendarId,
          calendarName: source.calendarName,
          color: source.color,
          title: event.title,
          location: event.location?.trim() || null,
          allDay: wholeDay,
          time,
          endTime,
          past: isToday && !wholeDay && (moment ? start < now : end <= now),
          running: isToday && !wholeDay && !moment && start <= now && end > now,
        },
        // What continues from an earlier day comes first among the timed events.
        order: beganEarlier ? dayStart.getTime() : start.getTime() });
      }
    }

    placed.sort((a, b) =>
      Number(a.event.allDay) - Number(b.event.allDay)
      || a.order - b.order
      || a.event.title.localeCompare(b.event.title)
      || a.event.key.localeCompare(b.event.key));

    out.push({
      key: dayKey(dayStart),
      label: i === 0 ? 'Today' : i === 1 ? 'Tomorrow' : WEEKDAYS[dayStart.getDay()],
      sub: i < 2 ? WEEKDAYS[dayStart.getDay()] : `${dayStart.getDate()} ${MONTHS[dayStart.getMonth()]}`,
      events: placed.map((p) => p.event),
    });
  }

  return out;
}
