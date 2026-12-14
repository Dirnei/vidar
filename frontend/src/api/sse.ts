export type DeviceStateChangedEvent = {
  deviceId: string;
  capability: string;
  value: unknown;
  timestamp: string;
};

export type PluginHealthChangedEvent = {
  pluginId: string;
  status: string;
  reason: string | null;
};

export type DeviceHealthChangedEvent = {
  deviceId: string;
  online: boolean;
  reason: string | null;
};

type Handler<T> = (evt: T) => void;

let es: EventSource | null = null;
let hadError = false;

const stateHandlers = new Set<Handler<DeviceStateChangedEvent>>();
const pluginHealthHandlers = new Set<Handler<PluginHealthChangedEvent>>();
const deviceHealthHandlers = new Set<Handler<DeviceHealthChangedEvent>>();
// Fired when the EventSource reopens after an error — subscribers re-sync any
// state they derived from events, since transitions may have been missed.
const reconnectHandlers = new Set<() => void>();
// The host derived a new energy summary. The event carries nothing: subscribers reload it.
const energySummaryHandlers = new Set<() => void>();

function subscribe<T>(set: Set<Handler<T>>, handler: Handler<T>): () => void {
  set.add(handler);
  ensureConnected();
  return () => {
    set.delete(handler);
    maybeDisconnect();
  };
}

export function subscribeDeviceState(handler: Handler<DeviceStateChangedEvent>): () => void {
  return subscribe(stateHandlers, handler);
}

export function subscribePluginHealth(handler: Handler<PluginHealthChangedEvent>): () => void {
  return subscribe(pluginHealthHandlers, handler);
}

export function subscribeDeviceHealth(handler: Handler<DeviceHealthChangedEvent>): () => void {
  return subscribe(deviceHealthHandlers, handler);
}

export function subscribeSseReconnect(handler: () => void): () => void {
  return subscribe(reconnectHandlers, handler);
}

export function subscribeEnergySummary(handler: () => void): () => void {
  return subscribe(energySummaryHandlers, handler);
}

function dispatch<T>(set: Set<Handler<T>>, raw: Event) {
  try {
    const data: T = JSON.parse((raw as MessageEvent).data);
    set.forEach((h) => h(data));
  } catch {
    // ignore parse errors
  }
}

function ensureConnected() {
  if (es) return;
  es = new EventSource('/api/sse/state');

  es.addEventListener('deviceStateChanged', (raw) => dispatch(stateHandlers, raw));
  es.addEventListener('pluginHealthChanged', (raw) => dispatch(pluginHealthHandlers, raw));
  es.addEventListener('deviceHealthChanged', (raw) => dispatch(deviceHealthHandlers, raw));
  es.addEventListener('energy-summary-changed', () => energySummaryHandlers.forEach((h) => h()));

  es.onopen = () => {
    if (!hadError) return;
    hadError = false;
    reconnectHandlers.forEach((h) => h());
  };
  es.onerror = () => {
    // browser EventSource auto-reconnects; remember so onopen can trigger a re-sync
    hadError = true;
  };
}

function maybeDisconnect() {
  const active =
    stateHandlers.size + pluginHealthHandlers.size + deviceHealthHandlers.size + reconnectHandlers.size
    + energySummaryHandlers.size;
  if (active > 0) return;
  es?.close();
  es = null;
  hadError = false;
}
