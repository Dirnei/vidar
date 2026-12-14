import React from 'react';

interface Props {
  checked: boolean;
  onChange: (checked: boolean) => void;
  disabled?: boolean;
}

export function ToggleSwitch({ checked, onChange, disabled = false }: Props) {
  const track: React.CSSProperties = {
    position: 'relative',
    display: 'inline-flex',
    alignItems: 'center',
    width: 46,
    height: 26,
    borderRadius: 13,
    backgroundColor: checked ? 'var(--lit)' : 'var(--bg-hover)',
    border: `1px solid ${checked ? 'var(--lit)' : 'var(--border-default)'}`,
    boxSizing: 'border-box',
    cursor: disabled ? 'not-allowed' : 'pointer',
    transition: 'background-color 0.2s',
    flexShrink: 0,
    opacity: disabled ? 0.5 : 1,
  };

  const thumb: React.CSSProperties = {
    position: 'absolute',
    left: checked ? 22 : 2,
    width: 20,
    height: 20,
    borderRadius: '50%',
    backgroundColor: checked ? 'var(--on-lit)' : 'var(--text-muted)',
    transition: 'left 0.2s',
  };

  return (
    <div
      style={track}
      onClick={() => !disabled && onChange(!checked)}
      role="switch"
      aria-checked={checked}
      tabIndex={disabled ? -1 : 0}
      onKeyDown={(e) => {
        if (!disabled && (e.key === 'Enter' || e.key === ' ')) {
          e.preventDefault();
          onChange(!checked);
        }
      }}
    >
      <div style={thumb} />
    </div>
  );
}
