import React, { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react';
import { getApplications, getDevices } from '../api/client';
import {
  subscribeDeviceHealth,
  subscribeDeviceState,
  subscribePluginHealth,
  subscribeSseReconnect,
} from '../api/sse';
import { useCoalescedReload } from '../utils/coalesce';

export interface PluginHealth {
  status: string;
  reason: string | null;
}

export interface EffectiveHealth {
  health: 'online' | 'unreachable';
  reason: string | null;
}

// Client-side mirror of the server's join-at-read rule (DeviceHealthJoin): a device is unreachable
// when its own health says so OR its owning integration is error/unreachable/stopped/awaiting_auth.
// Keep this set identical to the server's — an OAuth integration with no token provably cannot
// reach its backend, while 'unconfigured' (never set up) deliberately does NOT degrade devices.
const DEGRADING_PLUGIN_STATUSES = ['error', 'unreachable', 'stopped', 'awaiting_auth'];

export function effectiveDeviceHealth(
  ownOnline: boolean | null | undefined,
  ownReason: string | null | undefined,
  plugin: PluginHealth | undefined,
): EffectiveHealth {
  if (plugin && DEGRADING_PLUGIN_STATUSES.includes(plugin.status)) {
    const fallback = plugin.status === 'awaiting_auth'
      ? 'integration awaiting authorization'
      : `integration ${plugin.status}`;
    return { health: 'unreachable', reason: plugin.reason ?? fallback };
  }
  if (ownOnline === false) {
    return { health: 'unreachable', reason: ownReason ?? 'offline' };
  }
  return { health: 'online', reason: null };
}

interface DeviceHealthSummary {
  id: string;
  name: string;
  communicationType: string;
  online: boolean | null;
  healthReason: string | null;
}

interface HealthContextValue {
  pluginHealth: Record<string, PluginHealth>;
  unreachableDevices: { id: string; name: string; reason: string | null }[];
}

const HealthContext = createContext<HealthContextValue>({ pluginHealth: {}, unreachableDevices: [] });

export function HealthProvider({ children }: { children: React.ReactNode }) {
  const [pluginHealth, setPluginHealth] = useState<Record<string, PluginHealth>>({});
  const [devices, setDevices] = useState<DeviceHealthSummary[]>([]);
  // Mirror of the latest devices, so the "is this device known?" check (and the re-seed it may
  // trigger) can run in the event handler instead of inside a state updater — updaters must stay
  // pure, and StrictMode/concurrent rendering may run them twice.
  const devicesRef = useRef<DeviceHealthSummary[]>([]);
  devicesRef.current = devices;
  // Ids a value arrived for that the device list did not hold; forgotten every minute, so a
  // device accepted in another browser still shows up.
  const unknownRef = useRef<Set<string>>(new Set());

  const seed = useCallback(async () => {
    try {
      const [apps, deviceList] = await Promise.all([getApplications(), getDevices()]);
      setPluginHealth(Object.fromEntries(
        apps.map((a) => [a.id, { status: a.status, reason: a.errorMessage } satisfies PluginHealth]),
      ));
      setDevices(deviceList.map((d) => ({
        id: d.id,
        name: d.name,
        communicationType: d.communicationType,
        online: d.online ?? null,
        healthReason: d.healthReason ?? null,
      })));
    } catch {
      // transient API failure — the next event or reconnect re-seeds
    }
  }, []);

  const scheduleSeed = useCoalescedReload(seed);

  useEffect(() => {
    seed();
    const forget = setInterval(() => unknownRef.current.clear(), 60_000);
    const unsubs = [
      subscribePluginHealth((evt) => {
        setPluginHealth((prev) => ({ ...prev, [evt.pluginId]: { status: evt.status, reason: evt.reason } }));
      }),
      subscribeDeviceHealth((evt) => {
        setDevices((prev) => prev.map((d) =>
          d.id === evt.deviceId ? { ...d, online: evt.online, healthReason: evt.reason } : d,
        ));
      }),
      // Arriving data is health evidence; it also surfaces devices added after the seed.
      subscribeDeviceState((evt) => {
        if (!devicesRef.current.some((d) => d.id === evt.deviceId)) {
          // Values also arrive for ids that are no device (controls an integration reports
          // without their having been accepted). Such an id gets one re-seed, not one per
          // value: a busy integration would otherwise reload the device list without pause.
          if (unknownRef.current.has(evt.deviceId)) return;
          unknownRef.current.add(evt.deviceId);
          scheduleSeed();
          return;
        }
        setDevices((prev) => prev.map((d) =>
          d.id === evt.deviceId ? { ...d, online: true, healthReason: null } : d,
        ));
      }),
      // Events may have been missed while disconnected — re-sync from the API.
      subscribeSseReconnect(() => scheduleSeed()),
    ];
    return () => {
      clearInterval(forget);
      unsubs.forEach((u) => u());
    };
  }, [seed, scheduleSeed]);

  const unreachableDevices = useMemo(() =>
    devices
      .map((d) => ({ d, eff: effectiveDeviceHealth(d.online, d.healthReason, pluginHealth[d.communicationType]) }))
      .filter(({ eff }) => eff.health === 'unreachable')
      .map(({ d, eff }) => ({ id: d.id, name: d.name, reason: eff.reason })),
    [devices, pluginHealth]);

  const value = useMemo(() => ({ pluginHealth, unreachableDevices }), [pluginHealth, unreachableDevices]);

  return <HealthContext.Provider value={value}>{children}</HealthContext.Provider>;
}

export function useHealth(): HealthContextValue {
  return useContext(HealthContext);
}
