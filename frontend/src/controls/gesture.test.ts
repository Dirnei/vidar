import { describe, expect, it } from 'vitest';
import { Gesture, valueAfterDrag } from './gesture';

const card = () => new Gesture({ axis: 'x', requireHold: false });
const zone = () => new Gesture({ axis: 'y', requireHold: true });

describe('a device card (slides sideways, no hold)', () => {
  it('taps when released without moving', () => {
    const g = card();
    g.down(100, 100);
    expect(g.move(103, 101)).toEqual({ type: 'none' });
    expect(g.up()).toEqual({ type: 'tap' });
  });

  it('drags once the finger has moved sideways, relative to where it went down', () => {
    const g = card();
    g.down(100, 100);
    expect(g.move(120, 102)).toEqual({ type: 'drag', delta: 20 });
    expect(g.move(60, 110)).toEqual({ type: 'drag', delta: -40 });
    expect(g.up()).toEqual({ type: 'commit' });
  });

  it('leaves a vertical swipe to the page and neither taps nor commits', () => {
    const g = card();
    g.down(100, 100);
    expect(g.move(102, 130)).toEqual({ type: 'abandon' });
    expect(g.move(160, 130)).toEqual({ type: 'none' });
    expect(g.up()).toEqual({ type: 'none' });
  });

  it('sends nothing when the drag is cancelled', () => {
    const g = card();
    g.down(100, 100);
    g.move(150, 100);
    expect(g.cancel()).toEqual({ type: 'release' });
    expect(g.up()).toEqual({ type: 'none' });
  });

  it('never arms', () => {
    const g = card();
    g.down(100, 100);
    expect(g.holdElapsed()).toEqual({ type: 'none' });
    expect(g.up()).toEqual({ type: 'tap' });
  });
});

describe('a room control zone (slides up and down, after a hold)', () => {
  it('taps on a quick tap without ever becoming a slider', () => {
    const g = zone();
    g.down(100, 100);
    expect(g.up()).toEqual({ type: 'tap' });
  });

  it('becomes a slider after the hold and then follows the finger, up meaning more', () => {
    const g = zone();
    g.down(100, 200);
    expect(g.holdElapsed()).toEqual({ type: 'arm' });
    expect(g.move(100, 150)).toEqual({ type: 'drag', delta: 50 });
    expect(g.move(100, 230)).toEqual({ type: 'drag', delta: -30 });
    expect(g.up()).toEqual({ type: 'commit' });
  });

  it('does nothing when a swipe starts before the hold', () => {
    const g = zone();
    g.down(100, 200);
    expect(g.move(100, 180)).toEqual({ type: 'abandon' });
    expect(g.holdElapsed()).toEqual({ type: 'none' });
    expect(g.move(100, 120)).toEqual({ type: 'none' });
    expect(g.up()).toEqual({ type: 'none' });
  });

  it('does nothing when held and released without dragging', () => {
    const g = zone();
    g.down(100, 200);
    g.holdElapsed();
    expect(g.up()).toEqual({ type: 'release' });
  });

  it('sends nothing when cancelled while armed', () => {
    const g = zone();
    g.down(100, 200);
    g.holdElapsed();
    expect(g.cancel()).toEqual({ type: 'release' });
  });
});

describe('valueAfterDrag', () => {
  it('maps the drag onto the range of the control', () => {
    expect(valueAfterDrag(40, 100, 200, 0, 100)).toBe(90);
    expect(valueAfterDrag(40, -50, 200, 0, 100)).toBe(15);
  });

  it('stays within the range', () => {
    expect(valueAfterDrag(90, 500, 200, 0, 100)).toBe(100);
    expect(valueAfterDrag(10, -500, 200, 0, 100)).toBe(0);
  });

  it('snaps to the step', () => {
    expect(valueAfterDrag(0, 33, 200, 0, 100, 5)).toBe(15);
  });

  it('works on ranges other than percent', () => {
    expect(valueAfterDrag(10, 100, 200, 0, 40)).toBe(30);
  });
});
