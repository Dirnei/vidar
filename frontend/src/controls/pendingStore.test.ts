import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { COVER_TIMEOUT_MS, DEFAULT_TIMEOUT_MS, PendingStore, pendingKey } from './pendingStore';

describe('PendingStore', () => {
  beforeEach(() => { vi.useFakeTimers(); });
  afterEach(() => { vi.useRealTimers(); });

  const key = pendingKey('device-1', 'position');

  it('holds a requested value until the device reports it', () => {
    const store = new PendingStore();
    store.request(key, 80);
    expect(store.get(key)).toBe(80);
    store.report(key, 40);
    expect(store.get(key)).toBe(80);
    store.report(key, 80);
    expect(store.get(key)).toBeNull();
  });

  it('accepts a report the device rounded', () => {
    const store = new PendingStore();
    store.request(key, 80);
    store.report(key, 79.6);
    expect(store.get(key)).toBeNull();
  });

  it('accepts a report within half a step', () => {
    const store = new PendingStore();
    store.request(key, 80);
    store.report(key, 78, 5);
    expect(store.get(key)).toBeNull();
  });

  it('keeps waiting when the report is further away than half a step', () => {
    const store = new PendingStore();
    store.request(key, 80);
    store.report(key, 77, 5);
    expect(store.get(key)).toBe(80);
  });

  it('drops a rejected request at once', () => {
    const store = new PendingStore();
    store.request(key, 80);
    store.clear(key);
    expect(store.get(key)).toBeNull();
  });

  it('drops a request the device never reaches, after the timeout', () => {
    const store = new PendingStore();
    store.request(key, 80);
    vi.advanceTimersByTime(DEFAULT_TIMEOUT_MS - 1);
    expect(store.get(key)).toBe(80);
    vi.advanceTimersByTime(1);
    expect(store.get(key)).toBeNull();
  });

  it('gives a cover longer than anything else', () => {
    const store = new PendingStore();
    store.request(key, 80, COVER_TIMEOUT_MS);
    vi.advanceTimersByTime(DEFAULT_TIMEOUT_MS);
    expect(store.get(key)).toBe(80);
    vi.advanceTimersByTime(COVER_TIMEOUT_MS - DEFAULT_TIMEOUT_MS);
    expect(store.get(key)).toBeNull();
  });

  it('restarts the timeout when a new value is requested', () => {
    const store = new PendingStore();
    store.request(key, 80);
    vi.advanceTimersByTime(DEFAULT_TIMEOUT_MS - 1);
    store.request(key, 20);
    vi.advanceTimersByTime(DEFAULT_TIMEOUT_MS - 1);
    expect(store.get(key)).toBe(20);
  });

  it('keeps capabilities of one device apart', () => {
    const store = new PendingStore();
    store.request(pendingKey('device-1', 'position'), 80);
    expect(store.get(pendingKey('device-1', 'tilt'))).toBeNull();
    expect(store.get(pendingKey('device-2', 'position'))).toBeNull();
  });

  it('tells subscribers when something changes and only then', () => {
    const store = new PendingStore();
    const listener = vi.fn();
    const unsubscribe = store.subscribe(listener);
    store.request(key, 80);
    store.report(key, 40);
    store.report(key, 80);
    store.clear(key);
    expect(listener).toHaveBeenCalledTimes(2);
    unsubscribe();
    store.request(key, 10);
    expect(listener).toHaveBeenCalledTimes(2);
  });
});
