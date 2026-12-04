interface Option<T extends string | number> {
  value: T;
  label: string;
}

interface Props<T extends string | number> {
  options: Option<T>[];
  value?: T;
  accent: string;
  onChange: (value: T) => void;
}

// Labeled dropdown for a capability with a fixed set of choices — numeric choices with labels
// (a ceiling fan's mode, a thermostat's operating mode) or the text values of an enum capability.
// One shared renderer so every such capability looks and behaves the same way everywhere it
// appears, whether inside the generic capability card or a bespoke rich card like ClimateCard.
export function EnumPicker<T extends string | number>({ options, value, accent, onChange }: Props<T>) {
  const selected = options.find(o => o.value === value);
  return (
    <>
      <div style={{ fontFamily: 'var(--font-heading)', fontSize: 22, fontWeight: 600, color: accent, marginBottom: 2 }}>
        {selected ? selected.label : (value ?? '—')}
      </div>
      <select
        value={selected ? String(selected.value) : ''}
        onChange={e => {
          // Map the DOM string back to the option so numeric choices stay numbers.
          const picked = options.find(o => String(o.value) === e.target.value);
          if (picked) onChange(picked.value);
        }}
        style={{
          marginTop: 10, width: '100%', padding: '8px 10px',
          background: 'var(--bg-hover)', color: 'var(--text-primary)',
          border: '1px solid var(--border-default)', borderRadius: 'var(--radius-sm)',
          fontFamily: 'var(--font-body)', fontSize: 14, cursor: 'pointer',
        }}
      >
        {!selected && <option value="" disabled>—</option>}
        {options.map(o => (
          <option key={String(o.value)} value={String(o.value)}>{o.label}</option>
        ))}
      </select>
    </>
  );
}
