import { useCallback, useEffect, useMemo, useState } from 'react';
import type { CalendarEvent, Device } from '../types';
import { getCalendarEvents } from '../api/dashboard';
import { subscribeDeviceState, subscribeSseReconnect } from '../api/sse';
import { useCoalescedReload } from '../utils/coalesce';
import { isUnreachable } from '../home/roomSummary';
import { addDays, AGENDA_DAYS, buildAgenda, calendarColor, startOfDay, type AgendaDay } from '../dashboard/agenda';

export interface AgendaCalendar {
  id: string;
  name: string;
  color: string;
  unreachable: boolean;
}

export interface AgendaData {
  days: AgendaDay[];
  calendars: AgendaCalendar[];
  /** False until every calendar has answered once, or failed to. */
  loaded: boolean;
}

/** Events are also re-read on a timer: not every change on the server moves a device value. */
const RELOAD_MS = 10 * 60_000;

/**
 * Runs `load` once and again when one of the calendars reports a change, when the event stream
 * comes back, and on the timer. Without calendars it does nothing.
 */
function useAgendaReload(load: () => Promise<void>, idList: string): void {
  const schedule = useCoalescedReload(load);
  useEffect(() => {
    if (!idList) return;
    void load();
    const ids = idList.split(',');
    const timer = setInterval(() => schedule(), RELOAD_MS);
    const unsubs = [
      subscribeDeviceState((evt) => {
        if (ids.includes(evt.deviceId)) schedule();
      }),
      subscribeSseReconnect(() => schedule()),
    ];
    return () => {
      clearInterval(timer);
      unsubs.forEach((u) => u());
    };
  }, [idList, load, schedule]);
}

/**
 * The agenda of the given calendar devices for today and the days after. Events are read from
 * each calendar's `events` resource, again when one of the calendars reports a change, and at
 * least every ten minutes. What was last read stays shown while a calendar cannot answer.
 */
export function useAgenda(calendarDevices: Device[], now: Date): AgendaData {
  const [events, setEvents] = useState<Record<string, CalendarEvent[]>>({});
  const [loaded, setLoaded] = useState(false);

  // The ids as one string: the device list is a new array on every reload of the page.
  const idList = calendarDevices.map((d) => d.id).join(',');
  const dayStart = startOfDay(now).getTime();

  const load = useCallback(async () => {
    const ids = idList ? idList.split(',') : [];
    const from = new Date(dayStart);
    const to = addDays(from, AGENDA_DAYS);
    const results = await Promise.all(ids.map(async (id) => {
      try {
        const list = await getCalendarEvents(id, from, to);
        return [id, Array.isArray(list) ? list : []] as const;
      } catch {
        return null;
      }
    }));
    setEvents((previous) => {
      const next: Record<string, CalendarEvent[]> = {};
      ids.forEach((id, i) => {
        const result = results[i];
        // A calendar that did not answer keeps what it said last.
        if (result) next[id] = result[1];
        else if (previous[id]) next[id] = previous[id];
      });
      return next;
    });
    setLoaded(true);
  }, [idList, dayStart]);

  useAgendaReload(load, idList);

  const calendars = useMemo<AgendaCalendar[]>(
    () => calendarDevices.map((d) => ({
      id: d.id,
      name: d.name,
      color: calendarColor(d.id, d.metadata?.color),
      unreachable: isUnreachable(d),
    })),
    [calendarDevices],
  );

  const days = useMemo(
    () => buildAgenda(
      calendars.map((c) => ({ calendarId: c.id, calendarName: c.name, color: c.color, events: events[c.id] ?? [] })),
      now,
    ),
    [calendars, events, now],
  );

  return { days, calendars, loaded: loaded || !idList };
}
