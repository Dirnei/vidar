// Delivered by this plugin: built to ui/dist/card.js (npm run build), embedded in the worker and
// served by the host. It imports only the plugin SDK — see docs/plugin-ui.md.
import React from 'react';
import { defineCard } from '@vidar/plugin-sdk';
import type { Device } from '@vidar/plugin-sdk';

// The Samsung TV as one card, built from the shape of the remote it replaces: a continuous
// navigation ring with OK in the hub, flanked by the volume and channel rockers, exactly where the
// One Remote puts them. The form carries information — the volume rocker shows a live number
// because UPnP reports volume back, the channel rocker shows none because the TV reports nothing
// about channels. Every other key here is write-only and is styled to look it.
//
// Art Mode (Frame models only) sits beside power rather than inside it: on a Frame, "off" means
// the panel is showing a picture, and the card says so instead of pretending the TV is dark.

interface Props {
  device: Device;
  state: Record<string, unknown>;
  cmd: (capabilityKey: string, value: unknown) => void;
}

const styles = `
.stv-card { position: relative; background: var(--bg-elevated); border: 1px solid var(--border-default);
  border-radius: var(--radius-md); padding: 20px 22px; box-shadow: var(--shadow-card); }
.stv-rule { height: 1px; background: var(--border-subtle); margin: 20px 0; }
.stv-label { font-size: 10px; font-weight: 600; text-transform: uppercase; letter-spacing: 0.08em;
  color: var(--text-muted); font-family: var(--font-body); }

/* Header */
.stv-head { display: flex; align-items: center; gap: 16px; flex-wrap: wrap; }
.stv-power { width: 46px; height: 46px; border-radius: 50%; display: grid; place-items: center;
  border: 1px solid var(--border-default); background: var(--bg-hover); color: var(--text-secondary);
  transition: color 0.18s, border-color 0.18s, background 0.18s, box-shadow 0.18s; flex: none; }
.stv-power:hover { border-color: var(--accent-primary); color: var(--accent-primary); }
.stv-power[data-on="true"] { color: var(--accent-primary); border-color: var(--accent-primary);
  background: var(--accent-primary-dim); box-shadow: 0 0 0 4px var(--accent-primary-dim); }
.stv-status { font-family: var(--font-heading); font-size: 20px; font-weight: 600; letter-spacing: -0.01em;
  color: var(--text-primary); line-height: 1.2; }
.stv-sub { font-size: 12px; color: var(--text-muted); margin-top: 2px; }

/* Art mode — a switch, not a button: it has real state and stays where you left it. */
.stv-art { margin-left: auto; display: flex; align-items: center; gap: 10px; }
.stv-switch { width: 46px; height: 26px; border-radius: 13px; padding: 3px; flex: none;
  background: var(--bg-hover); border: 1px solid var(--border-default); transition: background 0.2s, border-color 0.2s; }
.stv-switch span { display: block; width: 18px; height: 18px; border-radius: 50%; background: var(--text-muted);
  transition: transform 0.2s, background 0.2s; }
.stv-switch[data-on="true"] { background: var(--accent-teal-dim); border-color: var(--accent-teal); }
.stv-switch[data-on="true"] span { transform: translateX(20px); background: var(--accent-teal); }

/* App chips */
.stv-apps { display: flex; flex-wrap: wrap; gap: 8px; }
.stv-app { padding: 8px 14px; border-radius: var(--radius-sm); border: 1px solid var(--border-default);
  background: var(--bg-hover); color: var(--text-secondary); font-family: var(--font-heading);
  font-size: 13px; font-weight: 500; transition: color 0.15s, border-color 0.15s, background 0.15s; }
.stv-app:hover { color: var(--accent-primary); border-color: var(--accent-primary); background: var(--accent-primary-dim); }

/* The remote proper */
.stv-remote { display: flex; align-items: center; justify-content: center; gap: clamp(18px, 5vw, 44px);
  flex-wrap: wrap; outline: none; }
.stv-remote:focus-visible { outline: 2px solid var(--accent-primary); outline-offset: 12px; border-radius: var(--radius-md); }

.stv-ring { position: relative; width: clamp(172px, 44vw, 198px); aspect-ratio: 1; border-radius: 50%; flex: none;
  background: radial-gradient(circle at 50% 28%, var(--bg-hover), var(--bg-surface) 72%);
  border: 1px solid var(--border-default); box-shadow: inset 0 1px 2px rgba(0,0,0,0.4); }
/* The groove the thumb follows — what makes it read as a ring rather than a dark disc. */
.stv-ring::after { content: ''; position: absolute; inset: 7%; border-radius: 50%;
  border: 1px solid var(--border-subtle); pointer-events: none; }
.stv-quad { position: absolute; inset: 0; border-radius: 50%; display: flex; color: var(--text-secondary);
  background: transparent; transition: background 0.15s, color 0.15s; }
.stv-quad:hover, .stv-quad[data-flash="true"] { background: var(--accent-primary-dim); color: var(--accent-primary); }
.stv-quad:focus-visible { outline: 2px solid var(--accent-primary); outline-offset: -2px; }
.stv-q-up { clip-path: polygon(50% 50%, 0 0, 100% 0); align-items: flex-start; justify-content: center; padding-top: 12px; }
.stv-q-right { clip-path: polygon(50% 50%, 100% 0, 100% 100%); align-items: center; justify-content: flex-end; padding-right: 12px; }
.stv-q-down { clip-path: polygon(50% 50%, 100% 100%, 0 100%); align-items: flex-end; justify-content: center; padding-bottom: 12px; }
.stv-q-left { clip-path: polygon(50% 50%, 0 100%, 0 0); align-items: center; justify-content: flex-start; padding-left: 12px; }
.stv-ok { position: absolute; top: 50%; left: 50%; transform: translate(-50%, -50%); width: 42%; height: 42%;
  border-radius: 50%; background: var(--bg-elevated); border: 1px solid var(--border-default);
  font-family: var(--font-heading); font-size: 14px; font-weight: 600; letter-spacing: 0.06em;
  color: var(--text-secondary); transition: color 0.15s, border-color 0.15s, background 0.15s; }
.stv-ok:hover, .stv-ok[data-flash="true"] { color: var(--accent-primary); border-color: var(--accent-primary);
  background: var(--accent-primary-dim); }

/* Rockers: the pill the thumb rides. Volume carries a number, channel deliberately does not. */
/* Both rockers share one column shape so their pills line up with the ring's centre, whether or
   not the column carries a control underneath (volume has Mute; channel has nothing to put there). */
.stv-rocker { display: flex; flex-direction: column; align-items: center; gap: 10px; }
.stv-rocker-cap { min-height: 36px; display: flex; align-items: flex-start; }
.stv-pill { display: flex; flex-direction: column; align-items: center; width: 58px; border-radius: 29px;
  border: 1px solid var(--border-default); background: var(--bg-surface); overflow: hidden; }
.stv-step { width: 100%; height: 40px; display: grid; place-items: center; color: var(--text-secondary);
  transition: background 0.15s, color 0.15s; }
.stv-step:hover, .stv-step[data-flash="true"] { background: var(--accent-primary-dim); color: var(--accent-primary); }
.stv-step:focus-visible { outline: 2px solid var(--accent-primary); outline-offset: -2px; }
.stv-readout { font-family: var(--font-heading); font-size: 19px; font-weight: 600; color: var(--accent-primary);
  padding: 4px 0; min-height: 30px; display: grid; place-items: center; }
.stv-readout[data-known="false"] { color: var(--text-muted); }
.stv-slug { font-family: var(--font-body); font-size: 10px; font-weight: 700; letter-spacing: 0.1em;
  color: var(--text-muted); padding: 8px 0; }

/* Key rows */
.stv-keys { display: flex; flex-wrap: wrap; gap: 8px; justify-content: center; }
.stv-key { display: inline-flex; align-items: center; gap: 7px; padding: 9px 14px; border-radius: var(--radius-sm);
  border: 1px solid var(--border-subtle); background: transparent; color: var(--text-secondary);
  font-family: var(--font-body); font-size: 12px; font-weight: 600; letter-spacing: 0.02em;
  transition: color 0.15s, border-color 0.15s, background 0.15s; }
.stv-key:hover, .stv-key[data-flash="true"] { color: var(--accent-primary); border-color: var(--accent-primary);
  background: var(--accent-primary-dim); }
.stv-key:focus-visible { outline: 2px solid var(--accent-primary); outline-offset: 2px; }
.stv-key[data-tone="mute-on"] { color: var(--accent-red); border-color: var(--accent-red); background: var(--accent-red-dim); }

.stv-foot { display: flex; align-items: center; justify-content: space-between; gap: 16px; flex-wrap: wrap; }

/* Unreachable TV: the keys go nowhere, so they stop looking like they would. Power stays lit —
   Wake-on-LAN is precisely the thing you press when the TV is not answering. */
.stv-dim { opacity: 0.45; transition: opacity 0.2s; }

@media (prefers-reduced-motion: reduce) {
  .stv-card *, .stv-card *::before { transition: none !important; }
}
`;

// ── Icons ──────────────────────────────────────────────────────────────────
// Local, stroke-based and sized by the caller. The shared CapabilityIcon set has no remote keys.

const S = (p: { d: string; size?: number }) => (
  <svg width={p.size ?? 16} height={p.size ?? 16} viewBox="0 0 24 24" fill="none" stroke="currentColor"
    strokeWidth={1.8} strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <path d={p.d} />
  </svg>
);

const IconPower = ({ size = 20 }) => (
  <svg width={size} height={size} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={1.8}
    strokeLinecap="round" aria-hidden="true">
    <path d="M12 3v9" /><path d="M18.4 6.6a9 9 0 1 1-12.8 0" />
  </svg>
);
const IconChevron = ({ dir, size = 18 }: { dir: 'up' | 'down' | 'left' | 'right'; size?: number }) => {
  const d = { up: 'M6 15l6-6 6 6', down: 'M6 9l6 6 6-6', left: 'M15 6l-6 6 6 6', right: 'M9 6l6 6-6 6' }[dir];
  return <S d={d} size={size} />;
};
const IconPlus = () => <S d="M12 5v14M5 12h14" />;
const IconMinus = () => <S d="M5 12h14" />;
const IconMute = ({ on }: { on: boolean }) => (
  <svg width={15} height={15} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={1.8}
    strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <path d="M11 5 6 9H3v6h3l5 4z" />
    {on ? <path d="M17 9l4 6M21 9l-4 6" /> : <path d="M16 9a4 4 0 0 1 0 6" />}
  </svg>
);
const IconArt = () => (
  <svg width={15} height={15} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={1.6}
    strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <rect x="3" y="4" width="18" height="16" rx="1.5" /><path d="M6 16l4-5 3 3.5 2-2.5 3 4" />
  </svg>
);

// ── Key tables ─────────────────────────────────────────────────────────────
// Capability key → what the button says. Rendered only when the TV actually reports the capability.

const NAV_KEYS: Array<{ cap: string; label: string; icon: React.ReactNode }> = [
  { cap: 'nav_back', label: 'Back', icon: <S d="M9 14L4 9l5-5" /> },
  { cap: 'key_home', label: 'Home', icon: <S d="M3 10.5 12 3l9 7.5V21H3z" /> },
  { cap: 'key_menu', label: 'Menu', icon: <S d="M4 7h16M4 12h16M4 17h16" /> },
  { cap: 'key_guide', label: 'Guide', icon: <S d="M4 5h16v14H4zM9 5v14M4 10h5M4 14h5" /> },
  { cap: 'source', label: 'Source', icon: <S d="M4 8h12M4 8l3-3M4 8l3 3M20 16H8M20 16l-3-3M20 16l-3 3" /> },
];

const TRANSPORT_KEYS: Array<{ cap: string; label: string; icon: React.ReactNode }> = [
  { cap: 'media_rewind', label: 'Rewind', icon: <S d="M11 6L4 12l7 6zM20 6l-7 6 7 6z" /> },
  { cap: 'media_play', label: 'Play', icon: <S d="M7 4l12 8-12 8z" /> },
  { cap: 'media_pause', label: 'Pause', icon: <S d="M9 5v14M15 5v14" /> },
  { cap: 'media_stop', label: 'Stop', icon: <S d="M6 6h12v12H6z" /> },
  { cap: 'media_fast_forward', label: 'Forward', icon: <S d="M13 6l7 6-7 6zM4 6l7 6-7 6z" /> },
];

function SamsungTvCard({ device, state, cmd }: Props) {
  const caps = React.useMemo(() => new Set(device.capabilities.map(c => c.key)), [device.capabilities]);
  const has = (k: string) => caps.has(k);

  // Momentary keys report nothing back, so the only honest feedback is local: light the key you hit.
  const [flash, setFlash] = React.useState<string | null>(null);
  const lightUp = React.useCallback((key: string) => {
    setFlash(key);
    window.setTimeout(() => setFlash(f => (f === key ? null : f)), 180);
  }, []);
  const press = React.useCallback((key: string, value: unknown = true) => {
    lightUp(key);
    cmd(key, value);
  }, [cmd, lightUp]);

  const offline = device.online === false;
  const powerOn = state['power'] === true;
  const artOn = state['art_mode'] === true;
  const muted = state['mute'] === true;
  const serverVolume = typeof state['volume'] === 'number' ? (state['volume'] as number) : null;

  // Volume is polled every 10s, so a press would otherwise sit unmoved for seconds. Track it
  // locally and hand control back the moment the TV reports a new value.
  const [volume, setVolume] = React.useState<number | null>(serverVolume);
  React.useEffect(() => { setVolume(serverVolume); }, [serverVolume]);
  // One press, one command. An absolute set when the TV reports a level to step from (UPnP), the
  // step key otherwise — sending both would move the volume twice.
  // A TV whose sound goes to a receiver or soundbar reports a fixed 0 and ignores absolute sets,
  // but forwards the step keys to that device. So at 0 the key is sent: it is right for external
  // audio and equally right for a TV that really is at 0.
  const stepVolume = (delta: number) => {
    const key = delta > 0 ? 'volume_up' : 'volume_down';
    lightUp(key);
    if (has('volume') && volume !== null && !(serverVolume === 0 && has(key))) {
      const next = Math.max(0, Math.min(100, volume + delta));
      setVolume(next);
      cmd('volume', next);
    } else if (has(key)) {
      cmd(key, true);
    }
  };

  // Physical arrow keys drive the ring while the remote has focus — the point of a remote is that
  // you do not aim at it. Scoped to the remote region so the rest of the page keeps its keys.
  const onKeyDown = (e: React.KeyboardEvent) => {
    const map: Record<string, string> = {
      ArrowUp: 'nav_up', ArrowDown: 'nav_down', ArrowLeft: 'nav_left', ArrowRight: 'nav_right',
      Enter: 'nav_enter', ' ': 'nav_enter', Escape: 'nav_back', Backspace: 'nav_back',
    };
    const cap = map[e.key];
    if (!cap || !has(cap)) return;
    if (e.target !== e.currentTarget) return; // let real buttons handle their own keys
    e.preventDefault();
    press(cap);
  };

  const appCap = device.capabilities.find(c => c.key === 'app_launch');
  const hasRing = ['nav_up', 'nav_down', 'nav_left', 'nav_right'].some(has);
  const hasVolumeRocker = has('volume_up') || has('volume_down') || has('volume');
  const hasChannelRocker = has('channel_up') || has('channel_down');
  const navKeys = NAV_KEYS.filter(k => has(k.cap));
  const transport = TRANSPORT_KEYS.filter(k => has(k.cap));

  // What the panel is actually doing. On a Frame, power off means it is showing a picture, and
  // saying "Off" there would be a lie.
  const status = state['power'] === undefined ? 'Unknown'
    : powerOn ? 'On'
    : artOn ? 'Showing art'
    : 'Off';

  return (
    <div className="stv-card">
      <style>{styles}</style>

      <div className="stv-head">
        {has('power') && (
          <button
            className="stv-power"
            data-on={powerOn}
            aria-pressed={powerOn}
            aria-label={powerOn ? 'Turn TV off' : 'Turn TV on'}
            onClick={() => cmd('power', !powerOn)}
          >
            <IconPower />
          </button>
        )}
        <div>
          <div className="stv-status">{status}</div>
          {/* The page header already carries the name; the model is the thing it doesn't say. */}
          {device.settings?.model && <div className="stv-sub">{device.settings.model}</div>}
        </div>

        {has('art_mode') && (
          <div className="stv-art">
            <span className="stv-label" style={{ display: 'inline-flex', alignItems: 'center', gap: 6 }}>
              <IconArt />Art Mode
            </span>
            <button
              className="stv-switch"
              data-on={artOn}
              role="switch"
              aria-checked={artOn}
              aria-label="Art Mode"
              onClick={() => cmd('art_mode', !artOn)}
            >
              <span />
            </button>
          </div>
        )}
      </div>

      {appCap?.options && appCap.options.length > 0 && (
        <div className={offline ? 'stv-dim' : undefined}>
          <div className="stv-rule" />
          <div className="stv-label" style={{ marginBottom: 10 }}>Apps</div>
          <div className="stv-apps">
            {appCap.options.map(opt => (
              <button key={opt.value} className="stv-app" onClick={() => cmd('app_launch', opt.value)}>
                {opt.label}
              </button>
            ))}
          </div>
        </div>
      )}

      {(hasRing || hasVolumeRocker || hasChannelRocker) && (
        <div className={offline ? 'stv-dim' : undefined}>
          <div className="stv-rule" />
          <div
            className="stv-remote"
            tabIndex={hasRing ? 0 : -1}
            role="group"
            aria-label="TV remote — arrow keys navigate, Enter selects"
            onKeyDown={onKeyDown}
          >
            {hasVolumeRocker && (
              <div className="stv-rocker">
                <div className="stv-pill">
                  <button className="stv-step" data-flash={flash === 'volume_up'} aria-label="Volume up"
                    onClick={() => stepVolume(1)}><IconPlus /></button>
                  <div className="stv-readout" data-known={volume !== null} aria-live="polite">
                    {volume !== null ? Math.round(volume) : '—'}
                  </div>
                  <button className="stv-step" data-flash={flash === 'volume_down'} aria-label="Volume down"
                    onClick={() => stepVolume(-1)}><IconMinus /></button>
                </div>
                <div className="stv-rocker-cap">
                  {has('mute') && (
                    <button
                      className="stv-key"
                      data-tone={muted ? 'mute-on' : undefined}
                      aria-pressed={muted}
                      aria-label={muted ? 'Unmute' : 'Mute'}
                      onClick={() => cmd('mute', !muted)}
                    >
                      <IconMute on={muted} />{muted ? 'Muted' : 'Mute'}
                    </button>
                  )}
                </div>
              </div>
            )}

            {hasRing && (
              <div className="stv-ring">
                {([
                  ['up', 'nav_up', 'stv-q-up'], ['right', 'nav_right', 'stv-q-right'],
                  ['down', 'nav_down', 'stv-q-down'], ['left', 'nav_left', 'stv-q-left'],
                ] as const).map(([dir, cap, cls]) => has(cap) && (
                  <button key={cap} className={`stv-quad ${cls}`} data-flash={flash === cap}
                    aria-label={`Navigate ${dir}`} onClick={() => press(cap)}>
                    <IconChevron dir={dir} size={21} />
                  </button>
                ))}
                {has('nav_enter') && (
                  <button className="stv-ok" data-flash={flash === 'nav_enter'} aria-label="Select"
                    onClick={() => press('nav_enter')}>OK</button>
                )}
              </div>
            )}

            {hasChannelRocker && (
              <div className="stv-rocker">
                <div className="stv-pill">
                  <button className="stv-step" data-flash={flash === 'channel_up'} aria-label="Channel up"
                    onClick={() => press('channel_up')}><IconChevron dir="up" /></button>
                  {/* No readout: the TV reports nothing about the current channel. */}
                  <div className="stv-slug">CH</div>
                  <button className="stv-step" data-flash={flash === 'channel_down'} aria-label="Channel down"
                    onClick={() => press('channel_down')}><IconChevron dir="down" /></button>
                </div>
                <div className="stv-rocker-cap" />
              </div>
            )}
          </div>
        </div>
      )}

      {(navKeys.length > 0 || transport.length > 0) && (
        <div className={offline ? 'stv-dim' : undefined}>
          <div className="stv-rule" />
          <div className="stv-foot">
            {transport.length > 0 && (
              <div className="stv-keys">
                {transport.map(k => (
                  <button key={k.cap} className="stv-key" data-flash={flash === k.cap}
                    aria-label={k.label} title={k.label} onClick={() => press(k.cap)}>
                    {k.icon}
                  </button>
                ))}
              </div>
            )}
            {navKeys.length > 0 && (
              <div className="stv-keys">
                {navKeys.map(k => (
                  <button key={k.cap} className="stv-key" data-flash={flash === k.cap}
                    onClick={() => press(k.cap)}>
                    {k.icon}{k.label}
                  </button>
                ))}
              </div>
            )}
          </div>
        </div>
      )}
    </div>
  );
}

// The card module's one export: the host calls it to draw the card into the device page.
export const mount = defineCard(SamsungTvCard);
