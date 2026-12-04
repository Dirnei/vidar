import React, { useEffect, useRef, useState } from 'react';
import type { Device } from '../types';
import { hostToolkit, publishHostToolkit } from '../cards/toolkit';
import type { CardHandle, CardMount } from '../cards/toolkit';

// Hosts a device card delivered by an integration: imports its module by address when (and only
// when) a device that uses it is shown, mounts it, feeds it every state change, and unmounts it
// on removal. Whatever goes wrong — the module cannot be fetched, has no `mount`, or throws while
// mounting, drawing or updating — is reported through `onFailed`; the page then draws the generic
// controls with <PluginCardNotice>. A failing card never takes the page down.

interface Props {
  /** Address of the card module, from the integration's manifest. */
  url: string;
  device: Device;
  state: Record<string, unknown>;
  cmd: (capabilityKey: string, value: unknown) => void;
  onFailed: (error: unknown) => void;
}

const STYLE = `
.pch-loading {
  position: relative; overflow: hidden; min-height: 132px;
  display: flex; align-items: center; gap: 12px; padding: 20px 22px;
  background: var(--bg-elevated); border: 1px solid var(--border-default);
  border-radius: var(--radius-md); box-shadow: var(--shadow-card);
  color: var(--text-muted); font-family: var(--font-body); font-size: 13px;
}
/* A single hairline that travels along the card's top edge: the same place every card carries
   its accent line, so the placeholder already sits where the card will. */
.pch-loading::before {
  content: ''; position: absolute; top: 0; left: 0; height: 2px; width: 28%;
  background: linear-gradient(90deg, transparent, var(--accent-primary), transparent);
  animation: pch-travel 1.6s ease-in-out infinite;
}
@keyframes pch-travel { from { transform: translateX(-100%); } to { transform: translateX(460%); } }
.pch-notice {
  grid-column: 1 / -1; display: flex; align-items: center; gap: 12px; flex-wrap: wrap;
  padding: 10px 14px; border-radius: var(--radius-sm);
  background: var(--accent-primary-dim);
  border: 1px solid color-mix(in srgb, var(--accent-primary) 30%, transparent);
  font-family: var(--font-body); font-size: 13px; line-height: 1.45; color: var(--text-secondary);
}
.pch-notice strong { color: var(--text-primary); font-weight: 600; }
.pch-notice button {
  margin-left: auto; padding: 4px 12px; font: inherit; font-size: 12px; font-weight: 600;
  color: var(--accent-primary); background: transparent; cursor: pointer;
  border: 1px solid color-mix(in srgb, var(--accent-primary) 45%, transparent);
  border-radius: var(--radius-sm); transition: background 0.15s;
}
.pch-notice button:hover { background: color-mix(in srgb, var(--accent-primary) 14%, transparent); }
.pch-notice button:focus-visible { outline: 2px solid var(--accent-primary); outline-offset: 2px; }
@media (prefers-reduced-motion: reduce) {
  .pch-loading::before { animation: none; width: 100%; opacity: 0.5; }
}
`;

function Styles() {
  return <style>{STYLE}</style>;
}

function MountedCard({ url, device, state, cmd, onFailed }: Props) {
  const containerRef = useRef<HTMLDivElement>(null);
  const handleRef = useRef<CardHandle | null>(null);
  const [ready, setReady] = useState(false);

  // The latest props, for the module that arrives later and for a stable `cmd`.
  const latest = useRef({ device, state, cmd, onFailed });
  latest.current = { device, state, cmd, onFailed };

  // Load and mount once; unmount when the host goes away. Another address is another card: the
  // boundary below is keyed by it, so this component starts over.
  useEffect(() => {
    let cancelled = false;

    const fail = (error: unknown) => {
      if (cancelled) return;
      cancelled = true;
      release();
      console.warn(`Plugin card ${url} failed`, error);
      latest.current.onFailed(error);
    };

    const release = () => {
      const handle = handleRef.current;
      handleRef.current = null;
      try { handle?.unmount(); } catch { /* a card that cannot clean up is still gone */ }
    };

    publishHostToolkit();
    import(/* @vite-ignore */ url)
      .then((module: { mount?: CardMount }) => {
        if (cancelled || !containerRef.current) return;
        if (typeof module.mount !== 'function') throw new Error('The card module does not export mount()');
        const handle = module.mount(containerRef.current, {
          device: latest.current.device,
          state: latest.current.state,
          cmd: (capabilityKey, value) => latest.current.cmd(capabilityKey, value),
          host: hostToolkit,
          // Reported from inside the card's own render: let that finish before unmounting it.
          onError: (error) => queueMicrotask(() => fail(error)),
        });
        if (!handle || typeof handle.update !== 'function' || typeof handle.unmount !== 'function') {
          throw new Error('mount() did not return a card handle');
        }
        handleRef.current = handle;
        setReady(true);
      })
      .catch(fail);

    return () => {
      cancelled = true;
      release();
    };
  }, [url]);

  // Hand every change of the device or its state to the mounted card.
  useEffect(() => {
    const handle = handleRef.current;
    if (!ready || !handle) return;
    try {
      handle.update({ device, state });
    } catch (error) {
      handleRef.current = null;
      try { handle.unmount(); } catch { /* already broken */ }
      console.warn(`Plugin card ${url} failed while updating`, error);
      onFailed(error);
    }
    // `onFailed`/`url` are deliberately not dependencies: only new data is a reason to update.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [ready, device, state]);

  return (
    <>
      <Styles />
      {!ready && (
        <div className="pch-loading" role="status" aria-live="polite">
          Loading this device's controls…
        </div>
      )}
      {/* The card draws into this element; React renders nothing inside it. */}
      <div ref={containerRef} style={ready ? undefined : { display: 'none' }} />
    </>
  );
}

// Catches what React itself raises around the host (a card normally renders in its own root and
// reports through `onError`, but a card may also hand elements to the host's React).
class Boundary extends React.Component<{ onFailed: (error: unknown) => void; children: React.ReactNode }, { failed: boolean }> {
  state = { failed: false };
  static getDerivedStateFromError() { return { failed: true }; }
  componentDidCatch(error: unknown) { this.props.onFailed(error); }
  render() { return this.state.failed ? null : this.props.children; }
}

export function PluginCardHost(props: Props) {
  return (
    <Boundary key={props.url} onFailed={props.onFailed}>
      <MountedCard {...props} />
    </Boundary>
  );
}

/** Shown above the generic controls when an integration's card could not be used. */
export function PluginCardNotice({ integration, onRetry }: { integration: string; onRetry?: () => void }) {
  return (
    <div className="pch-notice" role="status">
      <Styles />
      <span>
        <strong>{integration}'s card is unavailable.</strong>{' '}
        The standard controls are shown instead.
      </span>
      {onRetry && <button type="button" onClick={onRetry}>Try again</button>}
    </div>
  );
}
