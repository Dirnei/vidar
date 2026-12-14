import { describe, expect, it } from 'vitest';
import type { CalendarEvent } from '../types';
import { buildAgenda, calendarColor, CALENDAR_COLORS, longDate, type AgendaSource } from './agenda';

// Monday, 7 December 2026, 14:20 local time. Timed events are written as local times and handed
// over as the UTC instants the integration serves, so the tests hold in any time zone.
const NOW = new Date(2026, 11, 7, 14, 20);
const local = (day: number, hour: number, minute = 0) => new Date(2026, 11, day, hour, minute).toISOString();

let nextId = 0;
const timed = (title: string, day: number, from: [number, number], to: [number, number] | null, location?: string): CalendarEvent => {
  const start = local(day, from[0], from[1]);
  return { id: `e${nextId++}`, title, start, end: to ? local(day, to[0], to[1]) : start, allDay: false, location };
};
const allDay = (title: string, start: string, end: string): CalendarEvent =>
  ({ id: `e${nextId++}`, title, start, end, allDay: true });

const source = (calendarId: string, color: string, events: CalendarEvent[]): AgendaSource =>
  ({ calendarId, calendarName: calendarId, color, events });

const titles = (events: { title: string }[]) => events.map((e) => e.title);

describe('buildAgenda', () => {
  it('lists three days and names them', () => {
    const days = buildAgenda([], NOW);
    expect(days.map((d) => [d.key, d.label, d.sub])).toEqual([
      ['2026-12-07', 'Today', 'Monday'],
      ['2026-12-08', 'Tomorrow', 'Tuesday'],
      ['2026-12-09', 'Wednesday', '9 December'],
    ]);
    expect(days.every((d) => d.events.length === 0)).toBe(true);
  });

  it('merges calendars and orders a day by start, each event in its calendar colour', () => {
    const days = buildAgenda([
      source('work', '#7FB2E5', [timed('Workshop', 8, [9, 0], [12, 0], 'Office, room 2')]),
      source('family', '#D9A4D4', [timed('Dinner', 8, [19, 0], null), timed('Breakfast', 8, [7, 0], [7, 30])]),
    ], NOW);
    const tomorrow = days[1].events;
    expect(titles(tomorrow)).toEqual(['Breakfast', 'Workshop', 'Dinner']);
    expect(tomorrow.map((e) => e.color)).toEqual(['#D9A4D4', '#7FB2E5', '#D9A4D4']);
    expect(tomorrow[1]).toMatchObject({ time: '09:00', endTime: '12:00', location: 'Office, room 2', calendarName: 'work' });
    // An event without an end shows its start only.
    expect(tomorrow[2]).toMatchObject({ time: '19:00', endTime: null, location: null });
    expect(days[0].events).toEqual([]);
    expect(days[2].events).toEqual([]);
  });

  it('puts all-day events of a day after its timed events', () => {
    const days = buildAgenda([source('home', '#F3BE6C', [
      allDay('Paper bin collection', '2026-12-07', '2026-12-08'),
      timed('Football training', 7, [17, 30], [18, 30]),
      allDay('Advent', '2026-12-07', '2026-12-08'),
    ])], NOW);
    expect(titles(days[0].events)).toEqual(['Football training', 'Advent', 'Paper bin collection']);
    expect(days[0].events[1]).toMatchObject({ allDay: true, time: 'all day', endTime: null });
  });

  it('keeps an all-day event on its dates: the end is exclusive', () => {
    const days = buildAgenda([source('home', '#F3BE6C', [
      allDay('One day', '2026-12-08', '2026-12-09'),
      allDay('Holiday', '2026-12-08', '2026-12-12'),
      allDay('Yesterday', '2026-12-06', '2026-12-07'),
    ])], NOW);
    expect(titles(days[0].events)).toEqual([]);
    expect(titles(days[1].events)).toEqual(['Holiday', 'One day']);
    expect(titles(days[2].events)).toEqual(['Holiday']);
  });

  it('dims what is over today and highlights what is running', () => {
    const days = buildAgenda([source('work', '#7FB2E5', [
      timed('Stand-up', 7, [8, 30], [9, 15]),
      timed('Chimney sweep', 7, [14, 0], [15, 0]),
      timed('Football training', 7, [17, 30], [18, 30]),
      timed('Reminder', 7, [10, 0], null),
      allDay('Paper bin collection', '2026-12-07', '2026-12-08'),
      timed('Early tomorrow', 8, [6, 0], [7, 0]),
    ])], NOW);
    const flags = Object.fromEntries(days[0].events.map((e) => [e.title, [e.past, e.running]]));
    expect(flags).toEqual({
      'Stand-up': [true, false],
      Reminder: [true, false],
      'Chimney sweep': [false, true],
      'Football training': [false, false],
      'Paper bin collection': [false, false],
    });
    expect(days[1].events[0]).toMatchObject({ past: false, running: false });
  });

  it('flips running to past when the end passes', () => {
    const events = [timed('Chimney sweep', 7, [14, 0], [15, 0])];
    const at = (h: number, m: number) => buildAgenda([source('home', '#F3BE6C', events)], new Date(2026, 11, 7, h, m))[0].events[0];
    expect(at(13, 59)).toMatchObject({ past: false, running: false });
    expect(at(14, 0)).toMatchObject({ past: false, running: true });
    expect(at(14, 59)).toMatchObject({ past: false, running: true });
    expect(at(15, 0)).toMatchObject({ past: true, running: false });
  });

  it('shows an event that runs over midnight on both days', () => {
    const party: CalendarEvent = { id: 'party', title: 'Party', start: local(7, 21, 0), end: local(8, 2, 0), allDay: false };
    const days = buildAgenda([source('family', '#D9A4D4', [party, timed('Workshop', 8, [9, 0], [12, 0])])], NOW);
    expect(days[0].events[0]).toMatchObject({ time: '21:00', endTime: null });
    expect(titles(days[1].events)).toEqual(['Party', 'Workshop']);
    expect(days[1].events[0]).toMatchObject({ time: 'until 02:00', endTime: null });
    expect(new Set([...days[0].events, ...days[1].events].map((e) => e.key)).size).toBe(3);
  });

  it('skips an event it cannot read', () => {
    const broken: CalendarEvent = { id: 'x', title: 'Broken', start: 'soon', end: 'later', allDay: false };
    expect(buildAgenda([source('home', '#F3BE6C', [broken])], NOW)[0].events).toEqual([]);
  });
});

describe('calendarColor', () => {
  it('uses the colour the server gives, without its alpha', () => {
    expect(calendarColor('a', '#7fb2e5')).toBe('#7FB2E5');
    expect(calendarColor('a', '#D9A4D4FF')).toBe('#D9A4D4');
  });

  it('picks one of the six fixed colours, the same every time, for a calendar without one', () => {
    const id = '2b7e1516-28ae-d2a6-abf7-158809cf4f3c';
    const color = calendarColor(id);
    expect(CALENDAR_COLORS).toContain(color);
    expect(calendarColor(id, null)).toBe(color);
    expect(calendarColor(id, '')).toBe(color);
    expect(calendarColor(id, 'blue')).toBe(color);
  });

  it('spreads calendars over the colours', () => {
    const used = new Set(Array.from({ length: 40 }, (_, i) => calendarColor(`calendar-${i}`)));
    expect(used.size).toBe(CALENDAR_COLORS.length);
  });
});

describe('longDate', () => {
  it('writes the weekday and the date', () => {
    expect(longDate(NOW)).toBe('Monday, 7 December');
  });
});
