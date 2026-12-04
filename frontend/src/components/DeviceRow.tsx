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

  function handleSwitch(value: boolean) {
    setOptimistic((o) => ({ ...o, switch: value }));
    return send('switch', value);
  }

  // A light is a composite capability: the command is an object of the fields being changed.
  function handleLight(value: boolean) {
    const light = (state['light'] as Record<string, unknown> | undefined) ?? {};
    setOptimistic((o) => ({ ...o, light: { ...light, on: value } }));
    return send('light', { on: value });
  }

  function handleDimmer(value: number) {
    return send('dimmer', value);
  }

  function handleCover(value: number) {
    return send('cover', value);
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

    if (device.capabilities.some(c => c.key === 'light')) {
      const lightState = state['light'] as Record<string, unknown> | undefined;
      const isOn = lightState?.on === true;
      items.push(
        <ToggleSwitch key="light" checked={isOn} onChange={handleLight} />
      );
    }

    if (device.capabilities.some(c => c.key === 'switch') && !device.capabilities.some(c => c.key === 'light')) {
      const isOn = Boolean(state['switch']);
      items.push(
        <ToggleSwitch key="switch" checked={isOn} onChange={handleSwitch} />
      );
    }

    if (device.capabilities.some(c => c.key === 'dimmer') && !device.capabilities.some(c => c.key === 'light')) {
      const level = typeof state['dimmer'] === 'number' ? (state['dimmer'] as number) : 0;
      items.push(
        <div key="dimmer" style={{ width: 110 }}>
          <SliderControl value={level} className="slider-dimmer" accentColor="var(--accent-primary)" onCommit={handleDimmer} />
        </div>
      );
    }

    if (device.capabilities.some(c => c.key === 'cover')) {
      const pos = typeof state['cover'] === 'number' ? (state['cover'] as number) : 0;
      items.push(
        <div key="cover" style={{ width: 110 }}>
          <SliderControl value={pos} className="slider-cover" accentColor="var(--accent-teal)" onCommit={handleCover} />
        </div>
      );
    }

    if (device.capabilities.some(c => c.key === 'motion')) {
      const detected = Boolean(state['motion']);
      items.push(
        <StatusDot key="motion" active={detected} label={detected ? 'Detected' : 'Clear'} />
      );
    }

    if (device.capabilities.some(c => c.key === 'temperature')) {
      const temp = state['temperature'];
      items.push(
        <span key="temp" style={{ fontSize: 13, color: temp != null ? 'var(--accent-red)' : 'var(--text-muted)' }}>
          {temp != null ? `${Number(temp).toFixed(1)} °C` : '— °C'}
        </span>
      );
    }

    if (device.capabilities.some(c => c.key === 'power')) {
      const power = state['power'];
      items.push(
        <span key="power" style={{ fontSize: 13, color: power != null ? 'var(--accent-blue)' : 'var(--text-muted)' }}>
          {power != null ? `${Number(power).toFixed(1)} W` : '— W'}
        </span>
      );
    }

    if (device.capabilities.some(c => c.key === 'energy')) {
      const energy = state['energy'];
      items.push(
        <span key="energy" style={{ fontSize: 13, color: energy != null ? 'var(--accent-green)' : 'var(--text-muted)' }}>
          {energy != null ? `${Number(energy).toFixed(2)} kWh` : '— kWh'}
        </span>
      );
    }

    if (device.capabilities.some(c => c.key === 'humidity')) {
      const hum = typeof state['humidity'] === 'number' ? (state['humidity'] as number) : 0;
      items.push(
        <div key="hum" style={{ width: 80 }}>
          <ProgressBar value={hum} color="var(--accent-blue)" label={`${Math.round(hum)}%`} />
        </div>
      );
    }

    if (device.capabilities.some(c => c.key === 'contact')) {
      const closed = state['contact'] === true;
      items.push(
        <span key="contact" style={{ fontSize: 12, fontWeight: 500, color: closed ? 'var(--accent-teal)' : 'var(--accent-red)' }}>
          {closed ? 'Closed' : 'Open'}
        </span>
      );
    }

    if (device.capabilities.some(c => c.key === 'battery')) {
      const battery = state['battery'];
      if (battery != null) {
        const level = Number(battery);
        items.push(
          <span key="battery" style={{ fontSize: 11, color: level < 20 ? 'var(--accent-red)' : 'var(--text-muted)' }}>
            {Math.round(level)}%
          </span>
        );
      }
    }

    if (device.capabilities.some(c => c.key === 'presence')) {
      const present = state['presence'] === true;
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
