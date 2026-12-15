import type { CalendarEvent, EnergySummary, EnergyToday } from '../types';
import { ApiError } from './client';

// The reads of the dashboard. They are reads only: what a notice's button does is an ordinary
// device command (`sendCommand`).

async function get<T>(path: string): Promise<T> {
  const res = await fetch(`/api${path}`, { headers: { Accept: 'application/json' } });
  if (!res.ok) throw new ApiError(`${res.status} ${res.statusText}`, res.status);
  return res.json() as Promise<T>;
}

export function getEnergySummary(): Promise<EnergySummary> {
  return get('/energy/summary');
}

export function getEnergyToday(): Promise<EnergyToday> {
  return get('/energy/today');
}

/** The path of a calendar's events between two instants. The range is part of the path: the host relays no query string. */
export function calendarEventsPath(deviceId: string, from: Date, to: Date): string {
  const range = `${encodeURIComponent(from.toISOString())}/${encodeURIComponent(to.toISOString())}`;
  return `/devices/${encodeURIComponent(deviceId)}/resources/events/${range}`;
}

/** The occurrences of one calendar between two instants, at most 31 days apart. */
export function getCalendarEvents(deviceId: string, from: Date, to: Date): Promise<CalendarEvent[]> {
  return get(calendarEventsPath(deviceId, from, to));
}

/** An event as the events resource takes it: instants, or dates with an exclusive end when all day. */
export interface CalendarEventPayload {
  title: string;
  allDay: boolean;
  start: string;
  end: string;
  location?: string;
  description?: string;
}

// An event's id may hold any character, so it is one base64url path segment.
function eventSegment(id: string): string {
  const bytes = new TextEncoder().encode(id);
  let binary = '';
  bytes.forEach((b) => { binary += String.fromCharCode(b); });
  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

async function write(method: 'POST' | 'DELETE', path: string, body?: CalendarEventPayload): Promise<void> {
  const res = await fetch(`/api${path}`, {
    method,
    headers: body ? { 'Content-Type': 'application/json' } : undefined,
    body: body ? JSON.stringify(body) : undefined,
  });
  if (res.ok) return;
  // The calendar's integration says in plain words why it could not do it.
  const reason = (await res.text().catch(() => '')).trim();
  throw new ApiError(reason || `${res.status} ${res.statusText}`, res.status);
}

const eventsOf = (deviceId: string) => `/devices/${encodeURIComponent(deviceId)}/resources/events`;

export function createCalendarEvent(deviceId: string, event: CalendarEventPayload): Promise<void> {
  return write('POST', eventsOf(deviceId), event);
}

export function updateCalendarEvent(deviceId: string, eventId: string, event: CalendarEventPayload): Promise<void> {
  return write('POST', `${eventsOf(deviceId)}/${eventSegment(eventId)}`, event);
}

/** Removes an event; one that repeats goes with all its repetitions. */
export function deleteCalendarEvent(deviceId: string, eventId: string): Promise<void> {
  return write('DELETE', `${eventsOf(deviceId)}/${eventSegment(eventId)}`);
}
