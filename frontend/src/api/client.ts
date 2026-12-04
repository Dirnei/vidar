import type { Room, Device, DiscoveredDevice, DeviceGroup, CommandPayload, ConfigurePayload, StateHistoryEntry, CommandHistoryEntry, Application, PluginActionResult, WebhookRoute, WebhookEventPage, ThresholdRule, ThresholdEventPage, ExternalRoom } from '../types';

const BASE = '/api';

// A failed request. When the server explains itself (`{ code, message }`, as a rejected command
// does), `message` is that readable explanation and `code` the machine-readable reason.
export class ApiError extends Error {
  readonly status: number;
  readonly code?: string;

  constructor(message: string, status: number, code?: string) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.code = code;
  }
}

/** The text to show a person for a failed request. */
export function errorMessage(e: unknown): string {
  return e instanceof Error ? e.message : 'The request failed';
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const res = await fetch(`${BASE}${path}`, {
    headers: { 'Content-Type': 'application/json', ...init?.headers },
    ...init,
  });
  if (!res.ok) {
    const text = await res.text().catch(() => res.statusText);
    let message = `${res.status} ${text}`;
    let code: string | undefined;
    try {
      const body = JSON.parse(text) as { message?: unknown; code?: unknown };
      if (typeof body?.message === 'string') {
        message = body.message;
        if (typeof body.code === 'string') code = body.code;
      }
    } catch { /* not JSON: keep the raw text */ }
    throw new ApiError(message, res.status, code);
  }
  if (res.status === 204 || res.status === 202) return undefined as T;
  return res.json() as Promise<T>;
}

// --- Rooms ---

export function getRooms(): Promise<Room[]> {
  return request('/rooms');
}

export function createRoom(name: string): Promise<Room> {
  return request('/rooms', { method: 'POST', body: JSON.stringify({ name }) });
}

export function updateRoom(id: string, name: string): Promise<Room> {
  return request(`/rooms/${id}`, { method: 'PUT', body: JSON.stringify({ name }) });
}

export function deleteRoom(id: string): Promise<void> {
  return request(`/rooms/${id}`, { method: 'DELETE' });
}

export function getDevicesInRoom(roomId: string): Promise<Device[]> {
  return request(`/rooms/${roomId}/devices`);
}

// --- Devices ---

export function getDevices(): Promise<Device[]> {
  return request('/devices');
}

export function getDevice(id: string): Promise<Device> {
  return request(`/devices/${id}`);
}

export function sendCommand(id: string, payload: CommandPayload): Promise<void> {
  return request(`/devices/${id}/command`, {
    method: 'POST',
    body: JSON.stringify(payload),
  });
}

export function updateDevice(id: string, data: Partial<Device>): Promise<Device> {
  return request(`/devices/${id}`, { method: 'PUT', body: JSON.stringify(data) });
}

export function deleteDevice(id: string): Promise<void> {
  return request(`/devices/${id}`, { method: 'DELETE' });
}

// --- Discovered ---

export function getDiscoveredDevices(): Promise<DiscoveredDevice[]> {
  return request('/devices/discovered');
}

export function configureDiscoveredDevice(id: string, payload: ConfigurePayload): Promise<Device> {
  return request(`/devices/discovered/${id}/configure`, {
    method: 'POST',
    body: JSON.stringify(payload),
  });
}

export function updateDeviceSettings(id: string, settings: Record<string, string>): Promise<void> {
  return request(`/devices/${id}/settings`, { method: 'PUT', body: JSON.stringify({ settings }) });
}

// --- Groups ---

export function getGroups(): Promise<DeviceGroup[]> {
  return request('/groups');
}

export function getGroup(id: string): Promise<DeviceGroup> {
  return request(`/groups/${id}`);
}

export function createGroup(data: { name: string; roomId: string; deviceIds: string[] }): Promise<DeviceGroup> {
  return request('/groups', { method: 'POST', body: JSON.stringify(data) });
}

export function updateGroup(id: string, data: { name: string; roomId: string; deviceIds: string[] }): Promise<void> {
  return request(`/groups/${id}`, { method: 'PUT', body: JSON.stringify(data) });
}

export function deleteGroup(id: string): Promise<void> {
  return request(`/groups/${id}`, { method: 'DELETE' });
}

export function sendGroupCommand(id: string, payload: CommandPayload): Promise<void> {
  return request(`/groups/${id}/command`, { method: 'POST', body: JSON.stringify(payload) });
}

export function getRoomGroups(roomId: string): Promise<DeviceGroup[]> {
  return request(`/rooms/${roomId}/groups`);
}

// --- History ---

export function getDeviceStateHistory(id: string, skip = 0, limit = 20): Promise<StateHistoryEntry[]> {
  return request(`/devices/${id}/history/state?skip=${skip}&limit=${limit}`);
}

export function getDeviceCommandHistory(id: string, skip = 0, limit = 20): Promise<CommandHistoryEntry[]> {
  return request(`/devices/${id}/history/commands?skip=${skip}&limit=${limit}`);
}

// --- Applications ---

export function getApplications(): Promise<Application[]> {
  return request('/applications');
}

export function getApplication(id: string): Promise<Application> {
  return request(`/applications/${id}`);
}

export function saveApplication(id: string, data: { enabled: boolean; settings: Record<string, string> }): Promise<void> {
  return request(`/applications/${id}`, { method: 'PUT', body: JSON.stringify(data) });
}

// Runs any action an integration declares in its manifest (add a device by address, rescan, sign
// in, …). `values` may hold more than the action's own inputs: a follow-up step is sent the values
// carried from the previous step. Always resolves with an outcome + message to show: a request the host rejects (unknown action,
// missing required input) is reported as an `error` outcome carrying the host's explanation.
export async function invokeAction(appId: string, actionId: string, values: Record<string, string>): Promise<PluginActionResult> {
  const res = await fetch(`${BASE}/applications/${encodeURIComponent(appId)}/actions/${encodeURIComponent(actionId)}`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ values }),
  });
  if (res.ok) return res.json() as Promise<PluginActionResult>;
  const body = await res.json().catch(() => null) as { error?: string } | null;
  return { outcome: 'error', message: body?.error ?? `Request failed (${res.status})` };
}

export function getWebhookRoutes(): Promise<WebhookRoute[]> {
  return request('/webhooks/routes');
}

// --- Snapshots ---

export function snapshotUrl(deviceId: string): string {
  return `${BASE}/devices/${deviceId}/snapshot`;
}

export async function getWebhookEvents(
  routeKey?: string,
  skip = 0,
  take = 20,
): Promise<WebhookEventPage> {
  const params = new URLSearchParams();
  if (routeKey) params.set('routeKey', routeKey);
  params.set('skip', String(skip));
  params.set('take', String(take));
  return request<WebhookEventPage>(`/webhooks/events?${params}`);
}

export async function getWebhookPayload(payloadId: string): Promise<string> {
  const res = await fetch(`${BASE}/webhooks/payloads/${payloadId}`);
  if (!res.ok) throw new Error(`${res.status}`);
  return res.text();
}

// --- Threshold Rules ---

export function getThresholdRules(): Promise<ThresholdRule[]> {
  return request('/threshold-rules');
}

export function createThresholdRule(data: Omit<ThresholdRule, 'id'>): Promise<ThresholdRule> {
  return request('/threshold-rules', { method: 'POST', body: JSON.stringify(data) });
}

export function updateThresholdRule(id: string, data: Omit<ThresholdRule, 'id'>): Promise<void> {
  return request(`/threshold-rules/${id}`, { method: 'PUT', body: JSON.stringify(data) });
}

export function deleteThresholdRule(id: string): Promise<void> {
  return request(`/threshold-rules/${id}`, { method: 'DELETE' });
}

// --- Threshold Events ---

export function getThresholdEvents(skip = 0, take = 20): Promise<ThresholdEventPage> {
  return request(`/threshold-events?skip=${skip}&take=${take}`);
}

// --- External room mapping ---
// Any integration can label its devices with a room of the external system; these rooms are
// mapped to Vidar rooms here.

export function getExternalRooms(pluginId: string): Promise<ExternalRoom[]> {
  return request(`/room-mappings?pluginId=${encodeURIComponent(pluginId)}`);
}

export function setRoomMapping(body: {
  pluginId: string;
  scope: string;
  externalRoomId: string;
  externalRoomName: string;
  vidarRoomId?: string | null;
  createRoomName?: string | null;
}): Promise<void> {
  return request('/room-mappings', { method: 'PUT', body: JSON.stringify(body) });
}

// --- OAuth ---
// Offered for every integration whose manifest declares the OAuth redirect flow.

export function oauthAuthorize(integrationId: string): Promise<{ authorizeUrl: string }> {
  return request(`/oauth/${integrationId}/authorize`);
}


