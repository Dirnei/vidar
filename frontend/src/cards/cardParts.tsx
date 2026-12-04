import React from 'react';

// The visual vocabulary shared by the per-capability cards of the device page: the card shell,
// its small label line, its headline value and the accent line along the top edge.

export const capCardStyle: React.CSSProperties = {
  background: 'var(--bg-elevated)', border: '1px solid var(--border-subtle)',
  borderRadius: 'var(--radius-md)', padding: '16px 18px',
  position: 'relative', overflow: 'hidden',
  boxShadow: 'var(--shadow-card)', transition: 'border-color 0.2s, box-shadow 0.2s',
};

export const capLabelStyle: React.CSSProperties = {
  fontSize: 10, fontWeight: 600, textTransform: 'uppercase',
  letterSpacing: '0.08em', color: 'var(--text-muted)', marginBottom: 10,
  display: 'flex', alignItems: 'center', gap: 6,
};

export function capValueStyle(color: string = 'var(--text-primary)'): React.CSSProperties {
  return { fontFamily: 'var(--font-heading)', fontSize: 22, fontWeight: 600, color, marginBottom: 2 };
}

export function Indicator({ color }: { color: string }) {
  return <div style={{ position: 'absolute', top: 0, left: 0, width: '100%', height: 2, background: color, opacity: 0.7 }} />;
}
