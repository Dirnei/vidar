import { useCallback, useEffect, useId, useMemo, useState } from 'react';
import type { CSSProperties, FormEvent } from 'react';
import { ChevronLeft, ChevronRight, MapPin, Plus, Repeat } from 'lucide-react';
import type { CalendarEvent, Device } from '../types';
import { createCalendarEvent, deleteCalendarEvent, getCalendarEvents, updateCalendarEvent } from '../api/dashboard';
import { errorMessage } from '../api/client';
import { subscribeDeviceState, subscribeSseReconnect } from '../api/sse';
import { calendarColor } from '../dashboard/agenda';
import {
  addDays, dateOfKey, dayTitle, draftOf, draftProblem, eventsByDay, eventTime, keyOf, MONTH_GRID_DAYS,
  monthGridStart, monthTitle, newDraft, payloadOf, WEEKDAY_COLUMNS, type EventDraft,
} from './calendarMonth';
import { TimeField } from '../components/TimeField';
import './calendar.css';

// The card of a calendar device: a month, the events of the day picked in it, and a form to add,
// change and remove events. It works with any device that has `calendar.*` capabilities and an
// `events` resource; nothing here knows which integration the calendar comes from.

/** The events resource answers at most 31 days at once; the six weeks are read in two halves. */
const HALF = MONTH_GRID_DAYS / 2;

interface Props {
  device: Device;
}

/** A calendar's own colour, unless it is too dark to tell from the card it is drawn on. */
function visible(color: string | undefined): string | undefined {
  const hex = /^#([0-9a-f]{6})/i.exec(color?.trim() ?? '')?.[1];
  if (!hex) return color;
  const [r, g, b] = [0, 2, 4].map((i) => parseInt(hex.slice(i, i + 2), 16));
  return 0.2126 * r + 0.7152 * g + 0.0722 * b < 70 ? undefined : color;
}

type Editing = { kind: 'new'; draft: EventDraft } | { kind: 'existing'; event: CalendarEvent; draft: EventDraft };

export function CalendarCard({ device }: Props) {
  const [today, setToday] = useState(() => keyOf(new Date()));
  const [month, setMonth] = useState(() => { const d = new Date(); return { year: d.getFullYear(), month: d.getMonth() }; });
  const [selected, setSelected] = useState(today);
  const [events, setEvents] = useState<CalendarEvent[]>([]);
  const [loaded, setLoaded] = useState(false);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [editing, setEditing] = useState<Editing | null>(null);

  const color = calendarColor(device.id, visible(device.settings?.color ?? device.metadata?.color));
  const firstMs = monthGridStart(month.year, month.month).getTime();

  const load = useCallback(async () => {
    const first = new Date(firstMs);
    try {
      const halves = await Promise.all([
        getCalendarEvents(device.id, first, addDays(first, HALF)),
        getCalendarEvents(device.id, addDays(first, HALF), addDays(first, MONTH_GRID_DAYS)),
      ]);
      setEvents(halves.flat());
      setLoadError(null);
    } catch (e) {
      setLoadError(errorMessage(e));
    }
    setLoaded(true);
  }, [device.id, firstMs]);

  // Read on showing a month, again when the calendar reports a change or the stream comes back.
  useEffect(() => {
    void load();
    const unsubs = [
      subscribeDeviceState((evt) => { if (evt.deviceId === device.id) void load(); }),
      subscribeSseReconnect(() => void load()),
    ];
    return () => unsubs.forEach((u) => u());
  }, [load, device.id]);

  // "Today" moves at midnight while the page stays open.
  useEffect(() => {
    const timer = setInterval(() => setToday(keyOf(new Date())), 60_000);
    return () => clearInterval(timer);
  }, []);

  const days = useMemo(() => {
    const first = new Date(firstMs);
    const byDay = eventsByDay(events, first, MONTH_GRID_DAYS);
    return Array.from({ length: MONTH_GRID_DAYS }, (_, i) => {
      const date = addDays(first, i);
      const key = keyOf(date);
      return { key, date, inMonth: date.getMonth() === month.month, events: byDay[key] ?? [] };
    });
  }, [events, firstMs, month.month]);

  const selectedDay = days.find((d) => d.key === selected);
  const viewingToday = month.year === dateOfKey(today).getFullYear() && month.month === dateOfKey(today).getMonth();

  function showMonth(year: number, monthIndex: number) {
    const d = new Date(year, monthIndex, 1);
    setMonth({ year: d.getFullYear(), month: d.getMonth() });
    // The picked day follows the month: today in the current one, else its first day.
    const now = dateOfKey(today);
    setSelected(d.getFullYear() === now.getFullYear() && d.getMonth() === now.getMonth() ? today : keyOf(d));
  }

  function pick(key: string, inMonth: boolean) {
    setSelected(key);
    if (!inMonth) {
      const d = dateOfKey(key);
      setMonth({ year: d.getFullYear(), month: d.getMonth() });
    }
  }

  return (
    <section className="cal" aria-label={`Calendar ${device.name}`} style={{ '--c': color } as CSSProperties}>
      <div className="cal-month">
        <header className="cal-head">
          <h2>{monthTitle(month.year, month.month)}</h2>
          <div className="cal-nav">
            {!viewingToday && (
              <button type="button" className="cal-today" onClick={() => showMonth(dateOfKey(today).getFullYear(), dateOfKey(today).getMonth())}>
                Today
              </button>
            )}
            <button type="button" className="icon-button" aria-label="Previous month" onClick={() => showMonth(month.year, month.month - 1)}>
              <ChevronLeft aria-hidden size={20} />
            </button>
            <button type="button" className="icon-button" aria-label="Next month" onClick={() => showMonth(month.year, month.month + 1)}>
              <ChevronRight aria-hidden size={20} />
            </button>
          </div>
        </header>

        <div className="cal-grid" role="grid" aria-label={monthTitle(month.year, month.month)}>
          {WEEKDAY_COLUMNS.map((name) => <span key={name} className="cal-weekday" role="columnheader">{name}</span>)}
          {days.map((day) => {
            const count = day.events.length;
            const classes = ['cal-day', day.inMonth ? '' : 'other', day.key === today ? 'today' : '', day.key === selected ? 'picked' : '']
              .filter(Boolean).join(' ');
            return (
              <button
                key={day.key}
                type="button"
                role="gridcell"
                className={classes}
                aria-selected={day.key === selected}
                aria-current={day.key === today ? 'date' : undefined}
                aria-label={`${dayTitle(day.date)}${count ? `, ${count} event${count === 1 ? '' : 's'}` : ''}`}
                onClick={() => pick(day.key, day.inMonth)}
                onDoubleClick={() => setEditing({ kind: 'new', draft: newDraft(day.key, new Date()) })}
              >
                <span className="cal-day-number">{day.date.getDate()}</span>
                <span className="cal-day-events" aria-hidden>
                  {day.events.slice(0, 2).map((event) => (
                    <span key={event.id} className={`cal-chip${event.allDay ? ' all-day' : ''}`}>{event.title || 'Untitled'}</span>
                  ))}
                  {count > 2 && <span className="cal-more">+{count - 2} more</span>}
                </span>
                {/* On a narrow screen the titles do not fit; a mark says the day has something. */}
                {count > 0 && <span className="cal-dot" aria-hidden />}
              </button>
            );
          })}
        </div>
      </div>

      <div className="cal-side">
        <header className="cal-head">
          <h2>{selected === today ? 'Today' : dayTitle(dateOfKey(selected))}</h2>
          <button
            type="button"
            className="btn-primary with-icon"
            onClick={() => setEditing({ kind: 'new', draft: newDraft(selected, new Date()) })}
          >
            <Plus aria-hidden size={18} />New event
          </button>
        </header>
        {selected === today && <p className="cal-side-date">{dayTitle(dateOfKey(selected))}</p>}

        {loadError && <p role="alert" className="cal-error">The events could not be read: {loadError}</p>}

        {!selectedDay || selectedDay.events.length === 0 ? (
          <p className="cal-empty">{loaded ? 'Nothing on this day.' : 'Loading…'}</p>
        ) : (
          <ul className="cal-events">
            {selectedDay.events.map((event) => (
              <li key={event.id}>
                <button type="button" className="cal-event" onClick={() => setEditing({ kind: 'existing', event, draft: draftOf(event) })}>
                  <span className="cal-event-bar" aria-hidden />
                  <span className="cal-event-body">
                    <span className="cal-event-title">
                      {event.title || 'Untitled'}
                      {event.recurring && <Repeat aria-label="repeats" size={14} />}
                    </span>
                    <span className="cal-event-time">{eventTime(event, selected)}</span>
                    {event.location && (
                      <span className="cal-event-place"><MapPin aria-hidden size={13} />{event.location}</span>
                    )}
                  </span>
                </button>
              </li>
            ))}
          </ul>
        )}
      </div>

      {editing && (
        <EventDialog
          deviceId={device.id}
          editing={editing}
          onClose={() => setEditing(null)}
          onSaved={(dayKey) => {
            setEditing(null);
            if (dayKey) {
              const d = dateOfKey(dayKey);
              setSelected(dayKey);
              setMonth({ year: d.getFullYear(), month: d.getMonth() });
            }
            void load();
          }}
        />
      )}
    </section>
  );
}

interface DialogProps {
  deviceId: string;
  editing: Editing;
  onClose: () => void;
  /** Called after a write, with the day the event is on now (null after a removal). */
  onSaved: (dayKey: string | null) => void;
}

function EventDialog({ deviceId, editing, onClose, onSaved }: DialogProps) {
  const titleId = useId();
  const [draft, setDraft] = useState<EventDraft>(editing.draft);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [confirmingDelete, setConfirmingDelete] = useState(false);

  const existing = editing.kind === 'existing' ? editing.event : null;
  // An event that repeats is one entry on the server; changing "this one" is the calendar app's work.
  const locked = existing?.recurring === true;
  const problem = draftProblem(draft);

  useEffect(() => {
    function onKey(e: KeyboardEvent) {
      if (e.key === 'Escape' && !busy) onClose();
    }
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [onClose, busy]);

  const set = <K extends keyof EventDraft>(key: K, value: EventDraft[K]) =>
    setDraft((d) => {
      const next = { ...d, [key]: value };
      // Moving the start past the end takes the end along.
      if (key === 'startDate' && next.endDate < next.startDate) next.endDate = next.startDate;
      return next;
    });

  async function save(e: FormEvent) {
    e.preventDefault();
    if (problem || locked) return;
    setBusy(true);
    setError(null);
    try {
      if (existing) await updateCalendarEvent(deviceId, existing.id, payloadOf(draft));
      else await createCalendarEvent(deviceId, payloadOf(draft));
      onSaved(draft.startDate);
    } catch (err) {
      setError(errorMessage(err));
      setBusy(false);
    }
  }

  async function remove() {
    if (!existing) return;
    setBusy(true);
    setError(null);
    try {
      await deleteCalendarEvent(deviceId, existing.id);
      onSaved(null);
    } catch (err) {
      setError(errorMessage(err));
      setBusy(false);
      setConfirmingDelete(false);
    }
  }

  return (
    <div className="modal-overlay" onClick={(e) => e.target === e.currentTarget && !busy && onClose()}>
      <form className="modal-dialog cal-dialog" role="dialog" aria-modal="true" aria-labelledby={titleId} onSubmit={save}>
        <div className="modal-title" id={titleId}>{existing ? 'Event' : 'New event'}</div>

        {locked && (
          <p className="cal-note">
            <Repeat aria-hidden size={15} />
            This event repeats. Change it in your calendar app; here it can only be deleted, with all its repetitions.
          </p>
        )}

        <fieldset disabled={busy || locked} className="cal-fields">
          <label>
            <span className="form-label">Title</span>
            <input type="text" value={draft.title} onChange={(e) => set('title', e.target.value)} autoFocus={!existing} />
          </label>

          <label className="cal-check">
            <input type="checkbox" checked={draft.allDay} onChange={(e) => set('allDay', e.target.checked)} />
            All day
          </label>

          <div className="cal-when">
            <label>
              <span className="form-label">Starts</span>
              <input type="date" value={draft.startDate} onChange={(e) => set('startDate', e.target.value)} />
            </label>
            {!draft.allDay && (
              <div>
                <span className="form-label">at</span>
                <TimeField label="Start time" value={draft.startTime} onChange={(v) => set('startTime', v)} disabled={busy || locked} />
              </div>
            )}
          </div>
          <div className="cal-when">
            <label>
              <span className="form-label">Ends</span>
              <input type="date" value={draft.endDate} min={draft.startDate} onChange={(e) => set('endDate', e.target.value)} />
            </label>
            {!draft.allDay && (
              <div>
                <span className="form-label">at</span>
                <TimeField label="End time" value={draft.endTime} onChange={(v) => set('endTime', v)} disabled={busy || locked} />
              </div>
            )}
          </div>

          <label>
            <span className="form-label">Place</span>
            <input type="text" value={draft.location} onChange={(e) => set('location', e.target.value)} />
          </label>
          <label>
            <span className="form-label">Notes</span>
            <textarea rows={3} value={draft.description} onChange={(e) => set('description', e.target.value)} />
          </label>
        </fieldset>

        {error && <p role="alert" className="cal-error">{error}</p>}

        <div className="cal-dialog-actions">
          {existing && !confirmingDelete && (
            <button type="button" className="cal-delete" disabled={busy} onClick={() => setConfirmingDelete(true)}>
              Delete
            </button>
          )}
          {existing && confirmingDelete && (
            <span className="cal-confirm">
              {locked ? 'Delete every repetition?' : 'Delete this event?'}
              <button type="button" className="cal-delete" disabled={busy} onClick={remove}>Yes, delete</button>
              <button type="button" className="item-action" disabled={busy} onClick={() => setConfirmingDelete(false)}>No</button>
            </span>
          )}
          <span className="cal-dialog-end">
            <button type="button" className="btn-secondary" disabled={busy} onClick={onClose}>
              {locked ? 'Close' : 'Cancel'}
            </button>
            {!locked && (
              <button type="submit" className="btn-primary" disabled={busy || !!problem} title={problem ?? undefined}>
                {busy ? 'Saving…' : existing ? 'Save' : 'Add event'}
              </button>
            )}
          </span>
        </div>
      </form>
    </div>
  );
}
