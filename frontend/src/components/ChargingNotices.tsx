import { useCallback, useEffect, useState } from 'react';
import { CircleStop, Plug, TrendingDown, TrendingUp, Zap, type LucideIcon } from 'lucide-react';
import type { ChargingAdvice, ChargingAdviceKind, Device, EnergySummary } from '../types';
import { errorMessage, getDevice, sendCommand } from '../api/client';
import { subscribeDeviceState } from '../api/sse';
import { pendingKey, pendingStore, switchKey, usePending } from '../controls/pendingStore';
import { numberOf, valueOf } from '../home/roomSummary';
import { describeNotice, type NoticeAction } from '../dashboard/notices';
import { commandable, VEHICLE } from '../dashboard/vehicleModel';
import { useEnergySummary } from '../data/useEnergySummary';
import { useCoalescedReload } from '../utils/coalesce';

// What to do with spare solar power, one notice per piece of advice from the host. A notice
// offers at most one thing to tap; nothing is sent to a car without that tap.

/** A car answers slowly, and not at all while it wakes up. */
const CAR_TIMEOUT_MS = 60_000;

const ICONS: Record<ChargingAdviceKind, LucideIcon> = {
  plug_in: Plug,
  start: Zap,
  raise: TrendingUp,
  reduce: TrendingDown,
  stop: CircleStop,
};

interface NoticeProps {
  advice: ChargingAdvice;
  summary: EnergySummary;
  /** The car the advice is about; without it the notice has no button. */
  vehicle: Device | undefined;
}

function Notice({ advice, summary, vehicle }: NoticeProps) {
  const notice = describeNotice(advice, summary);
  const Icon = ICONS[advice.kind];
  const [error, setError] = useState<string | null>(null);

  const current = commandable(vehicle, VEHICLE.chargeCurrent);
  const charging = commandable(vehicle, VEHICLE.charging);
  const action = notice.action;
  // The button is there only when the car can be told what it names.
  const usable = action !== null && (action.kind === 'stop' ? !!charging : action.kind === 'set' ? !!current : !!current && !!charging);

  const currentKey = current ? pendingKey(advice.deviceId, current.key) : null;
  const chargingKey = charging ? switchKey(advice.deviceId, charging.key) : null;
  const pendingCurrent = usePending(currentKey);
  const pendingCharging = usePending(chargingKey);
  const waiting = pendingCurrent !== null || pendingCharging !== null;

  // Whenever the car reports, see whether that is what was asked for.
  const reportedCurrent = vehicle ? numberOf(vehicle, VEHICLE.chargeCurrent) : null;
  const reportedCharging = vehicle ? valueOf(vehicle, VEHICLE.charging) : undefined;
  useEffect(() => {
    if (currentKey && reportedCurrent !== null) pendingStore.report(currentKey, reportedCurrent);
  }, [currentKey, reportedCurrent]);
  useEffect(() => {
    if (chargingKey && typeof reportedCharging === 'boolean') pendingStore.report(chargingKey, reportedCharging ? 1 : 0);
  }, [chargingKey, reportedCharging]);

  async function run(act: NoticeAction) {
    setError(null);
    const asked: string[] = [];
    const ask = (key: string, value: number) => {
      pendingStore.request(key, value, CAR_TIMEOUT_MS);
      asked.push(key);
    };
    try {
      if (act.kind !== 'stop' && current && currentKey) {
        ask(currentKey, act.amps);
        await sendCommand(advice.deviceId, { capabilityKey: current.key, value: act.amps });
        // A car that already charges at this current will not report it again.
        if (reportedCurrent !== null) pendingStore.report(currentKey, reportedCurrent);
      }
      if (act.kind !== 'set' && charging && chargingKey) {
        const on = act.kind === 'start';
        ask(chargingKey, on ? 1 : 0);
        await sendCommand(advice.deviceId, { capabilityKey: charging.key, value: on });
        if (typeof reportedCharging === 'boolean') pendingStore.report(chargingKey, reportedCharging ? 1 : 0);
      }
    } catch (e) {
      asked.forEach((key) => pendingStore.clear(key));
      setError(errorMessage(e));
    }
  }

  return (
    <div className={`notice${notice.lit ? ' lit' : ''}`}>
      <span className="notice-icon"><Icon aria-hidden size={26} strokeWidth={1.6} /></span>
      <div className="notice-text">
        <strong className="notice-title">{notice.title}</strong>
        {error
          ? <span className="notice-detail is-problem">{action?.label ?? 'The request'} did not go through: {error}</span>
          : <span className="notice-detail">{notice.text}</span>}
      </div>
      {action && usable && (
        <button
          type="button"
          className={`notice-action${waiting ? ' is-waiting' : ''}`}
          disabled={waiting}
          onClick={() => void run(action)}
        >
          {waiting ? 'On its way' : action.label}
        </button>
      )}
    </div>
  );
}

/** Runs `load` once and again when one of the cars with the given ids reports. */
function useVehicleReload(load: () => Promise<void>, ids: string): void {
  const schedule = useCoalescedReload(load);
  useEffect(() => {
    if (!ids) return;
    void load();
    const wanted = ids.split(',');
    return subscribeDeviceState((evt) => {
      if (wanted.includes(evt.deviceId)) schedule();
    });
  }, [ids, load, schedule]);
}

interface Props {
  summary: EnergySummary;
  /** The devices to find the advised cars in. */
  devices: Device[];
}

/** The notices for a summary. Without advice there is no notice area at all. */
export function ChargingNotices({ summary, devices }: Props) {
  if (summary.advice.length === 0) return null;
  return (
    <div className="notices" role="status">
      {summary.advice.map((advice) => (
        <Notice
          key={`${advice.deviceId}/${advice.kind}`}
          advice={advice}
          summary={summary}
          vehicle={devices.find((d) => d.id === advice.deviceId)}
        />
      ))}
    </div>
  );
}

/**
 * The notices for a screen that does not otherwise load the summary or the cars (Home). The cars
 * are read only while there is advice about them, and again when one of them reports.
 */
export function LiveChargingNotices() {
  const { summary } = useEnergySummary();
  const [vehicles, setVehicles] = useState<Device[]>([]);
  const ids = [...new Set(summary.advice.map((a) => a.deviceId))].sort().join(',');

  const load = useCallback(async () => {
    const found = await Promise.all(ids.split(',').filter(Boolean).map((id) => getDevice(id).catch(() => null)));
    setVehicles(found.filter((d): d is Device => d !== null));
  }, [ids]);

  useVehicleReload(load, ids);
  return <ChargingNotices summary={summary} devices={vehicles} />;
}
