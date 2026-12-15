import { describe, expect, it } from 'vitest';
import { batteryLevelColor } from './batteryLevel';

describe('batteryLevelColor', () => {
  it('is red when empty, amber at 45 % and green when full', () => {
    expect(batteryLevelColor(0)).toBe('rgb(255 158 140)');
    expect(batteryLevelColor(45)).toBe('rgb(243 190 108)');
    expect(batteryLevelColor(100)).toBe('rgb(156 203 143)');
  });

  it('moves smoothly in between', () => {
    expect(batteryLevelColor(4)).toBe('rgb(254 161 137)');
    expect(batteryLevelColor(38)).toBe('rgb(245 185 113)');
    expect(batteryLevelColor(62)).toBe('rgb(216 194 119)');
    expect(batteryLevelColor(95)).toBe('rgb(164 202 140)');
  });

  it('holds at the ends for a level outside 0 to 100, and takes nonsense as empty', () => {
    expect(batteryLevelColor(-10)).toBe(batteryLevelColor(0));
    expect(batteryLevelColor(140)).toBe(batteryLevelColor(100));
    expect(batteryLevelColor(Number.NaN)).toBe(batteryLevelColor(0));
  });
});
