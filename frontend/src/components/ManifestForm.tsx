import React, { useId, useState } from 'react';
import type { PluginField } from '../types';
import { ToggleSwitch } from './ToggleSwitch';

// Renders the fields an integration declares in its manifest — its settings, or the inputs of one
// of its actions — as form controls over a plain key → string map. The frontend knows nothing
// about any particular integration: whatever fields a plugin declares are what appears here.

/** What the API returns in place of a stored secret; sending it back keeps the stored value. */
export const REDACTED = '__REDACTED__';

/**
 * Start values for a set of fields: the stored value, else the field's default, else empty. A
 * choice list without either starts on its first choice, which is what the control shows.
 */
export function initialValues(
  fields: PluginField[],
  stored?: Record<string, string> | null,
): Record<string, string> {
  const values: Record<string, string> = {};
  for (const f of fields) {
    values[f.key] = stored?.[f.key] ?? f.defaultValue
      ?? (f.type === 'boolean' ? 'false' : f.type === 'select' ? f.options?.[0]?.value ?? '' : '');
  }
  return values;
}

/** The first required field that is still empty, if any. */
export function firstMissingRequired(
  fields: PluginField[],
  values: Record<string, string>,
): PluginField | undefined {
  return fields.find(f => f.required && !(values[f.key] ?? '').trim());
}

interface ManifestFormProps {
  fields: PluginField[];
  values: Record<string, string>;
  onChange: (values: Record<string, string>) => void;
  /**
   * `stacked` — one labelled field per row (settings).
   * `inline` — fields side by side, described by their placeholder (add-device forms).
   */
  layout?: 'stacked' | 'inline';
  disabled?: boolean;
  /** Called when Enter is pressed in a text-like input. */
  onSubmit?: () => void;
}

const labelStyle: React.CSSProperties = {
  fontSize: 11,
  fontWeight: 600,
  color: 'var(--text-muted)',
  textTransform: 'uppercase',
  letterSpacing: '0.06em',
  display: 'block',
  marginBottom: 5,
};

const inputStyle: React.CSSProperties = {
  background: 'var(--bg-surface)',
  border: '1px solid var(--border-default)',
  borderRadius: 'var(--radius-sm)',
  padding: '9px 13px',
  color: 'var(--text-primary)',
  fontFamily: 'var(--font-body)',
  fontSize: 14,
  outline: 'none',
  transition: 'border-color 0.15s, box-shadow 0.15s',
  width: '100%',
  boxSizing: 'border-box',
};

const helpStyle: React.CSSProperties = {
  fontSize: 12,
  color: 'var(--text-muted)',
  marginTop: 5,
  lineHeight: 1.45,
};

const revealButtonStyle: React.CSSProperties = {
  position: 'absolute',
  right: 10,
  top: '50%',
  transform: 'translateY(-50%)',
  background: 'none',
  border: 'none',
  cursor: 'pointer',
  fontSize: 13,
  color: 'var(--text-muted)',
  padding: '0 4px',
  fontFamily: 'var(--font-body)',
};

function handleFocus(e: React.FocusEvent<HTMLInputElement | HTMLSelectElement>) {
  e.currentTarget.style.borderColor = 'var(--accent-primary)';
  e.currentTarget.style.boxShadow = '0 0 0 3px color-mix(in srgb, var(--accent-primary) 20%, transparent)';
}

function handleBlur(e: React.FocusEvent<HTMLInputElement | HTMLSelectElement>) {
  e.currentTarget.style.borderColor = 'var(--border-default)';
  e.currentTarget.style.boxShadow = 'none';
}

export function ManifestForm({ fields, values, onChange, layout = 'stacked', disabled = false, onSubmit }: ManifestFormProps) {
  const formId = useId();
  const [revealed, setRevealed] = useState<Record<string, boolean>>({});
  const inline = layout === 'inline';

  function set(key: string, value: string) {
    onChange({ ...values, [key]: value });
  }

  function renderControl(field: PluginField, inputId: string) {
    const value = values[field.key] ?? '';

    if (field.type === 'boolean') {
      return (
        <div style={{ display: 'flex', alignItems: 'center', gap: 10, minHeight: 38 }}>
          <ToggleSwitch
            checked={value === 'true'}
            onChange={checked => set(field.key, checked ? 'true' : 'false')}
            disabled={disabled}
          />
          {inline && <span style={{ fontSize: 14, color: 'var(--text-secondary)' }}>{field.label}</span>}
        </div>
      );
    }

    // A choice list: shows the labels, submits the chosen value.
    if (field.type === 'select') {
      const options = field.options ?? [];
      return (
        <select
          id={inputId}
          value={value}
          onChange={e => set(field.key, e.target.value)}
          aria-label={inline ? field.label : undefined}
          aria-required={field.required || undefined}
          disabled={disabled}
          style={{ ...inputStyle, opacity: disabled ? 0.6 : 1 }}
          onFocus={handleFocus}
          onBlur={handleBlur}
        >
          {/* A value that is not among the choices (none stored yet, or a choice that went away) */}
          {!options.some(o => o.value === value) && <option value={value}>{value || 'Choose…'}</option>}
          {options.map(o => (
            <option key={o.value} value={o.value}>{o.label}</option>
          ))}
        </select>
      );
    }

    // A stored secret arrives as a placeholder, never in clear. Show an empty masked input that
    // says a value is saved; leaving it untouched sends the placeholder back, which keeps the
    // stored value. Typing replaces it.
    const isStoredSecret = field.secret && value === REDACTED;
    const visible = revealed[field.key] ?? false;
    const canReveal = field.secret && !isStoredSecret;
    const placeholder = isStoredSecret
      ? 'Saved — type to replace'
      : field.placeholder ?? (inline ? field.label : undefined);

    return (
      <div style={{ position: 'relative' }}>
        <input
          id={inputId}
          type={field.secret && !visible ? 'password' : field.type === 'number' ? 'number' : 'text'}
          inputMode={field.type === 'number' ? 'decimal' : undefined}
          value={isStoredSecret ? '' : value}
          onChange={e => set(field.key, e.target.value)}
          onKeyDown={e => { if (e.key === 'Enter' && onSubmit) onSubmit(); }}
          placeholder={placeholder}
          aria-label={inline ? field.label : undefined}
          aria-required={field.required || undefined}
          disabled={disabled}
          style={{ ...inputStyle, paddingRight: canReveal ? 58 : 13, opacity: disabled ? 0.6 : 1 }}
          onFocus={handleFocus}
          onBlur={handleBlur}
          autoComplete={field.secret ? 'new-password' : 'off'}
        />
        {canReveal && (
          <button
            type="button"
            onClick={() => setRevealed(prev => ({ ...prev, [field.key]: !visible }))}
            aria-label={`${visible ? 'Hide' : 'Show'} ${field.label}`}
            style={revealButtonStyle}
          >
            {visible ? 'hide' : 'show'}
          </button>
        )}
      </div>
    );
  }

  return (
    <div
      style={inline
        ? { display: 'flex', gap: 10, alignItems: 'flex-start', flexWrap: 'wrap', flex: 1, minWidth: 0 }
        : { display: 'flex', flexDirection: 'column', gap: 16 }}
    >
      {fields.map(field => {
        const inputId = `${formId}-${field.key}`;
        return (
          <div key={field.key} style={inline ? { flex: '1 1 180px', minWidth: 0 } : undefined}>
            {!inline && (
              <label htmlFor={field.type === 'boolean' ? undefined : inputId} style={labelStyle}>
                {field.label}
                {field.required && <span aria-hidden="true" style={{ color: 'var(--accent-primary)' }}> *</span>}
              </label>
            )}
            {renderControl(field, inputId)}
            {field.help && <div style={helpStyle}>{field.help}</div>}
          </div>
        );
      })}
    </div>
  );
}
