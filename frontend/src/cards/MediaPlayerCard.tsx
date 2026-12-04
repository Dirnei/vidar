import React from 'react';
import type { CapabilityDescriptor, Device } from '../types';
import { SliderControl } from '../components/SliderControl';
import { ToggleSwitch } from '../components/ToggleSwitch';
import { byType } from './registry';

// One control surface for anything that plays media — a receiver, a speaker, a streaming player —
// of any integration. It binds to the `media.*` capability types and shows only what the device
// declares: no mute type, no mute button; a read-only volume is shown but cannot be dragged.
// Capabilities it does not present (app launchers, remote keys, …) follow beneath it as generic
// controls.

interface Props {
  device: Device;
  state: Record<string, unknown>;
  cmd: (capabilityKey: string, value: unknown) => void;
}

const cardStyle: React.CSSProperties = {
  position: 'relative',
  background: 'var(--bg-elevated)',
  border: '1px solid var(--border-default)',
  borderRadius: 'var(--radius-md)',
  padding: '20px 22px',
  boxShadow: 'var(--shadow-card)',
  overflow: 'hidden',
};

const sectionLabelStyle: React.CSSProperties = {
  fontSize: 11, fontWeight: 600, color: 'var(--text-muted)',
  textTransform: 'uppercase', letterSpacing: '0.07em', marginBottom: 8,
};

const dividerStyle: React.CSSProperties = { height: 1, background: 'var(--border-subtle)', margin: '18px 0' };

const transportBtnStyle: React.CSSProperties = {
  width: 44, height: 44, borderRadius: '50%', padding: 0,
  display: 'inline-flex', alignItems: 'center', justifyContent: 'center',
};

const playBtnStyle: React.CSSProperties = { ...transportBtnStyle, width: 54, height: 54 };

const selectStyle: React.CSSProperties = {
  width: '100%', padding: '8px 10px',
  background: 'var(--bg-hover)', color: 'var(--text-primary)',
  border: '1px solid var(--border-default)', borderRadius: 'var(--radius-sm)',
  fontFamily: 'var(--font-body)', fontSize: 14, cursor: 'pointer',
};

function Glyph({ d, size = 18 }: { d: string; size?: number }) {
  return (
    <svg width={size} height={size} viewBox="0 0 24 24" fill="currentColor" aria-hidden="true">
      <path d={d} />
    </svg>
  );
}

const ICON = {
  play: 'M8 5v14l11-7z',
  pause: 'M6 5h4v14H6zM14 5h4v14h-4z',
  previous: 'M6 6h2v12H6zM9.5 12l8.5 6V6z',
  next: 'M16 6h2v12h-2zM6 18l8.5-6L6 6z',
  volume: 'M3 9v6h4l5 5V4L7 9H3zm13.5 3A4.5 4.5 0 0 0 14 8v8a4.5 4.5 0 0 0 2.5-4z',
  muted: 'M3 9v6h4l5 5V4L7 9H3zm18.3-.3-1.4-1.4L17.5 9.6l-2.4-2.3-1.4 1.4 2.4 2.3-2.4 2.4 1.4 1.4 2.4-2.4 2.4 2.4 1.4-1.4-2.4-2.4z',
};

// A capability's choices as text options: an enum's values or a number's labeled options.
function choicesOf(cap: CapabilityDescriptor): { value: string | number; label: string }[] {
  if (cap.values && cap.values.length > 0) return cap.values.map(v => ({ value: v, label: v }));
  if (cap.options && cap.options.length > 0) return cap.options.map(o => ({ value: o.value, label: o.label }));
  return [];
}

export function MediaPlayerCard({ device, state, cmd }: Props) {
  const cap = (type: string) => byType(device, type);
  const read = (c: CapabilityDescriptor | undefined): unknown => (c ? state[c.key] : undefined);
  const send = (c: CapabilityDescriptor | undefined, value: unknown) => {
    if (c && c.commandable) cmd(c.key, value);
  };

  const powerCap = cap('media.power');
  const playbackCap = cap('media.playback');
  const volumeCap = cap('media.volume');
  const muteCap = cap('media.mute');
  const trackCap = cap('media.track');
  const nowPlayingCap = cap('media.now_playing');
  const sourceCap = cap('media.source');

  const powered = powerCap ? read(powerCap) === true : true;
  const playing = read(playbackCap) === true;
  const muted = read(muteCap) === true;
  const volMin = volumeCap?.min ?? 0;
  const volMax = volumeCap?.max ?? 100;
  const rawVolume = read(volumeCap);
  const volume = typeof rawVolume === 'number' ? rawVolume : null;
  const rawNowPlaying = read(nowPlayingCap);
  const nowPlaying = typeof rawNowPlaying === 'string' && rawNowPlaying.trim() !== '' ? rawNowPlaying : null;

  // Skipping is offered for the directions the track capability accepts (any, when it lists none).
  const trackValues = trackCap?.values ?? null;
  const canSkip = (direction: string) =>
    !!trackCap && trackCap.commandable && (!trackValues || trackValues.length === 0 || trackValues.includes(direction));
  const hasTransport = (!!playbackCap && playbackCap.commandable) || canSkip('previous') || canSkip('next');

  const sourceChoices = sourceCap ? choicesOf(sourceCap) : [];
  const rawSource = read(sourceCap);
  const sourceLabel = sourceChoices.find(c => c.value === rawSource)?.label
    ?? (rawSource != null && rawSource !== '' ? String(rawSource) : null);

  const statusText = !powered ? 'Off' : playbackCap ? (playing ? 'Playing' : 'Paused') : 'On';
  const statusColor = powered && (playing || !playbackCap) ? 'var(--accent-green)' : 'var(--text-muted)';

  return (
    <div style={cardStyle}>
      {/* Header: name, what it is doing, power */}
      <div style={{ display: 'flex', alignItems: 'center', gap: 12, flexWrap: 'wrap' }}>
        <span style={{ width: 8, height: 8, borderRadius: '50%', background: statusColor, flexShrink: 0 }} />
        <span style={{ fontFamily: 'var(--font-heading)', fontSize: 17, fontWeight: 700, color: 'var(--text-primary)' }}>
          {device.name}
        </span>
        <span style={{ fontSize: 12, fontWeight: 600, color: statusColor }}>{statusText}</span>
        {powerCap && powerCap.commandable && (
          <span style={{ marginLeft: 'auto', display: 'inline-flex', alignItems: 'center', gap: 10, fontSize: 13, color: 'var(--text-secondary)' }}>
            Power
            <ToggleSwitch checked={powered} onChange={v => send(powerCap, v)} />
          </span>
        )}
      </div>

      {/* Now playing */}
      {nowPlayingCap && (
        <div style={{ marginTop: 18 }}>
          <div style={sectionLabelStyle}>Now playing</div>
          <div style={{
            fontFamily: 'var(--font-heading)', fontSize: 22, fontWeight: 600, lineHeight: 1.25,
            color: nowPlaying ? 'var(--text-primary)' : 'var(--text-muted)', overflowWrap: 'anywhere',
          }}>
            {nowPlaying ?? 'Nothing playing'}
          </div>
        </div>
      )}

      {/* Transport */}
      {hasTransport && (
        <div style={{ display: 'flex', alignItems: 'center', gap: 12, marginTop: 18 }}>
          {canSkip('previous') && (
            <button type="button" className="btn-secondary" aria-label="Previous track" style={transportBtnStyle}
              onClick={() => send(trackCap, 'previous')}>
              <Glyph d={ICON.previous} />
            </button>
          )}
          {playbackCap && playbackCap.commandable && (
            <button type="button" className="btn-primary" aria-label={playing ? 'Pause' : 'Play'} style={playBtnStyle}
              onClick={() => send(playbackCap, !playing)}>
              <Glyph d={playing ? ICON.pause : ICON.play} size={22} />
            </button>
          )}
          {canSkip('next') && (
            <button type="button" className="btn-secondary" aria-label="Next track" style={transportBtnStyle}
              onClick={() => send(trackCap, 'next')}>
              <Glyph d={ICON.next} />
            </button>
          )}
        </div>
      )}

      {/* Volume and mute */}
      {(volumeCap || muteCap) && (
        <>
          <div style={dividerStyle} />
          <div style={sectionLabelStyle}>
            Volume{volume != null ? ` · ${Math.round(volume)}${volumeCap?.unit === 'Percent' ? '%' : ''}` : ''}{muted ? ' · muted' : ''}
          </div>
          <div style={{ display: 'flex', alignItems: 'center', gap: 14 }}>
            {muteCap && muteCap.commandable && (
              <button type="button" className="btn-secondary" aria-label={muted ? 'Unmute' : 'Mute'} aria-pressed={muted}
                style={{ ...transportBtnStyle, width: 38, height: 38, flexShrink: 0, color: muted ? 'var(--accent-red)' : undefined }}
                onClick={() => send(muteCap, !muted)}>
                <Glyph d={muted ? ICON.muted : ICON.volume} size={17} />
              </button>
            )}
            {volumeCap && volumeCap.commandable && (
              <div style={{ flex: 1, minWidth: 0 }}>
                <SliderControl value={volume ?? volMin} min={volMin} max={volMax} step={volumeCap.step ?? undefined}
                  accentColor="var(--accent-primary)" onCommit={v => send(volumeCap, v)} />
              </div>
            )}
          </div>
        </>
      )}

      {/* Source */}
      {sourceCap && (
        <>
          <div style={dividerStyle} />
          <div style={sectionLabelStyle}>Source</div>
          {sourceCap.commandable && sourceChoices.length > 0 ? (
            <select
              aria-label="Source"
              style={selectStyle}
              value={sourceChoices.some(c => c.value === rawSource) ? String(rawSource) : ''}
              onChange={e => {
                const picked = sourceChoices.find(c => String(c.value) === e.target.value);
                if (picked) send(sourceCap, picked.value);
              }}
            >
              {!sourceChoices.some(c => c.value === rawSource) && <option value="" disabled>{sourceLabel ?? '—'}</option>}
              {sourceChoices.map(c => <option key={String(c.value)} value={String(c.value)}>{c.label}</option>)}
            </select>
          ) : (
            <div style={{ fontSize: 14, fontWeight: 500, color: sourceLabel ? 'var(--text-primary)' : 'var(--text-muted)' }}>
              {sourceLabel ?? '—'}
            </div>
          )}
        </>
      )}
    </div>
  );
}
