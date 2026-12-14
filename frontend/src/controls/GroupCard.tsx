import React, { useEffect, useState } from 'react';
import type { CommandPayload, DeviceGroup } from '../types';
import { errorMessage, sendGroupCommand } from '../api/client';
import { ValueCard, type CardSlider } from './ValueCard';
import { percent } from './deviceModel';
import {
  COVER_TIMEOUT_MS, DEFAULT_TIMEOUT_MS, pendingKey, pendingStore, requestSwitch, switchKey, usePending, usePendingSwitch,
} from './pendingStore';

interface Props {
  group: DeviceGroup;
  onChanged?: () => void;
}

/** A device group as a card. A group is addressed by capability key, as its API is. */
export const GroupCard = React.memo(function GroupCard({ group, onChanged }: Props) {
  const state = group.state ?? {};
  const caps = group.capabilities ?? [];
  const light = caps.includes('light') ? (state.light as Record<string, unknown> | undefined) : undefined;
  const isLight = caps.includes('light');
  const isSwitch = !isLight && caps.includes('switch');
  const isCover = !isLight && caps.includes('cover');
  const hasDimmer = !isLight && caps.includes('dimmer');

  const reportedOn = isLight ? light?.on === true : isSwitch ? state.switch === true : null;
  const on = reportedOn;
  const onKey = switchKey(`group:${group.id}`, isLight ? 'light' : 'switch');
  const pendingOn = usePendingSwitch(on === null ? null : onKey, on);

  // Which value the card slides, and under which key a group command names it.
  const slideKey = isLight ? 'light' : isCover ? 'cover' : hasDimmer ? 'dimmer' : null;
  const reported = isLight
    ? (typeof light?.brightness === 'number' ? light.brightness : 0)
    : slideKey && typeof state[slideKey] === 'number' ? (state[slideKey] as number) : 0;
  const key = slideKey ? pendingKey(`group:${group.id}`, slideKey) : null;
  const requested = usePending(key);
  useEffect(() => {
    if (key) pendingStore.report(key, reported);
  }, [key, reported]);

  const [error, setError] = useState<string | null>(null);

  async function send(payload: CommandPayload, undo: () => void) {
    setError(null);
    try {
      await sendGroupCommand(group.id, payload);
    } catch (e) {
      undo();
      setError(errorMessage(e));
    }
    onChanged?.();
  }

  const slider: CardSlider | null = slideKey
    ? { reported, requested, min: 0, max: 100, step: 1, format: percent }
    : null;
  const count = group.deviceIds.length;

  return (
    <ValueCard
      icon={isCover ? 'cover' : isLight || hasDimmer ? 'light' : 'switch'}
      name={group.name}
      caption={error ?? `${count} device${count === 1 ? '' : 's'}`}
      captionIsProblem={!!error}
      valueText={on === null ? (slider ? percent(reported) : '') : on ? (slider ? percent(reported) : 'On') : 'Off'}
      state={on === null ? 'fixed' : on ? 'on' : 'off'}
      lit={isLight && on === true}
      unreachable={group.online === false}
      slider={slider}
      pendingOn={pendingOn}
      to={`/groups/${group.id}`}
      onTap={on === null ? undefined : () => {
        const want = pendingOn === null ? !on : !pendingOn;
        requestSwitch(onKey, want);
        void send(
          isLight ? { capabilityKey: 'light', value: { on: want } } : { capabilityKey: 'switch', value: want },
          () => pendingStore.clear(onKey),
        );
      }}
      onCommit={slideKey && key ? (value) => {
        pendingStore.request(key, value, isCover ? COVER_TIMEOUT_MS : DEFAULT_TIMEOUT_MS);
        void send(
          isLight ? { capabilityKey: 'light', value: { brightness: value } } : { capabilityKey: slideKey, value },
          () => pendingStore.clear(key),
        );
      } : undefined}
    />
  );
});
