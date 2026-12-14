import { useEffect, useSyncExternalStore } from 'react';

// What was asked of a device and has not been reported back yet. A control fills up to the value
// the device reports and marks the part up to the requested value as "on its way"; this store is
// where the requested value lives between the command and the report.
//
// It is one store for the whole page, so a value requested from the room control shows as
// pending on the device's own card too. It is client-side only: another browser does not see it.

/** A blind legitimately travels for tens of seconds. */
export const COVER_TIMEOUT_MS = 60_000;
/** Anything else that has not answered by now will not. */
export const DEFAULT_TIMEOUT_MS = 10_000;

export function pendingKey(deviceId: string, capabilityKey: string): string {
  return `${deviceId}\u0000${capabilityKey}`;
}

/** The key under which a requested on/off of a capability is pending, next to its value. */
export function switchKey(deviceId: string, capabilityKey: string): string {
  return pendingKey(deviceId, `${capabilityKey}:on`);
}

interface Entry {
  requested: number;
  timer: ReturnType<typeof setTimeout>;
}

export class PendingStore {
  private readonly entries = new Map<string, Entry>();
  private readonly listeners = new Set<() => void>();

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };

  /** The requested value still on its way, or null. */
  get(key: string): number | null {
    return this.entries.get(key)?.requested ?? null;
  }

  /** Records that `requested` was sent. It is dropped by itself after `timeoutMs`. */
  request(key: string, requested: number, timeoutMs: number = DEFAULT_TIMEOUT_MS): void {
    this.drop(key);
    const timer = setTimeout(() => this.clear(key), timeoutMs);
    this.entries.set(key, { requested, timer });
    this.emit();
  }

  /**
   * Tells the store what the device reports. The request is fulfilled once the report is within
   * half a step of it: a device may round what it was asked for.
   */
  report(key: string, reported: number, step = 1): void {
    const entry = this.entries.get(key);
    if (!entry) return;
    if (Math.abs(reported - entry.requested) <= Math.max(step, 1) / 2) this.clear(key);
  }

  /** Drops the request: rejected, timed out, or fulfilled. */
  clear(key: string): void {
    if (this.drop(key)) this.emit();
  }

  private drop(key: string): boolean {
    const entry = this.entries.get(key);
    if (!entry) return false;
    clearTimeout(entry.timer);
    this.entries.delete(key);
    return true;
  }

  private emit(): void {
    this.listeners.forEach((l) => l());
  }
}

export const pendingStore = new PendingStore();

/** The requested value of one capability that the device has not reported yet, or null. */
export function usePending(key: string | null): number | null {
  return useSyncExternalStore(pendingStore.subscribe, () => (key ? pendingStore.get(key) : null));
}

/**
 * The on/off that was asked for and is not reported yet, or null. Until the device says so
 * itself a control keeps showing what is reported and marks the switch as on its way: nothing
 * is shown as done before it is, and nothing jumps back when an unrelated report arrives.
 */
export function usePendingSwitch(key: string | null, reportedOn: boolean | null): boolean | null {
  const requested = usePending(key);
  useEffect(() => {
    if (key && reportedOn !== null) pendingStore.report(key, reportedOn ? 1 : 0);
  }, [key, reportedOn]);
  if (requested === null || reportedOn === null) return null;
  const wanted = requested === 1;
  return wanted === reportedOn ? null : wanted;
}

export function requestSwitch(key: string, on: boolean): void {
  pendingStore.request(key, on ? 1 : 0, DEFAULT_TIMEOUT_MS);
}
