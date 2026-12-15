import { describe, expect, it } from 'vitest';
import { formatTime, hourAt, INNER_RING, labelsOf, minuteAt, offsetOf, OUTER_RING, parseTime, positionOf } from './clockDial';

// A point on the dial at an angle (clockwise from twelve) and a ring.
const at = (angle: number, ring: number) => offsetOf(angle, ring);

describe('hourAt', () => {
  it('reads the outer ring as 12 and 1 to 11', () => {
    expect(hourAt(at(0, OUTER_RING).x, at(0, OUTER_RING).y, OUTER_RING)).toBe(12);
    expect(hourAt(at(90, OUTER_RING).x, at(90, OUTER_RING).y, OUTER_RING)).toBe(3);
    expect(hourAt(at(270, OUTER_RING).x, at(270, OUTER_RING).y, OUTER_RING)).toBe(9);
  });

  it('reads the inner ring as 00 and 13 to 23', () => {
    expect(hourAt(at(0, INNER_RING).x, at(0, INNER_RING).y, INNER_RING)).toBe(0);
    expect(hourAt(at(90, INNER_RING).x, at(90, INNER_RING).y, INNER_RING)).toBe(15);
    expect(hourAt(at(330, INNER_RING).x, at(330, INNER_RING).y, INNER_RING)).toBe(23);
  });

  it('takes the nearest hour between two numbers', () => {
    const p = at(100, OUTER_RING); // a little past three
    expect(hourAt(p.x, p.y, OUTER_RING)).toBe(3);
    const q = at(350, OUTER_RING); // a little before twelve
    expect(hourAt(q.x, q.y, OUTER_RING)).toBe(12);
  });
});

describe('minuteAt', () => {
  it('reads every minute when dragged', () => {
    expect(minuteAt(at(0, 1).x, at(0, 1).y)).toBe(0);
    expect(minuteAt(at(42, 1).x, at(42, 1).y)).toBe(7);
    expect(minuteAt(at(358, 1).x, at(358, 1).y)).toBe(0);
  });

  it('snaps a tap to five minutes', () => {
    expect(minuteAt(at(42, 1).x, at(42, 1).y, 5)).toBe(5);
    expect(minuteAt(at(170, 1).x, at(170, 1).y, 5)).toBe(30);
    expect(minuteAt(at(350, 1).x, at(350, 1).y, 5)).toBe(0);
  });
});

describe('positions and labels', () => {
  it('puts an hour where hourAt finds it again', () => {
    for (let hour = 0; hour < 24; hour++) {
      const { angle, ring } = positionOf('hour', hour);
      const p = offsetOf(angle, ring);
      expect(hourAt(p.x, p.y, ring)).toBe(hour);
    }
  });

  it('draws 24 hours and 12 minute marks', () => {
    expect(labelsOf('hour').map((l) => l.text)).toHaveLength(24);
    expect(labelsOf('hour').find((l) => l.value === 0)).toMatchObject({ text: '00', ring: INNER_RING, angle: 0 });
    expect(labelsOf('minute').map((l) => l.text)).toEqual(['00', '05', '10', '15', '20', '25', '30', '35', '40', '45', '50', '55']);
  });
});

describe('time text', () => {
  it('reads and writes HH:MM', () => {
    expect(parseTime('09:05')).toEqual({ hour: 9, minute: 5 });
    expect(parseTime('23:59:00')).toEqual({ hour: 23, minute: 59 });
    expect(parseTime('')).toEqual({ hour: 0, minute: 0 });
    expect(formatTime(7, 0)).toBe('07:00');
  });
});
