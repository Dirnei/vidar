import React, { useState } from 'react';
import type { Device } from '../types';
import { SliderControl } from './SliderControl';
import { byType } from '../cards/registry';

// One consolidated control surface for a robot vacuum — status, actions, suction, clean-by-room,
// and routines — in a single card, mirroring the app's other rich control cards. Every capability
// is found by its semantic type (`vacuum.*`), so the card serves a vacuum of any integration and
// leaves out the controls of types the device does not declare.

interface Props {
  device: Device;
  state: Record<string, unknown>;
  cmd: (capabilityKey: string, value: unknown) => void;
}

interface NamedItem { id: number; name: string; }

// Roborock fan-power codes → friendly suction names (unknown codes show the raw level).
const SUCTION_LABELS: Record<number, string> = {
  101: 'Quiet', 102: 'Balanced', 103: 'Turbo', 104: 'Max', 105: 'Off', 106: 'Max+',
};

function stateColor(s: string): string {
  switch (s) {
    case 'cleaning': return 'var(--accent-green)';
    case 'returning': return 'var(--accent-blue)';
    case 'paused': return 'var(--accent-yellow)';
    case 'error': return 'var(--accent-red)';
    case 'docked': return 'var(--accent-primary)';
    default: return 'var(--text-muted)';
  }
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

const dividerStyle: React.CSSProperties = {
  height: 1, background: 'var(--border-subtle)', margin: '16px 0',
};

// A colored alert pill for a water-tank condition that needs attention.
function waterPill(label: string, color: string) {
  return (
    <span
      key={label}
      style={{
        display: 'inline-flex', alignItems: 'center', gap: 6,
        padding: '5px 11px', borderRadius: 999, fontSize: 12, fontWeight: 600,
        color,
        background: `color-mix(in srgb, ${color} 14%, transparent)`,
        border: `1px solid color-mix(in srgb, ${color} 35%, transparent)`,
      }}
    >
      <span style={{ width: 7, height: 7, borderRadius: '50%', background: color, flexShrink: 0 }} />
      {label}
    </span>
  );
}

function actionButton(label: string, onClick: () => void, primary = false) {
  return (
    <button
      key={label}
      type="button"
      className={primary ? 'btn-primary' : 'btn-secondary'}
      style={{ flex: '1 1 auto', minWidth: 84 }}
      onClick={onClick}
    >
      {label}
    </button>
  );
}

export function VacuumCard({ device, state, cmd }: Props) {
  const [selected, setSelected] = useState<Set<number>>(new Set());

  // The capability of a type, the value it currently reports, and a command to it.
  const cap = (type: string) => byType(device, type);
  const read = (type: string): unknown => {
    const c = cap(type);
    return c ? state[c.key] : undefined;
  };
  const send = (type: string, value: unknown) => {
    const c = cap(type);
    if (c) cmd(c.key, value);
  };

  const vstate = String(read('vacuum.state') ?? 'unknown');
  const battery = read('vacuum.battery');
  const rooms = (read('vacuum.rooms') as NamedItem[] | undefined) ?? [];
  const scenes = (read('vacuum.scenes') as NamedItem[] | undefined) ?? [];
  const wasteWaterFull = read('vacuum.wasteWaterFull') === true;
  const freshWaterLow = read('vacuum.freshWaterLow') === true;

  const fanCap = cap('vacuum.fanPower');
  const fanMin = fanCap?.min ?? 101;
  const fanMax = fanCap?.max ?? 106;
  const rawFan = read('vacuum.fanPower');
  const fan = typeof rawFan === 'number' ? rawFan : fanMin;
  const suctionLabel = SUCTION_LABELS[fan] ?? `Level ${fan}`;

  const sColor = stateColor(vstate);

  function toggleRoom(id: number) {
    setSelected(prev => {
      const next = new Set(prev);
      if (next.has(id)) next.delete(id); else next.add(id);
      return next;
    });
  }

  function cleanSelected() {
    if (selected.size === 0) return;
    send('vacuum.cleanSegments', [...selected].join(','));
    setSelected(new Set());
  }

  const chipStyle = (isSel: boolean): React.CSSProperties => ({
    padding: '6px 12px',
    borderRadius: 999,
    fontSize: 13,
    fontFamily: 'var(--font-body)',
    cursor: 'pointer',
    userSelect: 'none',
    border: `1px solid ${isSel ? 'var(--accent-primary)' : 'var(--border-default)'}`,
    background: isSel ? 'var(--accent-primary-dim)' : 'var(--bg-hover)',
    color: isSel ? 'var(--accent-primary)' : 'var(--text-secondary)',
    transition: 'background 0.15s, border-color 0.15s, color 0.15s',
  });

  return (
    <div style={cardStyle}>
      {/* Header: name · state · battery */}
      <div style={{ display: 'flex', alignItems: 'center', gap: 12, flexWrap: 'wrap' }}>
        <span style={{ width: 8, height: 8, borderRadius: '50%', background: sColor, flexShrink: 0 }} />
        <span style={{ fontFamily: 'var(--font-heading)', fontSize: 17, fontWeight: 700, color: 'var(--text-primary)' }}>
          {device.name}
        </span>
        <span style={{ fontSize: 12, fontWeight: 600, color: sColor, textTransform: 'capitalize' }}>{vstateLabel(vstate)}</span>
        <span style={{ marginLeft: 'auto', fontSize: 13, color: 'var(--text-secondary)' }}>
          {typeof battery === 'number' ? `${battery}%` : '—'}
        </span>
      </div>

      {/* Water-tank alerts — only shown when a tank needs attention */}
      {(wasteWaterFull || freshWaterLow) && (
        <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap', marginTop: 12 }}>
          {wasteWaterFull && waterPill('Waste water full', 'var(--accent-red)')}
          {freshWaterLow && waterPill('Fresh water low', 'var(--accent-yellow)')}
        </div>
      )}

      <div style={dividerStyle} />

      {/* Actions */}
      <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
        {vstate === 'paused' && cap('vacuum.resume')
          ? actionButton('Resume', () => send('vacuum.resume', true), true)
          : cap('vacuum.start') && actionButton('Start', () => send('vacuum.start', true), true)}
        {cap('vacuum.pause') && actionButton('Pause', () => send('vacuum.pause', true))}
        {cap('vacuum.stop') && actionButton('Stop', () => send('vacuum.stop', true))}
        {cap('vacuum.dock') && actionButton('Return to dock', () => send('vacuum.dock', true))}
        {cap('vacuum.locate') && actionButton('Locate', () => send('vacuum.locate', true))}
      </div>

      {/* Suction */}
      {fanCap && (
        <>
          <div style={dividerStyle} />
          <div style={sectionLabelStyle}>Suction · {suctionLabel}</div>
          <SliderControl
            value={fan} min={fanMin} max={fanMax}
            accentColor="var(--accent-primary)"
            onCommit={v => send('vacuum.fanPower', v)}
          />
        </>
      )}

      {/* Rooms */}
      {rooms.length > 0 && cap('vacuum.cleanSegments') && (
        <>
          <div style={dividerStyle} />
          <div style={sectionLabelStyle}>Clean rooms</div>
          <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8 }}>
            {rooms.map(room => {
              const isSel = selected.has(room.id);
              return (
                <span
                  key={room.id}
                  role="button"
                  tabIndex={0}
                  aria-pressed={isSel}
                  style={chipStyle(isSel)}
                  onClick={() => toggleRoom(room.id)}
                  onKeyDown={e => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); toggleRoom(room.id); } }}
                >
                  {room.name}
                </span>
              );
            })}
          </div>
          <button
            type="button"
            className="btn-primary"
            disabled={selected.size === 0}
            style={{ marginTop: 12, opacity: selected.size === 0 ? 0.5 : 1 }}
            onClick={cleanSelected}
          >
            {selected.size === 0 ? 'Select rooms to clean' : `Clean ${selected.size} room${selected.size !== 1 ? 's' : ''}`}
          </button>
        </>
      )}

      {/* Routines */}
      {scenes.length > 0 && cap('vacuum.runScene') && (
        <>
          <div style={dividerStyle} />
          <div style={sectionLabelStyle}>Routines</div>
          <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8 }}>
            {scenes.map(scene => (
              <button
                key={scene.id}
                type="button"
                className="btn-secondary"
                onClick={() => send('vacuum.runScene', scene.id)}
              >
                {scene.name}
              </button>
            ))}
          </div>
        </>
      )}
    </div>
  );
}

// Present a couple of internal states with clearer words for the header.
function vstateLabel(s: string): string {
  if (s === 'docked') return 'Docked';
  if (s === 'idle') return 'Idle';
  if (s === 'returning') return 'Returning';
  return s;
}
