import { useCallback, useEffect, useState } from 'react';
import type { EnergySummary, EnergyToday } from '../types';
import { getEnergySummary, getEnergyToday } from '../api/dashboard';
import { subscribeEnergySummary, subscribeSseReconnect } from '../api/sse';
import { useCoalescedReload } from '../utils/coalesce';

const UNAVAILABLE: EnergySummary = { available: false, advice: [] };

/** A summary is only trusted as far as it is shaped like one. */
function sane(summary: EnergySummary | null | undefined): EnergySummary {
  if (!summary || typeof summary !== 'object') return UNAVAILABLE;
  return { ...summary, available: summary.available === true, advice: Array.isArray(summary.advice) ? summary.advice : [] };
}

/** Runs `load` once and again whenever the host says the summary changed. */
function useSummaryReload(load: () => Promise<void>): void {
  const schedule = useCoalescedReload(load);
  useEffect(() => {
    void load();
    const unsubs = [
      subscribeEnergySummary(() => schedule()),
      // Changes may have been missed while the stream was down.
      subscribeSseReconnect(() => schedule()),
    ];
    return () => unsubs.forEach((u) => u());
  }, [load, schedule]);
}

export interface EnergySummaryData {
  summary: EnergySummary;
  loading: boolean;
}

/**
 * What the host derives from the energy system and the cars, kept current: loaded once and again
 * whenever the host says it changed (at most every two seconds). A host that cannot answer, be it
 * 404 from an older host or 503 from a slow one, counts as "no energy system", never as an error.
 */
export function useEnergySummary(): EnergySummaryData {
  const [summary, setSummary] = useState<EnergySummary>(UNAVAILABLE);
  const [loading, setLoading] = useState(true);

  const load = useCallback(async () => {
    try {
      setSummary(sane(await getEnergySummary()));
    } catch {
      setSummary(UNAVAILABLE);
    }
    setLoading(false);
  }, []);

  useSummaryReload(load);
  return { summary, loading };
}

/** The curve gains a point every fifteen minutes; a third of that keeps "produced today" close. */
const TODAY_RELOAD_MS = 5 * 60_000;

/** Today's curve and produced energy, or null while there is none to show. */
export function useEnergyToday(enabled: boolean): EnergyToday | null {
  const [today, setToday] = useState<EnergyToday | null>(null);

  useEffect(() => {
    if (!enabled) return;
    let alive = true;
    const load = async () => {
      try {
        const data = await getEnergyToday();
        if (alive && data && Array.isArray(data.points)) setToday(data);
      } catch {
        // Keep what was last read: a gap in the curve is better than no curve.
      }
    };
    void load();
    const timer = setInterval(() => void load(), TODAY_RELOAD_MS);
    return () => {
      alive = false;
      clearInterval(timer);
    };
  }, [enabled]);

  return enabled ? today : null;
}
