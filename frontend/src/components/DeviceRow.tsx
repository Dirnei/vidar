import React, { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import type { Device } from '../types';
import { sendCommand, errorMessage } from '../api/client';
import { ToggleSwitch } from './ToggleSwitch';
import { ProgressBar } from './ProgressBar';
import { StatusDot } from './StatusDot';
import { SliderControl } from './SliderControl';
import { CapabilityIcon, primaryCapabilityIcon } from './CapabilityIcon';
import { relativeTimeAgo } from '../utils/relativeTime';
import { byType } from '../cards/registry';

interface Props {
  device: Device;
  showRoom?: boolean;
  rooms?: { id: string; name: string }[];
  onStateChange?: () => void;
  groupLabel?: string;
}

export const DeviceRow = React.memo(function DeviceRow({ device, showRoom = false, rooms, onStateChange, groupLabel }: Props) {
  // Optimistic overrides so a toggle reacts on the FIRST click instead of waiting
  // for the command round-trip + reload. Cleared whenever authoritative device
  // state arrives (new `device.state` identity after a reload), so the server
  // always wins in the end.
  const [optimistic, setOptimistic] = useState<Record<string, unknown>>({});
  useEffect(() => { setOptimistic({}); }, [device.state]);
  const state = { ...(device.state ?? {}), ...optimistic };

  // Why the last command was rejected, shown next to the controls until the next command.
  const [commandError, setCommandError] = useState<string | null>(null);

  // Sends a command; if the platform rejects it, the optimistic value is dropped so the control
  // returns to the device's actual state, and the reason is shown.
  async function send(capabilityKey: string, value: unknown) {
    setCommandError(null);
    try {
      await sendCommand(device.id, { capabilityKey, value });
    } catch (e) {
      setOptimistic({});
      setCommandError(errorMessage(e));
    }
    onStateChange?.();
  }

  // The inline controls are chosen by what a capability means (its semantic type); each one
  // reads and commands the capability under whatever key the device declares it with.
  function handleSwitch(key: string, value: boolean) {
    setOptimistic((o) => ({ ...o, [key]: value }));
    return send(key, value);
  }

  // A light is a composite capability: the command is an object of the fields being changed.
  function handleLight(key: string, value: boolean) {
    const light = (state[key] as Record<string, unknown> | undefined) ?? {};
    setOptimistic((o) => ({ ...o, [key]: { ...light, on: value } }));
    return send(key, { on: value });
  }

  const roomName = showRoom && rooms
    ? (rooms.find((r) => r.id === device.roomId)?.name ?? 'Unassigned')
    : null;

  const controls: React.CSSProperties = {
    display: 'flex',
    alignItems: 'center',
    gap: 12,
    flexShrink: 0,
    flexWrap: 'wrap',
    justifyContent: 'flex-end',
  };

  function renderControls() {
    const items: React.ReactNode[] = [];

    const light = byType(device, 'light');
    const switchCap = byType(device, 'switch');
    const level = byType(device, 'level');
    const cover = byType(device, 'cover.position');
    const motion = byType(device, 'motion');
    const temperature = byType(device, 'temperature');
    const power = byType(device, 'power');
    const energy = byType(device, 'energy');
    const humidity = byType(device, 'humidity');
    const contact = byType(device, 'contact');
    const battery = byType(device, 'battery');
    const presence = byType(device, 'presence');

    if (light) {
      const lightState = state[light.key] as Record<string, unknown> | undefined;
      const isOn = lightState?.on === true;
      items.push(
        <ToggleSwitch key="light" checked={isOn} onChange={(v) => handleLight(light.key, v)} />
      );
    }

    if (switchCap && !light) {
      const isOn = Boolean(state[switchCap.key]);
      items.push(
        <ToggleSwitch key="switch" checked={isOn} onChange={(v) => handleSwitch(switchCap.key, v)} />
      );
    }

    if (level && !light) {
      const raw = state[level.key];
      const value = typeof raw === 'number' ? raw : 0;
      items.push(
        <div key="dimmer" style={{ width: 110 }}>
          <SliderControl value={value} className="slider-dimmer" accentColor="var(--accent-primary)" onCommit={(v) => send(level.key, v)} />
        </div>
      );
    }

    if (cover) {
      const raw = state[cover.key];
      const pos = typeof raw === 'number' ? raw : 0;
      items.push(
        <div key="cover" style={{ width: 110 }}>
          <SliderControl value={pos} className="slider-cover" accentColor="var(--accent-teal)" onCommit={(v) => send(cover.key, v)} />
        </div>
      );
    }

    if (motion) {
      const detected = Boolean(state[motion.key]);
      items.push(
        <StatusDot key="motion" active={detected} label={detected ? 'Detected' : 'Clear'} />
      );
    }

    if (temperature) {
      const temp = state[temperature.key];
      items.push(
        <span key="temp" style={{ fontSize: 13, color: temp != null ? 'var(--accent-red)' : 'var(--text-muted)' }}>
          {temp != null ? `${Number(temp).toFixed(1)} °C` : '— °C'}
        </span>
      );
    }

    if (power) {
      const watts = state[power.key];
      items.push(
        <span key="power" style={{ fontSize: 13, color: watts != null ? 'var(--accent-blue)' : 'var(--text-muted)' }}>
          {watts != null ? `${Number(watts).toFixed(1)} W` : '— W'}
        </span>
      );
    }

    if (energy) {
      const kwh = state[energy.key];
      items.push(
        <span key="energy" style={{ fontSize: 13, color: kwh != null ? 'var(--accent-green)' : 'var(--text-muted)' }}>
          {kwh != null ? `${Number(kwh).toFixed(2)} kWh` : '— kWh'}
        </span>
      );
    }

    if (humidity) {
      const raw = state[humidity.key];
      const hum = typeof raw === 'number' ? raw : 0;
      items.push(
        <div key="hum" style={{ width: 80 }}>
          <ProgressBar value={hum} color="var(--accent-blue)" label={`${Math.round(hum)}%`} />
        </div>
      );
    }

    if (contact) {
      const closed = state[contact.key] === true;
      items.push(
        <span key="contact" style={{ fontSize: 12, fontWeight: 500, color: closed ? 'var(--accent-teal)' : 'var(--accent-red)' }}>
          {closed ? 'Closed' : 'Open'}
        </span>
      );
    }

    if (battery) {
      const raw = state[battery.key];
      if (raw != null) {
        const pct = Number(raw);
        items.push(
          <span key="battery" style={{ fontSize: 11, color: pct < 20 ? 'var(--accent-red)' : 'var(--text-muted)' }}>
            {Math.round(pct)}%
          </span>
        );
      }
    }

    if (presence) {
      const present = state[presence.key] === true;
      items.push(
        <span key="presence" style={{ fontSize: 12, fontWeight: 500, color: present ? 'var(--accent-green)' : 'var(--text-muted)' }}>
          {present ? 'Home' : 'Away'}
        </span>
      );
    }

    return items;
  }

  // Effective health (joined with the owning integration server-side); legacy fallback.
  const isOffline = (device.health ?? (device.online === false ? 'unreachable' : 'online')) === 'unreachable';
  const lastUpdatedAgo = isOffline ? relativeTimeAgo(device.lastUpdated) : null;

  const primaryCap = primaryCapabilityIcon(device.capabilities);

  return (
    <div className="device-row">
      <div style={{ display: 'flex', alignItems: 'center', gap: 10, opacity: isOffline ? 0.6 : 1 }}>
        <CapabilityIcon capability={primaryCap} size={20} color={isOffline ? 'var(--text-muted)' : undefined} />
      </div>
      <div style={{ flex: 1, minWidth: 0 }}>
        <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
          <Link to={`/devices/${device.id}`} className="device-name-link">
            {device.name}
          </Link>
          {isOffline && (
            <span
              title={device.healthReason ?? undefined}
              style={{
                fontSize: 10, fontWeight: 600, letterSpacing: '0.05em', textTransform: 'uppercase',
                color: 'var(--accent-red)', background: 'var(--accent-red-dim)',
                padding: '1px 7px', borderRadius: 'var(--radius-sm)',
              }}
            >
              Unreachable
            </span>
          )}
        </div>
        {isOffline && (lastUpdatedAgo || device.healthReason) && (
          <div style={{ fontSize: 11, color: 'var(--text-muted)', marginTop: 2 }}>
            {[lastUpdatedAgo ? `last updated ${lastUpdatedAgo}` : null, device.healthReason]
              .filter(Boolean).join(' · ')}
          </div>
        )}
        {roomName && (
          <div style={{ fontSize: 12, color: 'var(--text-muted)', marginTop: 2 }}>{roomName}</div>
        )}
        {groupLabel && (
          <div style={{ fontSize: 11, color: 'var(--accent-primary)', marginTop: 1, fontWeight: 500 }}>{groupLabel}</div>
        )}
        {device.capabilities.length > 0 && (
          <div className="device-caps">
            {device.capabilities.map(c => c.label).join(' · ')}
          </div>
        )}
      </div>
      <div style={{ ...controls, opacity: isOffline ? 0.5 : 1 }}>
        {commandError && (
          <span role="alert" style={{ fontSize: 12, color: 'var(--accent-red)', maxWidth: 260, textAlign: 'right' }}>
            {commandError}
          </span>
        )}
        {renderControls()}
      </div>
    </div>
  );
});
