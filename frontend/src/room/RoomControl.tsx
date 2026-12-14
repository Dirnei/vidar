import React, { useEffect, useId, useState } from 'react';
import { ChevronDown } from 'lucide-react';
import type { CommandPayload, Device } from '../types';
import { errorMessage, sendCommand } from '../api/client';
import { CapabilityIcon } from '../components/CapabilityIcon';
import { capOf, isLight, isPlaying, isUnreachable, lightIsOn } from '../home/roomSummary';
import {
  brightnessSlider, coverSlider, lightSwitchCommand, percent, volumeSlider, type ModelSlider,
} from '../controls/deviceModel';
import { pendingKey, pendingStore, requestSwitch, switchKey, usePending } from '../controls/pendingStore';
import { useValueGesture } from '../controls/useValueGesture';

// The one control a room always has in the same place: a zone each for blinds, lights and
// volume, as many as the room has devices for. A tap does the quick thing; held for a moment, a
// zone becomes a slider. It addresses the room's devices by what they are, one command each.

interface ZoneSlider {
  reported: number;
  requested: number | null;
  min: number;
  max: number;
  step: number;
  format: (value: number) => string;
}

interface ZoneProps {
  icon: string;
  label: string;
  /** What the zone shows at rest when it is not just its value (a scene name, "2 on"). */
  text?: string;
  lit?: boolean;
  slider: ZoneSlider | null;
  onTap?: () => void;
  onCommit: (value: number) => void;
}

function Zone({ icon, label, text, lit = false, slider, onTap, onCommit }: ZoneProps) {
  const base = slider ? slider.requested ?? slider.reported : 0;
  const { ref, handlers, draft, sliding } = useValueGesture<HTMLButtonElement>({
    axis: 'y',
    requireHold: true,
    canSlide: !!slider,
    value: base,
    min: slider?.min ?? 0,
    max: slider?.max ?? 100,
    step: slider?.step,
    onTap,
    onCommit,
  });

  const target = slider ? draft ?? slider.requested : null;
  const differs = !!slider && target !== null && target !== slider.reported;
  const pct = (v: number) => (slider && slider.max > slider.min
    ? Math.max(0, Math.min(100, ((v - slider.min) / (slider.max - slider.min)) * 100)) : 0);

  const reportedPct = slider ? pct(slider.reported) : 0;
  const wantedPct = differs ? pct(target!) : reportedPct;
  const fill = Math.min(reportedPct, wantedPct);

  const value = slider
    ? differs ? `${slider.format(slider.reported)} → ${slider.format(target!)}` : slider.format(slider.reported)
    : '';
  const resting = text ?? value;

  function onKeyDown(e: React.KeyboardEvent<HTMLButtonElement>) {
    if (!slider || (e.key !== 'ArrowUp' && e.key !== 'ArrowDown')) return;
    e.preventDefault();
    const step = Math.max(slider.step, Math.round((slider.max - slider.min) / 20));
    onCommit(Math.max(slider.min, Math.min(slider.max, base + (e.key === 'ArrowUp' ? step : -step))));
  }

  return (
    <button
      ref={ref}
      type="button"
      className={`zone${lit ? ' lit' : ''}${sliding ? ' sliding' : ''}`}
      aria-label={`${label}, ${resting}${slider ? '. Hold and drag, or use the arrow keys, to set it.' : ''}`}
      onKeyDown={onKeyDown}
      {...handlers}
    >
      {slider && <span aria-hidden className="zone-fill" style={{ height: `${fill}%` }} />}
      {differs && (
        <span aria-hidden className="zone-pending" style={{ bottom: `${fill}%`, height: `${Math.abs(wantedPct - reportedPct)}%` }} />
      )}
      {sliding && slider ? (
        <span className="zone-big">{slider.format(target ?? slider.reported)}</span>
      ) : (
        <span className="zone-content">
          <span className="zone-icon"><CapabilityIcon capability={icon} size={30} /></span>
          <span className="zone-label">{label}</span>
          <span className="zone-value">{resting}</span>
        </span>
      )}
    </button>
  );
}

const mean = (values: number[]) => Math.round(values.reduce((a, b) => a + b, 0) / values.length);

/** The scene after the current one, for a capability with labelled options or plain values. */
function sceneStep(device: Device): { label: string | null; next: CommandPayload | null } {
  const cap = capOf(device, 'scene');
  if (!cap) return { label: null, next: null };
  const current = device.state?.[cap.key];
  if (cap.options?.length) {
    const i = cap.options.findIndex((o) => o.value === current);
    const next = cap.options[(i + 1) % cap.options.length];
    return { label: i >= 0 ? cap.options[i].label : null, next: cap.commandable ? { capabilityKey: cap.key, value: next.value } : null };
  }
  if (cap.values?.length) {
    const i = cap.values.findIndex((v) => v === current);
    const next = cap.values[(i + 1) % cap.values.length];
    return { label: i >= 0 ? cap.values[i] : null, next: cap.commandable ? { capabilityKey: cap.key, value: next } : null };
  }
  return { label: null, next: null };
}

interface SceneChoice { label: string; active: boolean; command: CommandPayload }

/** Every scene of the device, to pick one directly; empty when it cannot be commanded. */
function sceneChoices(device: Device): SceneChoice[] {
  const cap = capOf(device, 'scene');
  if (!cap?.commandable) return [];
  const current = device.state?.[cap.key];
  const options = cap.options?.length
    ? cap.options.map((o) => ({ value: o.value as unknown, label: o.label }))
    : (cap.values ?? []).map((v) => ({ value: v as unknown, label: v }));
  return options.map((o) => ({
    label: o.label, active: o.value === current, command: { capabilityKey: cap.key, value: o.value } as CommandPayload,
  }));
}

function SceneDialog({ choices, onPick, onClose }: {
  choices: SceneChoice[];
  onPick: (choice: SceneChoice) => void;
  onClose: () => void;
}) {
  const titleId = useId();
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') onClose(); };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [onClose]);

  return (
    <div className="modal-overlay" onClick={(e) => e.target === e.currentTarget && onClose()}>
      <div className="modal-dialog scene-dialog" role="dialog" aria-modal="true" aria-labelledby={titleId}>
        <div id={titleId} className="modal-title">Scenes</div>
        <div className="scene-list">
          {choices.map((choice, i) => (
            <button
              key={`${i}-${choice.label}`}
              type="button"
              className={`scene-option${choice.active ? ' active' : ''}`}
              aria-pressed={choice.active}
              autoFocus={choice.active}
              onClick={() => onPick(choice)}
            >
              {choice.label}
            </button>
          ))}
        </div>
      </div>
    </div>
  );
}

interface Props {
  roomId: string;
  devices: Device[];
  onChanged: () => void;
}

export function RoomControl({ roomId, devices, onChanged }: Props) {
  const reachable = devices.filter((d) => !isUnreachable(d));
  const lights = reachable.filter(isLight);
  const covers = reachable.map((d) => ({ device: d, slider: coverSlider(d) })).filter((c): c is { device: Device; slider: ModelSlider } => !!c.slider);
  const players = reachable.map((d) => ({ device: d, slider: volumeSlider(d) })).filter((p): p is { device: Device; slider: ModelSlider } => !!p.slider);
  // The volume zone follows whatever is playing; with nothing playing, the first player.
  const player = players.find((p) => isPlaying(p.device)) ?? players[0] ?? null;

  const [error, setError] = useState<string | null>(null);

  async function sendAll(commands: { device: Device; payload: CommandPayload; undo?: () => void }[]) {
    setError(null);
    const results = await Promise.allSettled(commands.map((c) => sendCommand(c.device.id, c.payload)));
    const failed: string[] = [];
    results.forEach((r, i) => {
      if (r.status === 'rejected') {
        commands[i].undo?.();
        failed.push(`${commands[i].device.name}: ${errorMessage(r.reason)}`);
      }
    });
    if (failed.length) setError(failed.join(' '));
    onChanged();
  }

  /** Requests `value` from each device, so each of their cards shows it as pending too. */
  function request(targets: { device: Device; slider: ModelSlider }[], value: number, zoneKey: string) {
    const first = targets[0];
    if (!first) return;
    pendingStore.request(zoneKey, value, first.slider.timeoutMs);
    void sendAll(targets.map(({ device, slider }) => {
      const key = pendingKey(device.id, slider.capabilityKey);
      pendingStore.request(key, value, slider.timeoutMs);
      return { device, payload: slider.command(value), undo: () => { pendingStore.clear(key); pendingStore.clear(zoneKey); } };
    }));
  }

  // --- lights -----------------------------------------------------------------------------
  const lightsOn = lights.filter(lightIsOn);
  const dimmable = lightsOn.map((d) => ({ device: d, slider: brightnessSlider(d) })).filter((l): l is { device: Device; slider: ModelSlider } => !!l.slider);
  const lightsKey = pendingKey(`room:${roomId}`, 'lights');
  const lightsRequested = usePending(lightsKey);
  const lightsReported = dimmable.length ? mean(dimmable.map((l) => l.slider.reported)) : 0;
  useEffect(() => { pendingStore.report(lightsKey, lightsReported); }, [lightsKey, lightsReported]);

  const sceneDevice = reachable.find((d) => !!capOf(d, 'scene'));
  const scene = sceneDevice ? sceneStep(sceneDevice) : { label: null, next: null };
  const scenes = sceneDevice ? sceneChoices(sceneDevice) : [];
  const [scenesOpen, setScenesOpen] = useState(false);
  const lightsText = scene.label ?? (lightsOn.length ? `${lightsOn.length} on` : 'Off');

  function tapLights() {
    if (sceneDevice && scene.next) {
      void sendAll([{ device: sceneDevice, payload: scene.next }]);
      return;
    }
    const turnOn = lightsOn.length === 0;
    void sendAll(lights
      .filter((d) => lightIsOn(d) !== turnOn)
      .map((device) => ({ device, payload: lightSwitchCommand(device, turnOn) }))
      .filter((c): c is { device: Device; payload: CommandPayload } => !!c.payload)
      .map((c) => {
        // Each light's own card shows the switch as on its way.
        const key = switchKey(c.device.id, c.payload.capabilityKey);
        requestSwitch(key, turnOn);
        return { ...c, undo: () => pendingStore.clear(key) };
      }));
  }

  // --- blinds -----------------------------------------------------------------------------
  const blindsKey = pendingKey(`room:${roomId}`, 'blinds');
  const blindsRequested = usePending(blindsKey);
  const blindsReported = covers.length ? mean(covers.map((c) => c.slider.reported)) : 0;
  useEffect(() => { pendingStore.report(blindsKey, blindsReported); }, [blindsKey, blindsReported]);

  // --- volume -----------------------------------------------------------------------------
  const volumeKey = player ? pendingKey(player.device.id, player.slider.capabilityKey) : null;
  const volumeRequested = usePending(volumeKey);
  const volumeReported = player?.slider.reported;
  useEffect(() => {
    if (volumeKey && volumeReported !== undefined) pendingStore.report(volumeKey, volumeReported);
  }, [volumeKey, volumeReported]);

  const zones: { key: string; width: string; node: React.ReactNode }[] = [];

  if (covers.length) {
    zones.push({
      key: 'blinds', width: '1fr',
      node: (
        <Zone
          icon="cover" label="Blinds"
          slider={{ reported: blindsReported, requested: blindsRequested, min: 0, max: 100, step: 1, format: percent }}
          onTap={() => request(covers, (blindsRequested ?? blindsReported) === 0 ? 100 : 0, blindsKey)}
          onCommit={(v) => request(covers, v, blindsKey)}
        />
      ),
    });
  }
  if (lights.length) {
    zones.push({
      key: 'lights', width: '2fr',
      node: (
        <div className={`zone-wrap${lightsOn.length > 0 ? ' lit' : ''}`}>
          <Zone
            icon="light" label="Lights" text={lightsText} lit={lightsOn.length > 0}
            slider={dimmable.length ? { reported: lightsReported, requested: lightsRequested, min: 0, max: 100, step: 1, format: percent } : null}
            onTap={tapLights}
            onCommit={(v) => request(dimmable, v, lightsKey)}
          />
          {/* Only a room with scenes has the arrow; the zone is the same size with or without. */}
          {scenes.length > 0 && (
            <button type="button" className="zone-more" aria-label="Choose a scene" aria-haspopup="dialog" onClick={() => setScenesOpen(true)}>
              <ChevronDown aria-hidden size={20} />
            </button>
          )}
        </div>
      ),
    });
  }
  if (player && volumeKey) {
    zones.push({
      key: 'volume', width: '1fr',
      node: (
        <Zone
          icon="volume" label="Volume"
          slider={{
            reported: player.slider.reported, requested: volumeRequested,
            min: player.slider.min, max: player.slider.max, step: player.slider.step, format: player.slider.format,
          }}
          onCommit={(v) => request([player], v, volumeKey)}
        />
      ),
    });
  }

  if (!zones.length) return null;

  return (
    <div className="pad-wrap">
      <div className="pad" role="group" aria-label="Room control" style={{ gridTemplateColumns: zones.map((z) => z.width).join(' ') }}>
        {zones.map((z) => <React.Fragment key={z.key}>{z.node}</React.Fragment>)}
      </div>
      {error && <div role="alert" className="pad-error">{error}</div>}
      {scenesOpen && sceneDevice && scenes.length > 0 && (
        <SceneDialog
          choices={scenes}
          onClose={() => setScenesOpen(false)}
          onPick={(choice) => {
            setScenesOpen(false);
            if (!choice.active) void sendAll([{ device: sceneDevice, payload: choice.command }]);
          }}
        />
      )}
    </div>
  );
}
