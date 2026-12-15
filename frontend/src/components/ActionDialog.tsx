import React, { useEffect, useId, useRef, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { invokeAction } from '../api/client';
import type { PluginAction, PluginActionResult } from '../types';
import { ManifestForm, initialValues, firstMissingRequired } from './ManifestForm';

// Runs one action of an integration in a dialog, through however many follow-up steps the
// integration asks for. Everything shown comes from the integration: the inputs of each step are
// the fields its manifest declares, and each answer may name the next step together with values
// to carry into it (a challenge id, the account address, …). Those carried values are sent along
// and never shown. The dialog knows nothing about any particular integration.
//
// - A step that fails stays open with what was entered, and says why.
// - Messages and detail lines of the steps already taken stay visible.
// - It ends when an answer names no follow-up: the message and its detail lines (one per found
//   device, for example) are shown and the dialog offers to close.

interface ActionDialogProps {
  appId: string;
  /** The integration's name and icon, for the header. */
  appName: string;
  icon: string;
  /** The action to start with. */
  action: PluginAction;
  /** Every action of the integration, to look follow-ups up in. */
  actions: PluginAction[];
  onClose: () => void;
  /** Called after a step that may have changed the integration (anything but a failure). */
  onChanged: () => void;
}

interface CompletedStep {
  label: string;
  message: string;
  details: string[];
}

function ErrorBanner({ message }: { message: string }) {
  return (
    <div
      role="alert"
      style={{
        background: 'color-mix(in srgb, var(--accent-red) 12%, transparent)',
        border: '1px solid color-mix(in srgb, var(--accent-red) 35%, transparent)',
        borderRadius: 'var(--radius-sm)',
        padding: '10px 14px',
        fontSize: 13,
        color: 'var(--accent-red)',
        lineHeight: 1.45,
      }}
    >
      {message}
    </div>
  );
}

function DetailList({ details }: { details: string[] }) {
  if (details.length === 0) return null;
  return (
    <ul style={{ listStyle: 'none', margin: 0, padding: 0, display: 'flex', flexDirection: 'column', gap: 6 }}>
      {details.map((line, i) => (
        <li
          key={i}
          style={{
            display: 'flex', alignItems: 'center', gap: 10,
            background: 'var(--bg-hover)', border: '1px solid var(--border-default)',
            borderRadius: 'var(--radius-sm)', padding: '8px 12px',
            fontSize: 13, color: 'var(--text-primary)', textAlign: 'left',
          }}
        >
          <span style={{ width: 6, height: 6, borderRadius: '50%', background: 'var(--accent-green)', flexShrink: 0 }} />
          <span style={{ minWidth: 0, overflowWrap: 'anywhere' }}>{line}</span>
        </li>
      ))}
    </ul>
  );
}

// What the steps already taken said: stays in view while the next step asks for its inputs.
function StepTrail({ steps }: { steps: CompletedStep[] }) {
  if (steps.length === 0) return null;
  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
      {steps.map((step, i) => (
        <div key={i} style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
          <div style={{
            display: 'flex', alignItems: 'flex-start', gap: 10,
            fontSize: 13, color: 'var(--text-muted)',
            background: 'var(--bg-hover)', borderRadius: 'var(--radius-sm)', padding: '8px 12px',
          }}>
            <svg width="13" height="10" viewBox="0 0 13 10" fill="none" aria-hidden="true" style={{ flexShrink: 0, marginTop: 4 }}>
              <path d="M1 5L5 9L12 1" stroke="var(--accent-green)" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" />
            </svg>
            <span style={{ color: 'var(--text-secondary)', lineHeight: 1.45 }}>{step.message}</span>
          </div>
          <DetailList details={step.details} />
        </div>
      ))}
    </div>
  );
}

/** "Edit" alone says too little in a dialog: an item's action is named with its item. */
function titleOf(action: PluginAction): string {
  return action.item ? `${action.label} ${action.item}` : action.label;
}

export function ActionDialog({ appId, appName, icon, action, actions, onClose, onChanged }: ActionDialogProps) {
  const navigate = useNavigate();
  const titleId = useId();
  const bodyRef = useRef<HTMLDivElement>(null);

  const [current, setCurrent] = useState<PluginAction>(action);
  const [values, setValues] = useState<Record<string, string>>(() => initialValues(action.inputs));
  // Values the previous step handed over for this one. Sent along, never shown.
  const [carried, setCarried] = useState<Record<string, string>>({});
  const [trail, setTrail] = useState<CompletedStep[]>([]);
  const [running, setRunning] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [final, setFinal] = useState<PluginActionResult | null>(null);

  // Escape closes, as clicking the backdrop does.
  useEffect(() => {
    function onKey(e: KeyboardEvent) {
      if (e.key === 'Escape') onClose();
    }
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [onClose]);

  // Put the cursor into the first input of each step.
  useEffect(() => {
    if (final) return;
    bodyRef.current?.querySelector<HTMLElement>('input, select')?.focus();
  }, [current, final]);

  const missing = firstMissingRequired(current.inputs, values);

  async function submit(e?: React.FormEvent) {
    e?.preventDefault();
    if (running || missing) return;
    setRunning(true);
    setError(null);
    try {
      const result = await invokeAction(appId, current.id, { ...carried, ...values });

      // A failed step stays where it is, with what was entered.
      if (result.outcome === 'error') {
        setError(result.message);
        return;
      }

      onChanged();

      if (result.next) {
        const next = actions.find(a => a.id === result.next!.actionId);
        if (!next) {
          setError('The integration asked for a next step it does not offer.');
          return;
        }
        setTrail(prev => [...prev, { label: current.label, message: result.message, details: result.details ?? [] }]);
        setCarried(result.next.values ?? {});
        setCurrent(next);
        setValues(initialValues(next.inputs));
        return;
      }

      setFinal(result);
    } catch (err) {
      setError(err instanceof Error ? err.message : `${current.label} failed`);
    } finally {
      setRunning(false);
    }
  }

  function goToSetup() {
    onClose();
    navigate('/discovered');
  }

  const pending = final?.outcome === 'pending';
  const tone = pending ? 'var(--accent-blue)' : 'var(--accent-green)';
  const finalDetails = final?.details ?? [];

  return (
    <div className="modal-overlay" onClick={e => e.target === e.currentTarget && onClose()}>
      <div
        className="modal-dialog"
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        style={{
          width: 440,
          maxWidth: 'calc(100vw - 32px)',
          maxHeight: 'calc(100vh - 48px)',
          overflowY: 'auto',
          gap: 0,
        }}
      >
        {/* Header */}
        <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', marginBottom: 20 }}>
          <div style={{ display: 'flex', alignItems: 'center', gap: 10, minWidth: 0 }}>
            <span style={{ fontSize: 22, lineHeight: 1 }} aria-hidden="true">{icon}</span>
            <div style={{ minWidth: 0 }}>
              <div
                id={titleId}
                style={{
                  fontFamily: 'var(--font-heading)',
                  fontSize: 17,
                  fontWeight: 700,
                  color: 'var(--text-primary)',
                }}
              >
                {final ? titleOf(action) : titleOf(current)}
              </div>
              <div style={{ fontSize: 12, color: 'var(--text-muted)', marginTop: 2 }}>{appName}</div>
            </div>
          </div>
          <button
            type="button"
            onClick={onClose}
            aria-label="Close"
            style={{
              background: 'none',
              border: 'none',
              padding: '4px 6px',
              cursor: 'pointer',
              color: 'var(--text-muted)',
              fontSize: 18,
              lineHeight: 1,
              borderRadius: 'var(--radius-sm)',
              transition: 'color 0.15s',
              alignSelf: 'flex-start',
            }}
            onMouseEnter={e => (e.currentTarget.style.color = 'var(--text-primary)')}
            onMouseLeave={e => (e.currentTarget.style.color = 'var(--text-muted)')}
          >
            ✕
          </button>
        </div>

        <div ref={bodyRef} style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
          <StepTrail steps={trail} />

          {final ? (
            // The end: the integration's message, what it found, and a way out.
            <div style={{ display: 'flex', flexDirection: 'column', alignItems: 'center', gap: 18, padding: '8px 0 0' }}>
              <div style={{
                width: 56,
                height: 56,
                borderRadius: '50%',
                background: `color-mix(in srgb, ${tone} 15%, transparent)`,
                border: `2px solid color-mix(in srgb, ${tone} 40%, transparent)`,
                display: 'flex',
                alignItems: 'center',
                justifyContent: 'center',
              }}>
                {pending ? (
                  <span style={{ fontSize: 22, lineHeight: 1, color: tone }} aria-hidden="true">…</span>
                ) : (
                  <svg width="24" height="19" viewBox="0 0 24 19" fill="none" aria-hidden="true">
                    <path d="M2 10L9 17L22 2" stroke={tone} strokeWidth="2.5" strokeLinecap="round" strokeLinejoin="round" />
                  </svg>
                )}
              </div>

              <div role="status" style={{ fontSize: 14, color: 'var(--text-secondary)', lineHeight: 1.6, textAlign: 'center', maxWidth: 340 }}>
                {final.message}
              </div>

              {finalDetails.length > 0 && (
                <div style={{ alignSelf: 'stretch' }}>
                  <DetailList details={finalDetails} />
                </div>
              )}

              <div style={{ display: 'flex', gap: 10, flexWrap: 'wrap', justifyContent: 'center' }}>
                {finalDetails.length > 0 && (
                  <button type="button" className="btn-secondary" onClick={goToSetup}>
                    Go to Setup
                  </button>
                )}
                <button type="button" className="btn-primary" onClick={onClose} style={{ minWidth: 120 }}>
                  Close
                </button>
              </div>
            </div>
          ) : (
            <form onSubmit={submit} style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
              {current.description && (
                <div style={{ fontSize: 13, color: 'var(--text-muted)', lineHeight: 1.5 }}>{current.description}</div>
              )}

              {current.inputs.length > 0 && (
                <ManifestForm fields={current.inputs} values={values} onChange={setValues} disabled={running} />
              )}

              {error && <ErrorBanner message={error} />}

              <div style={{ display: 'flex', justifyContent: 'space-between', gap: 10, marginTop: 4 }}>
                <button type="button" className="btn-secondary" onClick={onClose} disabled={running}>
                  Cancel
                </button>
                <button
                  type="submit"
                  className="btn-primary"
                  disabled={running || !!missing}
                  style={{ opacity: running || missing ? 0.5 : 1, minWidth: 120 }}
                >
                  {running ? 'Working…' : current.label}
                </button>
              </div>
            </form>
          )}
        </div>
      </div>
    </div>
  );
}
