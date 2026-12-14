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
