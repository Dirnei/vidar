import { describe, expect, it } from 'vitest';
import type { CalendarEvent } from '../types';
import {
  dateOfKey, draftOf, draftProblem, eventsByDay, eventTime, keyOf, monthGridStart, newDraft, payloadOf,
} from './calendarMonth';

const local = (y: number, m: number, d: number, h = 0, min = 0) => new Date(y, m - 1, d, h, min);

const timed = (id: string, start: Date, end: Date, title = id): CalendarEvent =>
  ({ id, title, start: start.toISOString(), end: end.toISOString(), allDay: false });

const allDay = (id: string, start: string, end: string): CalendarEvent =>
  ({ id, title: id, start, end, allDay: true });

describe('monthGridStart', () => {
  it('is the Monday on or before the 1st', () => {
    expect(keyOf(monthGridStart(2026, 11))).toBe('2026-11-30'); // December 2026 begins on a Tuesday
    expect(keyOf(monthGridStart(2027, 1))).toBe('2027-02-01'); // February 2027 begins on a Monday
    expect(keyOf(monthGridStart(2026, 10))).toBe('2026-10-26'); // November 2026 begins on a Sunday
  });
});

describe('eventsByDay', () => {
  const first = local(2026, 11, 30);

  it('puts a timed event on its local day', () => {
    const days = eventsByDay([timed('dinner', local(2026, 12, 15, 18), local(2026, 12, 15, 20))], first, 42);
    expect(days['2026-12-15'].map((e) => e.id)).toEqual(['dinner']);
    expect(days['2026-12-16']).toEqual([]);
  });

  it('puts an event that spans days on each of them, but not on the day it ends at midnight', () => {
    const days = eventsByDay([timed('trip', local(2026, 12, 15, 22), local(2026, 12, 17, 0))], first, 42);
    expect(Object.keys(days).filter((k) => days[k].length)).toEqual(['2026-12-15', '2026-12-16']);
  });

  it('keeps an all-day event on its dates, the end exclusive', () => {
    const days = eventsByDay([allDay('holiday', '2026-12-24', '2026-12-27')], first, 42);
    expect(Object.keys(days).filter((k) => days[k].length)).toEqual(['2026-12-24', '2026-12-25', '2026-12-26']);
  });

  it('lists all-day events first, then by start, and each occurrence once', () => {
    const late = timed('late', local(2026, 12, 15, 20), local(2026, 12, 15, 21));
    const early = timed('early', local(2026, 12, 15, 8), local(2026, 12, 15, 9));
    const days = eventsByDay([late, allDay('whole', '2026-12-15', '2026-12-16'), early, late], first, 42);
    expect(days['2026-12-15'].map((e) => e.id)).toEqual(['whole', 'early', 'late']);
  });
});

describe('eventTime', () => {
  it('says the times of an event within a day', () => {
    expect(eventTime(timed('a', local(2026, 12, 15, 9, 5), local(2026, 12, 15, 10, 30)), '2026-12-15')).toBe('09:05 – 10:30');
  });

  it('says from and until on the first and last day of a longer one', () => {
    const trip = timed('trip', local(2026, 12, 15, 22), local(2026, 12, 17, 11));
    expect(eventTime(trip, '2026-12-15')).toBe('from 22:00');
    expect(eventTime(trip, '2026-12-16')).toBe('all day');
    expect(eventTime(trip, '2026-12-17')).toBe('until 11:00');
  });

  it('says all day for an all-day event', () => {
    expect(eventTime(allDay('h', '2026-12-24', '2026-12-25'), '2026-12-24')).toBe('all day');
  });
});

describe('drafts', () => {
  it('starts a new event at the next full hour today and at nine on another day', () => {
    expect(newDraft('2026-12-15', local(2026, 12, 15, 14, 20))).toMatchObject({ startTime: '15:00', endTime: '16:00', endDate: '2026-12-15' });
    expect(newDraft('2026-12-20', local(2026, 12, 15, 14, 20))).toMatchObject({ startTime: '09:00', endTime: '10:00' });
    expect(newDraft('2026-12-15', local(2026, 12, 15, 23, 30))).toMatchObject({ startTime: '23:00', endTime: '23:59' });
  });

  it('turns a timed event into fields and back into the same instants', () => {
    const event = timed('dinner', local(2026, 12, 15, 18, 30), local(2026, 12, 15, 20), 'Dinner');
    const draft = draftOf({ ...event, location: 'Home', description: 'Wine' });
    expect(draft).toMatchObject({ startDate: '2026-12-15', startTime: '18:30', endDate: '2026-12-15', endTime: '20:00', location: 'Home' });
    expect(payloadOf(draft)).toEqual({
      title: 'Dinner', allDay: false, start: event.start, end: event.end, location: 'Home', description: 'Wine',
    });
  });

  it('shows the last day of an all-day event and sends the day after as its end', () => {
    const draft = draftOf(allDay('holiday', '2026-12-24', '2026-12-27'));
    expect(draft).toMatchObject({ allDay: true, startDate: '2026-12-24', endDate: '2026-12-26' });
    expect(payloadOf(draft)).toEqual({ title: 'holiday', allDay: true, start: '2026-12-24', end: '2026-12-27' });
  });

  it('names what is wrong with a draft', () => {
    const draft = newDraft('2026-12-15', local(2026, 12, 15, 9));
    expect(draftProblem(draft)).toBe('Give the event a title');
    expect(draftProblem({ ...draft, title: 'x' })).toBeNull();
    expect(draftProblem({ ...draft, title: 'x', endTime: '08:00' })).toBe('The event ends before it starts');
    expect(draftProblem({ ...draft, title: 'x', allDay: true, endDate: '2026-12-14' })).toBe('The event ends before it starts');
  });

  it('reads a day key as a local date', () => {
    expect(dateOfKey('2026-12-15').getDate()).toBe(15);
  });
});
