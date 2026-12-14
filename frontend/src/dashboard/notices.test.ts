import { describe, expect, it } from 'vitest';
import type { ChargingAdvice } from '../types';
import { carName, describeNotice } from './notices';

const advice = (over: Partial<ChargingAdvice>): ChargingAdvice =>
  ({ deviceId: 'car', name: 'Model 3', kind: 'plug_in', amps: null, urgent: false, ...over });

describe('describeNotice', () => {
  it('asks to plug a car in, with the spare power in plain words and no button', () => {
    const notice = describeNotice(advice({ amps: 6 }), { spareW: 4600, spareAmps: 6 });
    expect(notice.title).toBe('Plug in the Model 3');
    expect(notice.text).toBe('4.6 kW to spare from the roof, enough to charge at 6 A.');
    expect(notice.lit).toBe(true);
    expect(notice.action).toBeNull();
  });

  it('takes the current from the summary when the advice names none', () => {
    expect(describeNotice(advice({}), { spareW: 4600, spareAmps: 6 }).text)
      .toBe('4.6 kW to spare from the roof, enough to charge at 6 A.');
  });

  it('says that the battery is almost full when the advice is urgent', () => {
    const notice = describeNotice(advice({ amps: 9, urgent: true }), { spareW: 6400, spareAmps: 9 });
    expect(notice.title).toBe('Plug in the Model 3 now');
    expect(notice.text).toBe('The house battery is almost full. 6.4 kW to spare from the roof, enough to charge at 9 A.');
  });

  it('offers to start at the advised current', () => {
    const notice = describeNotice(advice({ kind: 'start', amps: 6 }), { spareW: 4600, spareAmps: 6 });
    expect(notice.title).toBe('Start charging the Model 3');
    expect(notice.lit).toBe(false);
    expect(notice.action).toEqual({ kind: 'start', amps: 6, label: 'Start at 6 A' });
  });

  it('offers to raise the current', () => {
    const notice = describeNotice(advice({ name: 'Model Y', kind: 'raise', amps: 11 }), { spareW: 7800, spareAmps: 11 });
    expect(notice.title).toBe('Raise the Model Y to 11 A');
    expect(notice.action).toEqual({ kind: 'set', amps: 11, label: 'Set 11 A' });
  });

  it('offers to reduce the current', () => {
    const notice = describeNotice(advice({ name: 'Model Y', kind: 'reduce', amps: 8 }), { spareW: 5600, spareAmps: 8 });
    expect(notice.title).toBe('Reduce the Model Y to 8 A');
    expect(notice.text).toBe('Only 5.6 kW to spare from the roof now.');
    expect(notice.action).toEqual({ kind: 'set', amps: 8, label: 'Set 8 A' });
  });

  it('offers to stop', () => {
    const notice = describeNotice(advice({ name: 'Model Y', kind: 'stop' }), { spareW: 2000, spareAmps: 2 });
    expect(notice.title).toBe('Stop charging the Model Y');
    expect(notice.text).toBe('Only 2.0 kW to spare from the roof, not enough to charge.');
    expect(notice.action).toEqual({ kind: 'stop', label: 'Stop charging' });
  });

  it('offers nothing to tap when the advice to change the current names no current', () => {
    expect(describeNotice(advice({ kind: 'raise' }), {}).action).toBeNull();
    expect(describeNotice(advice({ kind: 'start' }), { spareW: 0, spareAmps: 0 }).action).toBeNull();
  });
});

describe('carName', () => {
  it('puts an article before a model name only', () => {
    expect(carName('Model 3')).toBe('the Model 3');
    expect(carName('The van')).toBe('The van');
    expect(carName("Anna's car")).toBe("Anna's car");
  });
});
