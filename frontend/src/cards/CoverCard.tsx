import React from 'react';
import type { CapabilityDescriptor } from '../types';
import { SliderControl } from '../components/SliderControl';
import { CapabilityIcon } from '../components/CapabilityIcon';
import { capCardStyle, capLabelStyle, capValueStyle, Indicator } from './cardParts';

// The card of a capability of type `cover.position`: the position, Close / 50% / Open and a
// slider. It reads and commands the capability under whatever key the device declares it.

interface Props {
  cap: CapabilityDescriptor;
  state: Record<string, unknown>;
  cmd: (capabilityKey: string, value: unknown) => void;
  /** Appended inside the card (the rejection reason of the card's last command). */
  children?: React.ReactNode;
}

const coverBtnStyle: React.CSSProperties = {
  flex: 1, padding: '10px 0', borderRadius: 'var(--radius-sm)',
  border: '1px solid var(--border-default)', background: 'var(--bg-hover)',
  color: 'var(--text-primary)', fontFamily: 'var(--font-body)',
  fontSize: 14, fontWeight: 600, cursor: 'pointer', transition: 'all 0.15s',
};

export function CoverCard({ cap, state, cmd, children }: Props) {
  const raw = state[cap.key];
  const pos = typeof raw === 'number' ? raw : 0;
  return (
    <div style={capCardStyle}>
      <Indicator color="var(--accent-teal)" />
      <div style={capLabelStyle}><CapabilityIcon capability="cover" size={13} />Cover</div>
      <div style={capValueStyle('var(--accent-teal)')}>{Math.round(pos)}%</div>
      <div style={{ display: 'flex', gap: 8, marginTop: 14 }}>
        {[['Close', 0], ['50%', 50], ['Open', 100]].map(([label, val]) => (
          <button
            key={label as string}
            style={coverBtnStyle}
            onMouseEnter={e => { e.currentTarget.style.background = 'var(--accent-teal-dim)'; e.currentTarget.style.borderColor = 'var(--accent-teal)'; }}
            onMouseLeave={e => { e.currentTarget.style.background = 'var(--bg-hover)'; e.currentTarget.style.borderColor = 'var(--border-default)'; }}
            onClick={() => cmd(cap.key, val)}
          >
            {label}
          </button>
        ))}
      </div>
      <div style={{ marginTop: 12 }}>
        <SliderControl value={pos} className="slider-cover" accentColor="var(--accent-teal)" onCommit={v => cmd(cap.key, v)} />
      </div>
      {children}
    </div>
  );
}
