import React, { useEffect, useState } from 'react';
import type { CommandPayload, Device } from '../types';
import { errorMessage, sendCommand } from '../api/client';
import { ValueCard } from './ValueCard';
import { describeDevice } from './deviceModel';
import { pendingKey, pendingStore, requestSwitch, switchKey, usePending, usePendingSwitch } from './pendingStore';

/** A toggle command names the opposite of what is reported; this aims it at `on` instead. */
function aimed(value: unknown, on: boolean): unknown {
  return typeof value === 'object' && value !== null ? { ...value, on } : on;
}

interface Props {
  device: Device;
  /** A line under the name, e.g. the room on the all-devices view. */
  caption?: string | null;
  onChanged?: () => void;
}

/** A device as a card: tap switches it, a drag along the card sets its value. */
export const DeviceCard = React.memo(function DeviceCard({ device, caption, onChanged }: Props) {
  const model = describeDevice(device);
  const slider = model.slider;
  const key = slider ? pendingKey(device.id, slider.capabilityKey) : null;
  const requested = usePending(key);

  // A tap is shown as on its way until the device reports it; see usePendingSwitch.
  const toggle = model.toggle;
  const on = model.state === 'on';
  const onKey = toggle ? switchKey(device.id, toggle.capabilityKey) : null;
  const pendingOn = usePendingSwitch(onKey, model.state === 'fixed' ? null : on);

  // Why the last command was rejected, shown on the card until the next one.
  const [error, setError] = useState<string | null>(null);

  // Whenever the device reports, see whether that fulfils what was asked for.
  const reported = slider?.reported;
  const step = slider?.step;
  useEffect(() => {
    if (key && reported !== undefined) pendingStore.report(key, reported, step);
  }, [key, reported, step]);

  async function send(payload: CommandPayload, undo: () => void) {
    setError(null);
    try {
      await sendCommand(device.id, payload);
    } catch (e) {
      undo();
      setError(errorMessage(e));
    }
    onChanged?.();
  }

  return (
    <ValueCard
      icon={model.icon}
      name={device.name}
      caption={error ?? caption}
      captionIsProblem={!!error}
      valueText={model.valueText}
      state={model.state}
      lit={model.lit}
      pendingOn={pendingOn}
      problem={model.problem}
      unreachable={device.health === 'unreachable' || (device.health === undefined && device.online === false)}
      slider={slider ? { ...slider, requested } : null}
      to={`/devices/${device.id}`}
      onTap={toggle && onKey ? () => {
        // A second tap while the first is on its way takes it back.
        const want = pendingOn === null ? !on : !pendingOn;
        requestSwitch(onKey, want);
        void send({ ...toggle, value: aimed(toggle.value, want) }, () => pendingStore.clear(onKey));
      } : undefined}
      onCommit={slider && key ? (value) => {
        pendingStore.request(key, value, slider.timeoutMs);
        void send(slider.command(value), () => pendingStore.clear(key));
      } : undefined}
    />
  );
});
