import React, { createContext, useCallback, useContext, useEffect, useMemo, useState } from 'react';
import type { PluginManifest } from '../types';
import { getApplications } from '../api/client';
import { subscribePluginHealth, subscribeSseReconnect } from '../api/sse';
import { useCoalescedReload } from '../utils/coalesce';

// The manifests of all integrations, by integration id, fetched once for the whole app so that
// neither a device page nor a list has to ask per device. A manifest says which cards an
// integration delivers (see cards/registry.ts).

interface ManifestsContextValue {
  manifests: Record<string, PluginManifest>;
  /** False until the first answer (or failure): a card must not be chosen before that. */
  loaded: boolean;
}

const ManifestsContext = createContext<ManifestsContextValue>({ manifests: {}, loaded: false });

export function ManifestsProvider({ children }: { children: React.ReactNode }) {
  const [manifests, setManifests] = useState<Record<string, PluginManifest>>({});
  const [loaded, setLoaded] = useState(false);

  const load = useCallback(async () => {
    try {
      const apps = await getApplications();
      setManifests(Object.fromEntries(apps.map((a) => [a.id, a.manifest])));
    } catch {
      // Keep what we have; without manifests every device still gets a built-in or generic card.
    } finally {
      setLoaded(true);
    }
  }, []);

  const scheduleLoad = useCoalescedReload(load, 1000);

  useEffect(() => {
    void load();
    const unsubs = [
      // An integration that (re)starts may announce other cards or another version of them.
      subscribePluginHealth(() => scheduleLoad()),
      subscribeSseReconnect(() => scheduleLoad()),
    ];
    return () => unsubs.forEach((u) => u());
  }, [load, scheduleLoad]);

  const value = useMemo(() => ({ manifests, loaded }), [manifests, loaded]);
  return <ManifestsContext.Provider value={value}>{children}</ManifestsContext.Provider>;
}

export function useManifests(): ManifestsContextValue {
  return useContext(ManifestsContext);
}
