import { describe, expect, it } from 'vitest';
import { calendarEventsPath } from './dashboard';

describe('calendarEventsPath', () => {
  it('carries the range in the path as two encoded instants, not in a query string', () => {
    const path = calendarEventsPath('cal-1', new Date('2026-12-07T23:00:00.000Z'), new Date('2026-12-10T23:00:00.000Z'));
    expect(path).toBe('/devices/cal-1/resources/events/2026-12-07T23%3A00%3A00.000Z/2026-12-10T23%3A00%3A00.000Z');
    expect(path).not.toContain('?');
  });
});
