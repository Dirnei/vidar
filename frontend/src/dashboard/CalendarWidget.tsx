import { CalendarDays } from 'lucide-react';
import type { CSSProperties } from 'react';
import type { Device } from '../types';
import { useAgenda } from '../data/useAgenda';

const tint = (color: string) => ({ '--c': color }) as CSSProperties;

/** "Work" / "Work and Family" / "Work, Family and Kids" */
function listed(names: string[]): string {
  if (names.length < 2) return names.join('');
  return `${names.slice(0, -1).join(', ')} and ${names[names.length - 1]}`;
}

interface Props {
  /** The calendar devices; the widget is only rendered when there is at least one. */
  calendars: Device[];
  now: Date;
}

/** The agenda of today and the two days after, across all calendars. */
export function CalendarWidget({ calendars: devices, now }: Props) {
  const { days, calendars, loaded } = useAgenda(devices, now);
  const stale = calendars.filter((c) => c.unreachable).map((c) => c.name);

  return (
    <section className="widget calendar" aria-label="Calendar">
      <div className="widget-head">
        <CalendarDays aria-hidden size={20} strokeWidth={1.6} />
        <h2>Calendar</h2>
        <span>next 3 days</span>
      </div>

      {days.map((day) => (
        <div key={day.key} className="agenda-day">
          <h3 className="agenda-day-head"><b>{day.label}</b>{day.sub}</h3>
          {day.events.length === 0 ? (
            <p className="agenda-free">{loaded ? 'Nothing planned' : 'Loading…'}</p>
          ) : (
            <ul className="agenda-list">
              {day.events.map((event) => (
                <li
                  key={event.key}
                  className={`agenda-event${event.past ? ' past' : ''}${event.running ? ' now' : ''}`}
                  style={tint(event.color)}
                >
                  <time>{event.time}{event.endTime && <small>{event.endTime}</small>}</time>
                  <i aria-hidden />
                  <div>
                    <strong title={event.title}>{event.title}</strong>
                    <span>
                      {event.location ?? event.calendarName}
                      {event.running && ', now'}
                    </span>
                  </div>
                </li>
              ))}
            </ul>
          )}
        </div>
      ))}

      <div className="agenda-key">
        {calendars.map((c) => (
          <span key={c.id} style={tint(c.color)}><i aria-hidden />{c.name}</span>
        ))}
      </div>
      {stale.length > 0 && (
        <p className="agenda-stale">
          {listed(stale)} cannot be reached and may be out of date.
        </p>
      )}
    </section>
  );
}
