import React, { useCallback, useEffect, useState } from 'react';
import { useParams, useNavigate } from 'react-router-dom';
import type { Device, Room, StateHistoryEntry, CommandHistoryEntry, CapabilityDescriptor, CapabilityField, UnitType, PluginField } from '../types';
import { getDevice, getRooms, getApplications, sendCommand, updateDeviceSettings, deleteDevice, getDeviceStateHistory, getDeviceCommandHistory, errorMessage } from '../api/client';
import { ManifestForm, initialValues } from '../components/ManifestForm';
import { subscribeDeviceHealth, subscribeDeviceState, subscribePluginHealth } from '../api/sse';
import { relativeTimeAgo } from '../utils/relativeTime';
import { useCoalescedReload } from '../utils/coalesce';
import { deviceTypeLabel } from '../utils/deviceType';
import { ToggleSwitch } from '../components/ToggleSwitch';
import { ProgressBar } from '../components/ProgressBar';
import { StatusDot } from '../components/StatusDot';
import { SliderControl } from '../components/SliderControl';
import { CapabilityIcon, primaryCapabilityIcon } from '../components/CapabilityIcon';
import { ColorWheel, ColorTempSlider } from '../components/ColorPicker';
import { EnumPicker } from '../components/EnumPicker';
import { useExpertMode } from '../components/ExpertMode';
import { VacuumCard } from '../components/VacuumCard';
import { BambuPrinterCard } from '../components/BambuPrinterCard';
import { ClimateCard } from '../components/ClimateCard';
import { SpotifyPlayerCard } from '../components/SpotifyPlayerCard';
import { SamsungTvCard } from '../components/SamsungTvCard';

export function DeviceDetailPage() {
  const { id } = useParams<{ id: string }>();
  const navigate = useNavigate();
  const { expert } = useExpertMode();
  const [device, setDevice] = useState<Device | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  // History state
  const [historyTab, setHistoryTab] = useState<'state' | 'commands'>('state');
  const [stateHistory, setStateHistory] = useState<StateHistoryEntry[]>([]);
  const [commandHistory, setCommandHistory] = useState<CommandHistoryEntry[]>([]);
  const [historySkip, setHistorySkip] = useState(0);
  const [historyLoading, setHistoryLoading] = useState(false);

  // Edit mode state
  const [editing, setEditing] = useState(false);
  const [editName, setEditName] = useState('');
  const [editRoomId, setEditRoomId] = useState('');
  // Per-device settings the device's integration declares in its manifest (an address, say),
  // and their values while editing. Nothing here is chosen by integration name.
  const [deviceSettingFields, setDeviceSettingFields] = useState<PluginField[]>([]);
  const [editSettings, setEditSettings] = useState<Record<string, string>>({});
  const [rooms, setRooms] = useState<Room[]>([]);
  const [saving, setSaving] = useState(false);
  const [saveError, setSaveError] = useState<string | null>(null);
  const [updateSent, setUpdateSent] = useState(false);
  // The last rejected command: which capability, and the platform's reason. Shown next to that
  // capability's control until a command to it succeeds.
  const [cmdError, setCmdError] = useState<CommandError | null>(null);

  const loadDevice = useCallback(async () => {
    if (!id) return;
    try {
      const d = await getDevice(id);
      setDevice(d);
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Failed to load device');
    } finally {
      setLoading(false);
    }
  }, [id]);

  const scheduleReload = useCoalescedReload(loadDevice);

  useEffect(() => {
    loadDevice();
    const unsubs = [
      subscribeDeviceState((evt) => {
        if (evt.deviceId === id) scheduleReload();
      }),
      subscribeDeviceHealth((evt) => {
        if (evt.deviceId === id) scheduleReload();
      }),
      // Plugin transitions change this device's effective health; refetch gives the joined view.
      subscribePluginHealth(() => scheduleReload()),
    ];
    return () => unsubs.forEach((u) => u());
  }, [loadDevice, id, scheduleReload]);

  useEffect(() => {
    if (!id || !expert) return;
    setHistorySkip(0);
    setStateHistory([]);
    setCommandHistory([]);
  }, [id, expert, historyTab]);

  const loadHistory = useCallback(async (skip: number) => {
    if (!id) return;
    setHistoryLoading(true);
    try {
      if (historyTab === 'state') {
        const entries = await getDeviceStateHistory(id, skip, 20);
        setStateHistory(prev => skip === 0 ? entries : [...prev, ...entries]);
      } else {
        const entries = await getDeviceCommandHistory(id, skip, 20);
        setCommandHistory(prev => skip === 0 ? entries : [...prev, ...entries]);
      }
      setHistorySkip(skip + 20);
    } catch { /* ignore */ }
    finally { setHistoryLoading(false); }
  }, [id, historyTab]);

  useEffect(() => {
    if (!expert) return;
    loadHistory(0);
  }, [expert, loadHistory]);

  async function enterEditMode() {
    if (!device) return;
    setEditName(device.name);
    setEditRoomId(device.roomId ?? '');
    setSaveError(null);
    try {
      const roomList = await getRooms();
      setRooms(roomList);
    } catch { /* use empty list */ }
    let fields: PluginField[] = [];
    try {
      const apps = await getApplications();
      fields = apps.find(a => a.id === device.communicationType)?.manifest?.deviceSettings ?? [];
    } catch { /* no device settings form */ }
    setDeviceSettingFields(fields);
    setEditSettings(initialValues(fields, device.settings));
    setEditing(true);
  }

  function cancelEdit() {
    setEditing(false);
    setSaveError(null);
  }

  async function saveEdit() {
    if (!id || !device) return;
    setSaving(true);
    setSaveError(null);
    try {
      const nameChanged = editName.trim() !== device.name;
      const roomChanged = editRoomId !== (device.roomId ?? '');
      // Only what actually changed is sent; an emptied field is left as it was.
      const changedSettings: Record<string, string> = {};
      for (const field of deviceSettingFields) {
        const value = (editSettings[field.key] ?? '').trim();
        if (value && value !== (device.settings?.[field.key] ?? '')) changedSettings[field.key] = value;
      }

      if (nameChanged || roomChanged) {
        const res = await fetch(`/api/devices/${id}`, {
          method: 'PUT',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ name: editName.trim(), roomId: editRoomId }),
        });
        if (!res.ok) throw new Error(`Failed to update device: ${res.status}`);
      }

      if (Object.keys(changedSettings).length > 0) {
        await updateDeviceSettings(id, changedSettings);
      }

      setEditing(false);
      await loadDevice();
    } catch (e) {
      setSaveError(e instanceof Error ? e.message : 'Failed to save');
    } finally {
      setSaving(false);
    }
  }

  // Sends a command and reloads. A rejected command (wrong shape, out of range, ...) is not thrown
  // further: its reason is kept for display, and the reload puts every control back on the
  // device's actual state. Resolves to whether the command was accepted.
  async function cmd(capability: string, value: unknown): Promise<boolean> {
    if (!id) return false;
    let accepted = true;
    try {
      await sendCommand(id, { capabilityKey: capability, value });
      setCmdError(prev => (prev?.key === capability ? null : prev));
    } catch (e) {
      accepted = false;
      setCmdError({ key: capability, message: errorMessage(e) });
    }
    await loadDevice();
    return accepted;
  }

  if (loading) {
    return <div className="main-inner"><div style={{ color: 'var(--text-muted)', padding: 24, fontFamily: 'var(--font-body)' }}>Loading device…</div></div>;
  }

  if (error || !device) {
    return (
      <div className="main-inner">
      <div className="page-content">
        <button style={backBtnStyle} onClick={() => navigate(-1)}>← Back</button>
        <div style={{ color: 'var(--accent-red)' }}>{error ?? 'Device not found'}</div>
      </div>
      </div>
    );
  }

  const state = device.state ?? {};
  // Effective health (joined with the owning integration server-side); legacy fallback.
  const isOffline = (device.health ?? (device.online === false ? 'unreachable' : 'online')) === 'unreachable';
  const lastUpdatedAgo = relativeTimeAgo(device.lastUpdated);
  const renderCard = (cap: CapabilityDescriptor) =>
    withCommandError(renderCapabilityCard(cap, state, cmd, device, updateSent, setUpdateSent), cap.key, cmdError);
  // For the integration-wide cards: the rejection of any command the card itself sent.
  const cardError = (sentByCard: (key: string) => boolean) =>
    cmdError && sentByCard(cmdError.key) ? <CommandErrorLine message={cmdError.message} /> : null;
  return (
    <div className="main-inner">
    <div className="page-content">
      <button
        style={backBtnStyle}
        onMouseEnter={(e) => (e.currentTarget.style.color = 'var(--accent-primary)')}
        onMouseLeave={(e) => (e.currentTarget.style.color = 'var(--text-muted)')}
        onClick={() => navigate(-1)}
      >
        ← All Devices
      </button>

      {/* Header — view or edit mode */}
      {!editing ? (
        <div style={{ marginBottom: isOffline ? 12 : 28 }}>
          <div style={{ display: 'flex', alignItems: 'center', gap: 14, flexWrap: 'wrap' }}>
            <CapabilityIcon capability={primaryCapabilityIcon(device.capabilities)} size={28} />
            <div style={{
              fontFamily: 'var(--font-heading)', fontSize: 26, fontWeight: 700,
              color: 'var(--text-primary)', letterSpacing: '-0.02em',
            }}>
              {device.name}
            </div>
            <button
              onClick={enterEditMode}
              style={{
                padding: '5px 14px', fontSize: 12, fontWeight: 600, fontFamily: 'var(--font-body)',
                background: 'var(--bg-hover)', border: '1px solid var(--border-default)',
                borderRadius: 'var(--radius-sm)', color: 'var(--text-secondary)',
                cursor: 'pointer', transition: 'all 0.15s', letterSpacing: '0.02em',
              }}
              onMouseEnter={e => {
                e.currentTarget.style.borderColor = 'var(--accent-primary)';
                e.currentTarget.style.color = 'var(--accent-primary)';
              }}
              onMouseLeave={e => {
                e.currentTarget.style.borderColor = 'var(--border-default)';
                e.currentTarget.style.color = 'var(--text-secondary)';
              }}
            >
              Edit
            </button>
          </div>
          <div style={{ fontSize: 13, color: 'var(--text-muted)', marginTop: 6 }}>
            {deviceTypeLabel(device.deviceClass)} · {device.communicationType}
            {device.capabilities.length > 0 && ' · '}
            {device.capabilities.map(c => c.label).join(' · ')}
          </div>
        </div>
      ) : (
        <div style={{
          background: 'var(--bg-elevated)', border: '1px solid var(--border-default)',
          borderRadius: 'var(--radius-md)', padding: '20px 22px', marginBottom: 28,
          boxShadow: 'var(--shadow-card)',
        }}>
          <div style={{
            fontSize: 10, fontWeight: 600, textTransform: 'uppercase' as const,
            letterSpacing: '0.08em', color: 'var(--accent-primary)', marginBottom: 18,
          }}>
            Edit Device
          </div>

          <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
            {/* Name */}
            <div style={{ display: 'flex', flexDirection: 'column', gap: 5 }}>
              <label style={fieldLabelStyle}>Name</label>
              <input
                type="text"
                value={editName}
                onChange={e => setEditName(e.target.value)}
                style={fieldInputStyle}
                onFocus={handleFocus}
                onBlur={handleBlur}
                autoFocus
              />
            </div>

            {/* Room */}
            <div style={{ display: 'flex', flexDirection: 'column', gap: 5 }}>
              <label style={fieldLabelStyle}>Room</label>
              <select
                value={editRoomId}
                onChange={e => setEditRoomId(e.target.value)}
                style={{ ...fieldInputStyle, appearance: 'none' as const }}
                onFocus={handleFocus}
                onBlur={handleBlur}
              >
                <option value="">— No room —</option>
                {rooms.map(r => <option key={r.id} value={r.id}>{r.name}</option>)}
              </select>
            </div>

            {/* Per-device settings declared by the device's integration (e.g. its address) */}
            {deviceSettingFields.length > 0 && (
              <ManifestForm fields={deviceSettingFields} values={editSettings} onChange={setEditSettings} disabled={saving} />
            )}

            {saveError && (
              <div style={{ fontSize: 13, color: 'var(--accent-red)' }}>{saveError}</div>
            )}

            {/* Actions */}
            <div style={{ display: 'flex', gap: 10, marginTop: 4 }}>
              <button
                className="btn-primary"
                disabled={saving || !editName.trim()}
                style={{ opacity: saving || !editName.trim() ? 0.5 : 1 }}
                onClick={saveEdit}
              >
                {saving ? 'Saving…' : 'Save'}
              </button>
              <button className="btn-secondary" onClick={cancelEdit}>Cancel</button>
              <button
                style={{
                  marginLeft: 'auto', padding: '8px 16px', borderRadius: 'var(--radius-sm)',
                  fontSize: 13, fontWeight: 600, cursor: 'pointer',
                  background: 'transparent', border: '1px solid var(--accent-red)',
                  color: 'var(--accent-red)', fontFamily: 'var(--font-body)',
                }}
                onClick={async () => {
                  if (!id || !confirm('Delete this device? It will need to be re-discovered and configured.')) return;
                  await deleteDevice(id);
                  navigate('/');
                }}
              >
                Delete
              </button>
            </div>
          </div>
        </div>
      )}

      {/* Offline banner */}
      {isOffline && (
        <div style={{
          background: 'color-mix(in srgb, var(--accent-red) 12%, transparent)',
          border: '1px solid color-mix(in srgb, var(--accent-red) 35%, transparent)',
          borderRadius: 'var(--radius-sm)', padding: '10px 14px', marginBottom: 28,
          display: 'flex', alignItems: 'baseline', gap: 10, flexWrap: 'wrap',
        }}>
          <span style={{
            fontSize: 10, fontWeight: 600, letterSpacing: '0.05em', textTransform: 'uppercase',
            color: 'var(--accent-red)', background: 'var(--accent-red-dim)',
            padding: '2px 8px', borderRadius: 'var(--radius-sm)', alignSelf: 'center',
          }}>
            Unreachable
          </span>
          <span style={{ fontSize: 13, color: 'var(--accent-red)', fontWeight: 500 }}>
            {device.healthReason ?? 'Device is not responding'}
          </span>
          {lastUpdatedAgo && (
            <span style={{ fontSize: 12, color: 'var(--text-muted)' }}>
              last updated {lastUpdatedAgo} — values below are stale
            </span>
          )}
        </div>
      )}

      {/* Capability cards — dimmed while unreachable so stale values never look live */}
      {device.capabilities.length > 0 && (
        <div style={{
          display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(min(220px, 100%), 1fr))',
          gap: 14, marginBottom: 28,
          opacity: isOffline ? 0.5 : 1,
          filter: isOffline ? 'saturate(0.55)' : 'none',
          transition: 'opacity 0.3s, filter 0.3s',
        }}>
          {device.communicationType === 'spotify' ? (
            <div style={{ gridColumn: '1 / -1' }}>
              <SpotifyPlayerCard device={device} state={state} cmd={cmd} />
              {cardError(() => true)}
            </div>
          ) : device.communicationType === 'samsung' ? (
            // The TV's ~25 capabilities are all consumed by the card (a remote, not 25 tiles).
            <div style={{ gridColumn: '1 / -1' }}>
              <SamsungTvCard device={device} state={state} cmd={cmd} />
              {cardError(() => true)}
            </div>
          ) : device.communicationType === 'bambu' ? (
            <div style={{ gridColumn: '1 / -1' }}>
              <BambuPrinterCard device={device} state={state} cmd={cmd} />
              {cardError(() => true)}
            </div>
          ) : device.capabilities.some(c => c.key === 'vacuum.state') ? (
            <>
              <div style={{ gridColumn: '1 / -1' }}>
                <VacuumCard device={device} state={state} cmd={cmd} />
                {cardError(key => key.startsWith('vacuum.'))}
              </div>
              {device.capabilities
                .filter(c => !c.key.startsWith('vacuum.'))
                .map(renderCard)}
            </>
          ) : device.capabilities.some(c => c.key === 'target_temp') ? (
            <>
              <div style={{ gridColumn: '1 / -1' }}>
                <ClimateCard device={device} state={state} cmd={cmd} />
                {cardError(key => CLIMATE_KEYS.has(key))}
              </div>
              {device.capabilities
                .filter(c => !CLIMATE_KEYS.has(c.key))
                .map(renderCard)}
            </>
          ) : (
            device.capabilities.map(renderCard)
          )}
        </div>
      )}

      {/* Expert Mode: raw state, extras, settings */}
      {expert && (
        <div style={{
          background: 'var(--bg-elevated)', border: '1px solid var(--border-subtle)',
          borderRadius: 'var(--radius-md)', padding: '16px 18px', marginTop: 14,
          boxShadow: 'var(--shadow-card)', fontFamily: 'monospace',
        }}>
          <div style={{
            fontSize: 10, fontWeight: 600, textTransform: 'uppercase' as const,
            letterSpacing: '0.08em', color: 'var(--accent-primary)', marginBottom: 14,
          }}>
            Expert View
          </div>

          <div style={{ marginBottom: 16 }}>
            <div style={{ fontSize: 11, fontWeight: 600, color: 'var(--text-muted)', marginBottom: 6, textTransform: 'uppercase' as const, letterSpacing: '0.06em', fontFamily: 'var(--font-body)' }}>
              Capabilities
            </div>
            <div style={{ fontSize: 12, color: 'var(--text-secondary)' }}>
              {device.capabilities.map(c => c.label).join(', ')}
            </div>
          </div>

          <div style={{ marginBottom: 16 }}>
            <div style={{ fontSize: 11, fontWeight: 600, color: 'var(--text-muted)', marginBottom: 6, textTransform: 'uppercase' as const, letterSpacing: '0.06em', fontFamily: 'var(--font-body)' }}>
              Full State
            </div>
            <pre style={{ fontSize: 11, color: 'var(--text-secondary)', overflow: 'auto', margin: 0 }}>
              {JSON.stringify(state, null, 2)}
            </pre>
          </div>

          {device.settings && Object.keys(device.settings).length > 0 && (
            <div>
              <div style={{ fontSize: 11, fontWeight: 600, color: 'var(--text-muted)', marginBottom: 6, textTransform: 'uppercase' as const, letterSpacing: '0.06em', fontFamily: 'var(--font-body)' }}>
                Settings / Metadata
              </div>
              <pre style={{ fontSize: 11, color: 'var(--text-secondary)', overflow: 'auto', margin: 0 }}>
                {JSON.stringify(device.settings, null, 2)}
              </pre>
            </div>
          )}
        </div>
      )}

      {/* History section (expert mode only) */}
      {expert && (
        <div style={{
          background: 'var(--bg-elevated)', border: '1px solid var(--border-subtle)',
          borderRadius: 'var(--radius-md)', padding: '16px 18px', marginTop: 14,
          boxShadow: 'var(--shadow-card)',
        }}>
          <div style={{
            fontSize: 10, fontWeight: 600, textTransform: 'uppercase' as const,
            letterSpacing: '0.08em', color: 'var(--accent-primary)', marginBottom: 14,
            fontFamily: 'var(--font-body)',
          }}>
            History
          </div>

          {/* Tabs */}
          <div style={{ display: 'flex', gap: 4, marginBottom: 14 }}>
            {(['state', 'commands'] as const).map(tab => (
              <button
                key={tab}
                onClick={() => setHistoryTab(tab)}
                style={{
                  padding: '5px 14px', fontSize: 12, fontWeight: 600,
                  fontFamily: 'var(--font-body)', cursor: 'pointer',
                  borderRadius: 'var(--radius-sm)', transition: 'all 0.15s',
                  background: historyTab === tab ? 'var(--accent-primary-dim)' : 'var(--bg-hover)',
                  border: `1px solid ${historyTab === tab ? 'var(--accent-primary)' : 'var(--border-default)'}`,
                  color: historyTab === tab ? 'var(--accent-primary)' : 'var(--text-secondary)',
                  textTransform: 'capitalize' as const,
                }}
              >
                {tab}
              </button>
            ))}
          </div>

          {/* Table */}
          <div style={{ overflowX: 'auto' }}>
            <table style={{
              width: '100%', borderCollapse: 'collapse',
              fontFamily: 'monospace', fontSize: 12,
            }}>
              <thead>
                <tr style={{ borderBottom: '1px solid var(--border-subtle)' }}>
                  <th style={historyThStyle}>Timestamp</th>
                  <th style={historyThStyle}>Capability</th>
                  <th style={historyThStyle}>Value</th>
                  {historyTab === 'commands' && <th style={historyThStyle}>Source</th>}
                </tr>
              </thead>
              <tbody>
                {historyTab === 'state'
                  ? stateHistory.map((e, i) => (
                    <tr key={i} style={{ borderBottom: '1px solid var(--border-subtle)' }}>
                      <td style={historyTdStyle}>{formatTimeAgo(e.timestamp)}</td>
                      <td style={{ ...historyTdStyle, color: 'var(--accent-primary)' }}>{e.capability}</td>
                      <td style={historyTdStyle}>{formatHistoryValue(e.value)}</td>
                    </tr>
                  ))
                  : commandHistory.map((e, i) => (
                    <tr key={i} style={{ borderBottom: '1px solid var(--border-subtle)' }}>
                      <td style={historyTdStyle}>{formatTimeAgo(e.timestamp)}</td>
                      <td style={{ ...historyTdStyle, color: 'var(--accent-primary)' }}>{e.capability}</td>
                      <td style={historyTdStyle}>{formatHistoryValue(e.value)}</td>
                      <td style={{ ...historyTdStyle, color: 'var(--text-muted)' }}>{e.source ?? '—'}</td>
                    </tr>
                  ))
                }
                {(historyTab === 'state' ? stateHistory : commandHistory).length === 0 && !historyLoading && (
                  <tr>
                    <td colSpan={historyTab === 'commands' ? 4 : 3} style={{ ...historyTdStyle, color: 'var(--text-muted)', textAlign: 'center', padding: '16px 0' }}>
                      No history yet
                    </td>
                  </tr>
                )}
              </tbody>
            </table>
          </div>

          {/* Load More */}
          <div style={{ marginTop: 12, display: 'flex', alignItems: 'center', gap: 12 }}>
            <button
              className="btn-secondary"
              disabled={historyLoading}
              onClick={() => loadHistory(historySkip)}
              style={{ fontSize: 12, padding: '6px 14px', opacity: historyLoading ? 0.5 : 1 }}
            >
              {historyLoading ? 'Loading…' : 'Load More'}
            </button>
          </div>
        </div>
      )}
    </div>
    </div>
  );
}

// --- History helpers ---

function formatTimeAgo(ts: string): string {
  const diff = Date.now() - new Date(ts).getTime();
  if (diff < 60000) return `${Math.floor(diff / 1000)}s ago`;
  if (diff < 3600000) return `${Math.floor(diff / 60000)}m ago`;
  if (diff < 86400000) return `${Math.floor(diff / 3600000)}h ago`;
  return new Date(ts).toLocaleString();
}

function formatHistoryValue(v: unknown): string {
  if (v === null || v === undefined) return '—';
  if (typeof v === 'object') return JSON.stringify(v);
  return String(v);
}

const historyThStyle: React.CSSProperties = {
  padding: '6px 10px', textAlign: 'left' as const, fontSize: 10,
  fontWeight: 600, textTransform: 'uppercase' as const, letterSpacing: '0.06em',
  color: 'var(--text-muted)', fontFamily: 'var(--font-body)',
};

const historyTdStyle: React.CSSProperties = {
  padding: '6px 10px', color: 'var(--text-secondary)', verticalAlign: 'middle',
};

// --- Shared styles ---

const backBtnStyle: React.CSSProperties = {
  display: 'inline-flex', alignItems: 'center', gap: 6,
  color: 'var(--text-muted)', fontSize: 13, cursor: 'pointer',
  marginBottom: 22, fontFamily: 'var(--font-body)', transition: 'color 0.15s',
};

const fieldLabelStyle: React.CSSProperties = {
  fontSize: 11, fontWeight: 600, color: 'var(--text-muted)',
  textTransform: 'uppercase', letterSpacing: '0.06em',
};

const fieldInputStyle: React.CSSProperties = {
  background: 'var(--bg-surface)', border: '1px solid var(--border-default)',
  borderRadius: 'var(--radius-sm)', padding: '9px 13px',
  color: 'var(--text-primary)', fontFamily: 'var(--font-body)',
  fontSize: 14, outline: 'none', transition: 'border-color 0.15s, box-shadow 0.15s',
  width: '100%',
};

function handleFocus(e: React.FocusEvent<HTMLInputElement | HTMLSelectElement>) {
  e.currentTarget.style.borderColor = 'var(--accent-primary)';
  e.currentTarget.style.boxShadow = '0 0 0 3px color-mix(in srgb, var(--accent-primary) 20%, transparent)';
}

function handleBlur(e: React.FocusEvent<HTMLInputElement | HTMLSelectElement>) {
  e.currentTarget.style.borderColor = 'var(--border-default)';
  e.currentTarget.style.boxShadow = 'none';
}

// --- Camera snapshot component ---

function CameraSnapshot({ deviceId }: { deviceId: string }) {
  const [refreshKey, setRefreshKey] = useState(0);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(false);

  const src = `/api/devices/${deviceId}/snapshot?t=${refreshKey}`;

  return (
    <div>
      <div style={{
        position: 'relative',
        background: 'var(--bg-hover)',
        borderRadius: 'var(--radius-sm)',
        overflow: 'hidden',
        minHeight: 180,
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'center',
      }}>
        {loading && !error && (
          <span style={{ position: 'absolute', color: 'var(--text-muted)', fontSize: 13 }}>Loading snapshot...</span>
        )}
        {error && (
          <span style={{ color: 'var(--accent-red)', fontSize: 13 }}>Failed to load snapshot</span>
        )}
        <img
          key={refreshKey}
          src={src}
          alt="Camera snapshot"
          onLoad={() => { setLoading(false); setError(false); }}
          onError={() => { setLoading(false); setError(true); }}
          style={{
            width: '100%',
            display: error ? 'none' : 'block',
            borderRadius: 'var(--radius-sm)',
          }}
        />
      </div>
      <button
        className="btn-secondary"
        onClick={() => { setLoading(true); setError(false); setRefreshKey(k => k + 1); }}
        style={{ marginTop: 10, fontSize: 12, padding: '6px 14px' }}
      >
        Refresh Snapshot
      </button>
    </div>
  );
}

// --- Capability card renderer (extracted to keep component readable) ---

function capAccentColor(cap: string): string {
  switch (cap) {
    case 'switch': case 'dimmer': case 'light': return 'var(--accent-primary)';
    case 'cover': return 'var(--accent-teal)';
    case 'temperature': return 'var(--accent-red)';
    case 'motion': return 'var(--accent-green)';
    case 'power': return 'var(--accent-blue)';
    case 'energy': return 'var(--accent-green)';
    case 'humidity': return 'var(--accent-blue)';
    case 'camera': return 'var(--accent-blue)';
    case 'update': return 'var(--accent-primary)';
    case 'solarProduction': return 'var(--accent-yellow, #f59e0b)';
    case 'gridPower': return 'var(--accent-blue)';
    case 'consumption': return 'var(--accent-red)';
    case 'batteryCharge': return 'var(--accent-green)';
    default: return 'var(--accent-primary)';
  }
}

const capCardStyle: React.CSSProperties = {
  background: 'var(--bg-elevated)', border: '1px solid var(--border-subtle)',
  borderRadius: 'var(--radius-md)', padding: '16px 18px',
  position: 'relative', overflow: 'hidden',
  boxShadow: 'var(--shadow-card)', transition: 'border-color 0.2s, box-shadow 0.2s',
};

const capLabelStyle: React.CSSProperties = {
  fontSize: 10, fontWeight: 600, textTransform: 'uppercase',
  letterSpacing: '0.08em', color: 'var(--text-muted)', marginBottom: 10,
  display: 'flex', alignItems: 'center', gap: 6,
};

function capValueStyle(color: string = 'var(--text-primary)'): React.CSSProperties {
  return { fontFamily: 'var(--font-heading)', fontSize: 22, fontWeight: 600, color, marginBottom: 2 };
}

function Indicator({ color }: { color: string }) {
  return <div style={{ position: 'absolute', top: 0, left: 0, width: '100%', height: 2, background: color, opacity: 0.7 }} />;
}

const coverBtnStyle: React.CSSProperties = {
  flex: 1, padding: '10px 0', borderRadius: 'var(--radius-sm)',
  border: '1px solid var(--border-default)', background: 'var(--bg-hover)',
  color: 'var(--text-primary)', fontFamily: 'var(--font-body)',
  fontSize: 14, fontWeight: 600, cursor: 'pointer', transition: 'all 0.15s',
};

function formatWithUnit(val: unknown, unit: UnitType): string {
  if (typeof val === 'number') {
    switch (unit) {
      case 'Watts': return `${Math.round(val)} W`;
      case 'Kilowatts': return `${val.toFixed(2)} kW`;
      case 'WattHours': return `${Math.round(val)} Wh`;
      case 'KilowattHours': return `${val.toFixed(2)} kWh`;
      case 'Celsius': return `${val.toFixed(1)} °C`;
      case 'Fahrenheit': return `${val.toFixed(1)} °F`;
      case 'Percent': return `${Math.round(val)}%`;
      case 'Lux': return `${Math.round(val)} lx`;
      case 'Hectopascals': return `${Math.round(val)} hPa`;
      case 'KilometersPerHour': return `${val.toFixed(1)} km/h`;
      case 'Millimeters': return `${val.toFixed(1)} mm`;
      case 'Degrees': return `${Math.round(val)}°`;
      case 'UvIndex': return `${Math.round(val)}`;
      case 'WattsPerSquareMeter': return `${Math.round(val)} W/m²`;
      case 'Minutes': return `${Math.round(val)} min`;
      case 'Number': return `${Math.round(val * 100) / 100}`;
      default: return String(val);
    }
  }
  if (typeof val === 'boolean') {
    switch (unit) {
      case 'OnOff': return val ? 'On' : 'Off';
      case 'OpenClosed': return val ? 'Open' : 'Closed';
      case 'Detected': return val ? 'Detected' : 'Clear';
      case 'YesNo': return val ? 'Yes' : 'No';
      default: return val ? 'On' : 'Off';
    }
  }
  return String(val);
}

// Capabilities with a bespoke rich card below; everything else commandable uses the generic control.
// light_color / light_white / light_color_temp are Loxone RGBW/tunable-white siblings of the
// composite `light` capability — they render folded into the light card, not as separate cards.
const RICH_CONTROL_KEYS = new Set(['switch', 'dimmer', 'light', 'light_color', 'light_white', 'light_color_temp', 'cover', 'update']);

// --- Rejected commands ---

interface CommandError {
  key: string;
  message: string;
}

// The platform's reason for rejecting a command, shown with the control that sent it.
function CommandErrorLine({ message }: { message: string }) {
  return (
    <div role="alert" style={{ marginTop: 10, fontSize: 12, lineHeight: 1.4, color: 'var(--accent-red)' }}>
      {message}
    </div>
  );
}

// The card a capability's rejection belongs to: the Loxone light siblings live in the light card.
function errorCardKey(key: string): string {
  return key === 'light_color' || key === 'light_white' || key === 'light_color_temp' ? 'light' : key;
}

// Appends the rejection reason inside the capability's own card.
function withCommandError(card: React.ReactNode, capKey: string, error: CommandError | null): React.ReactNode {
  if (!error || errorCardKey(error.key) !== capKey) return card;
  if (!React.isValidElement<{ children?: React.ReactNode }>(card)) return card;
  return React.cloneElement(card, undefined,
    ...React.Children.toArray(card.props.children),
    <CommandErrorLine key="command-error" message={error.message} />);
}

// --- Generic controls, chosen from the capability's declared shape ---

const compactSelectStyle: React.CSSProperties = {
  width: '100%', padding: '8px 10px',
  background: 'var(--bg-hover)', color: 'var(--text-primary)',
  border: '1px solid var(--border-default)', borderRadius: 'var(--radius-sm)',
  fontFamily: 'var(--font-body)', fontSize: 14, cursor: 'pointer',
};

const fieldRowLabelStyle: React.CSSProperties = { fontSize: 12, color: 'var(--text-muted)' };

// A text value: type it, then send it.
function TextCommand({ label, placeholder, onSend }: { label: string; placeholder?: string; onSend: (text: string) => void }) {
  const [draft, setDraft] = useState('');
  const ready = draft.trim().length > 0;
  return (
    <form
      style={{ display: 'flex', gap: 8, marginTop: 10 }}
      onSubmit={e => {
        e.preventDefault();
        if (!ready) return;
        onSend(draft);
        setDraft('');
      }}
    >
      <input
        type="text"
        value={draft}
        aria-label={label}
        placeholder={placeholder ?? 'New value'}
        onChange={e => setDraft(e.target.value)}
        onFocus={handleFocus}
        onBlur={handleBlur}
        style={{ ...fieldInputStyle, padding: '8px 10px', minWidth: 0 }}
      />
      <button
        type="submit"
        className="btn-secondary"
        disabled={!ready}
        style={{ flexShrink: 0, fontSize: 13, padding: '8px 14px', opacity: ready ? 1 : 0.5 }}
      >
        Send
      </button>
    </form>
  );
}

function formatFieldValue(field: CapabilityField, value: unknown): string {
  if (value == null) return '—';
  if (field.options && typeof value === 'number') {
    const option = field.options.find(o => o.value === value);
    if (option) return option.label;
  }
  return formatWithUnit(value, field.unit);
}

// The control for one commandable field of a composite; sends an object with only that field.
function FieldControl({ field, value, accent, onChange }: {
  field: CapabilityField; value: unknown; accent: string; onChange: (value: unknown) => void;
}) {
  switch (field.kind) {
    case 'Boolean':
      return <ToggleSwitch checked={value === true} onChange={onChange} />;
    case 'Numeric': {
      if (field.options && field.options.length > 0) {
        const options = field.options;
        return (
          <select
            aria-label={field.label}
            style={compactSelectStyle}
            value={typeof value === 'number' ? String(value) : ''}
            onChange={e => {
              const picked = options.find(o => String(o.value) === e.target.value);
              if (picked) onChange(picked.value);
            }}
          >
            {typeof value !== 'number' && <option value="" disabled>—</option>}
            {options.map(o => <option key={o.value} value={String(o.value)}>{o.label}</option>)}
          </select>
        );
      }
      const min = field.min ?? 0;
      return (
        <SliderControl value={typeof value === 'number' ? value : min} min={min} max={field.max ?? 100}
          step={field.step ?? undefined} accentColor={accent} onCommit={onChange} />
      );
    }
    case 'Enum': {
      const values = field.values ?? [];
      if (values.length === 0) return <TextCommand label={field.label} onSend={onChange} />;
      return (
        <select
          aria-label={field.label}
          style={compactSelectStyle}
          value={typeof value === 'string' && values.includes(value) ? value : ''}
          onChange={e => onChange(e.target.value)}
        >
          {!(typeof value === 'string' && values.includes(value)) && <option value="" disabled>—</option>}
          {values.map(v => <option key={v} value={v}>{v}</option>)}
        </select>
      );
    }
    default:
      return <TextCommand label={field.label} onSend={onChange} />;
  }
}

// A composite capability without a bespoke card: every declared field with its label and value,
// and a control for each field the capability lets you command.
function CompositeFields({ cap, value, accent, onCommand }: {
  cap: CapabilityDescriptor; value: unknown; accent: string; onCommand?: (fields: Record<string, unknown>) => void;
}) {
  const current = (value && typeof value === 'object' ? value : {}) as Record<string, unknown>;
  // An undeclared field list still shows what the device reports rather than "[object Object]".
  const fields: CapabilityField[] = cap.fields && cap.fields.length > 0
    ? cap.fields
    : Object.keys(current).map(key => ({ key, label: key, kind: 'String', unit: 'Text', commandable: false }));

  if (fields.length === 0) return <div style={capValueStyle('var(--text-muted)')}>—</div>;

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
      {fields.map(field => {
        const commandable = !!onCommand && cap.commandable && field.commandable;
        return (
          <div key={field.key}>
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'baseline', gap: 12 }}>
              <span style={fieldRowLabelStyle}>{field.label}</span>
              <span style={{ fontSize: 14, fontWeight: 500, color: 'var(--text-primary)', textAlign: 'right', overflowWrap: 'anywhere' }}>
                {formatFieldValue(field, current[field.key])}
              </span>
            </div>
            {commandable && (
              <div style={{ marginTop: 6 }}>
                <FieldControl field={field} value={current[field.key]} accent={accent}
                  onChange={v => onCommand({ [field.key]: v })} />
              </div>
            )}
          </div>
        );
      })}
    </div>
  );
}

// Loxone room-controller (climate) capabilities rendered together inside ClimateCard — folded
// out of the generic per-capability grid the same way vacuum.* is folded out of VacuumCard.
const CLIMATE_KEYS = new Set(['temperature', 'target_temp', 'climate_mode', 'valve']);

function renderCapabilityCard(
  cap: CapabilityDescriptor,
  state: Record<string, unknown>,
  cmd: (capability: string, value: unknown) => Promise<boolean>,
  device: Device,
  updateSent?: boolean,
  setUpdateSent?: (v: boolean) => void,
) {
  const accent = capAccentColor(cap.key);

  // Generic, descriptor-driven control: any commandable capability without a bespoke card
  // becomes the right input for its declared shape — a button for a trigger, a toggle for a
  // boolean, a slider or a picker for a number, a picker for an enum, an input for text.
  // This is what makes cloud devices like the Dyson fan controllable, not just readable.
  if (cap.commandable && !RICH_CONTROL_KEYS.has(cap.key)) {
    const raw = state[cap.key];
    // A trigger (e.g. a vacuum's Start / Dock / Locate) is a fire-and-forget command
    // with no persistent state, so it renders as a button — never a toggle.
    if (cap.valueKind === 'Trigger') {
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color={accent} />
          <button
            type="button"
            className="btn-secondary"
            style={{ width: '100%', marginTop: 2 }}
            onClick={() => cmd(cap.key, true)}
          >
            {cap.label}
          </button>
        </div>
      );
    }
    if (cap.valueKind === 'Boolean') {
      const isOn = Boolean(raw);
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color={accent} />
          <div style={capLabelStyle}>{cap.label}</div>
          <div style={{ display: 'flex', alignItems: 'center', gap: 12, marginTop: 6 }}>
            <ToggleSwitch checked={isOn} onChange={v => cmd(cap.key, v)} />
            <span style={{ fontSize: 14, fontWeight: 500, color: isOn ? accent : 'var(--text-muted)' }}>
              {formatWithUnit(isOn, cap.unit)}
            </span>
          </div>
        </div>
      );
    }
    if (cap.valueKind === 'Numeric') {
      // Labeled numeric choices -> dropdown (e.g. a ceiling fan's mode: Straight/Natural/Sleep/Reverse).
      if (cap.options && cap.options.length > 0) {
        const current = typeof raw === 'number' ? raw : undefined;
        return (
          <div key={cap.key} style={capCardStyle}>
            <Indicator color={accent} />
            <div style={capLabelStyle}>{cap.label}</div>
            <EnumPicker options={cap.options} value={current} accent={accent} onChange={v => cmd(cap.key, v)} />
          </div>
        );
      }

      // Ranged number -> slider.
      const num = typeof raw === 'number' ? raw : (cap.min ?? 0);
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color={accent} />
          <div style={capLabelStyle}>{cap.label}</div>
          <div style={capValueStyle(accent)}>{formatWithUnit(num, cap.unit)}</div>
          <div style={{ marginTop: 12 }}>
            <SliderControl value={num} min={cap.min ?? 0} max={cap.max ?? 100} step={cap.step ?? undefined}
              accentColor={accent} onCommit={v => cmd(cap.key, v)} />
          </div>
        </div>
      );
    }
    // Enum -> a picker over its text values, the current one selected.
    if (cap.valueKind === 'Enum' && cap.values && cap.values.length > 0) {
      const current = typeof raw === 'string' ? raw : undefined;
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color={accent} />
          <div style={capLabelStyle}>{cap.label}</div>
          <EnumPicker options={cap.values.map(v => ({ value: v, label: v }))} value={current} accent={accent}
            onChange={v => cmd(cap.key, v)} />
        </div>
      );
    }
    // Text (and an enum that lists no values) -> the current value, and an input with a send button.
    if (cap.valueKind === 'String' || cap.valueKind === 'Enum') {
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color={accent} />
          <div style={capLabelStyle}>{cap.label}</div>
          <div style={{ ...capValueStyle(raw != null && raw !== '' ? accent : 'var(--text-muted)'), overflowWrap: 'anywhere' }}>
            {raw != null && raw !== '' ? String(raw) : '—'}
          </div>
          <TextCommand label={cap.label} onSend={text => cmd(cap.key, text)} />
        </div>
      );
    }
    // Composite -> its fields, each commandable one with its own control; a command carries
    // only the field being changed.
    if (cap.valueKind === 'Composite') {
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color={accent} />
          <div style={capLabelStyle}>{cap.label}</div>
          <CompositeFields cap={cap} value={raw} accent={accent} onCommand={fields => cmd(cap.key, fields)} />
        </div>
      );
    }
  }

  switch (cap.key) {
    case 'switch': {
      const isOn = Boolean(state['switch']);
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color={accent} />
          <div style={capLabelStyle}><CapabilityIcon capability="switch" size={13} />Switch</div>
          <div style={{ display: 'flex', alignItems: 'center', gap: 12, marginTop: 6 }}>
            <ToggleSwitch checked={isOn} onChange={v => cmd('switch', v)} />
            <span style={{ fontSize: 14, fontWeight: 500, color: isOn ? 'var(--accent-primary)' : 'var(--text-muted)' }}>
              {isOn ? 'On' : 'Off'}
            </span>
          </div>
        </div>
      );
    }
    case 'dimmer': {
      const level = typeof state['dimmer'] === 'number' ? (state['dimmer'] as number) : 0;
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color={accent} />
          <div style={capLabelStyle}><CapabilityIcon capability="dimmer" size={13} />Dimmer</div>
          <div style={capValueStyle('var(--accent-primary)')}>{Math.round(level)}%</div>
          <div style={{ marginTop: 12 }}>
            <SliderControl value={level} className="slider-dimmer" accentColor="var(--accent-primary)" onCommit={v => cmd('dimmer', v)} />
          </div>
        </div>
      );
    }
    case 'light': {
      const lightState = state['light'] as Record<string, unknown> | undefined;
      const isOn = lightState?.on === true;
      // Which controls exist comes from the fields the light declares as commandable, not from
      // what happens to be in its state. Light commands are objects of the fields being changed.
      const lightField = (key: string) => cap.fields?.find(f => f.key === key && f.commandable);
      // The platform always fills a light's fields; without any, assume what every light accepts.
      const undeclared = cap.commandable && !cap.fields;
      const hasOnOff = undeclared || !!lightField('on');
      const hasBrightness = undeclared || !!lightField('brightness');
      const colorTempField = lightField('color_temp');
      const hasColorTemp = !!colorTempField;
      const hasColor = !!lightField('color_h') && !!lightField('color_s');
      const brightness = typeof lightState?.brightness === 'number' ? (lightState.brightness as number) : 0;
      const colorTempMin = colorTempField?.min ?? 153;
      const colorTempMax = colorTempField?.max ?? 500;
      const colorTemp = typeof lightState?.color_temp === 'number' ? (lightState.color_temp as number) : colorTempMin;
      const colorH = typeof lightState?.color_h === 'number' ? (lightState.color_h as number) : 0;
      const colorS = typeof lightState?.color_s === 'number' ? (lightState.color_s as number) : 0;
      const colorMode = lightState?.color_mode as string | undefined;

      // Loxone RGBW/tunable-white lights expose flat sibling capabilities alongside the
      // composite `light` {on, brightness} — distinct from Dreo's nested color/color_temp
      // fields above, which live inside the `light` state object itself.
      const colorCap = device.capabilities.find(c => c.key === 'light_color');
      const whiteCap = device.capabilities.find(c => c.key === 'light_white');
      const colorTempCap = device.capabilities.find(c => c.key === 'light_color_temp');
      const hexColor = typeof state['light_color'] === 'string' ? (state['light_color'] as string) : undefined;
      const isValidHex = !!hexColor && /^#[0-9a-fA-F]{6}$/.test(hexColor);
      const whiteLevel = typeof state['light_white'] === 'number' ? (state['light_white'] as number) : 0;
      const kelvinMin = colorTempCap?.min ?? 2700;
      const kelvinMax = colorTempCap?.max ?? 6500;
      const kelvin = typeof state['light_color_temp'] === 'number' ? (state['light_color_temp'] as number) : kelvinMin;

      const hasExtras = hasColor || hasColorTemp || !!colorCap || !!whiteCap || !!colorTempCap;

      return (
        <div key={cap.key} style={{ ...capCardStyle, gridColumn: hasExtras ? 'span 2' : undefined }}>
          <Indicator color={accent} />
          <div style={capLabelStyle}><CapabilityIcon capability="light" size={13} />Light</div>
          <div style={{ display: 'flex', alignItems: 'center', gap: 12, marginTop: 6 }}>
            {hasOnOff && <ToggleSwitch checked={isOn} onChange={v => cmd('light', { on: v })} />}
            <span style={{ fontSize: 14, fontWeight: 500, color: isOn ? 'var(--accent-primary)' : 'var(--text-muted)' }}>
              {isOn ? (hasBrightness ? `${Math.round(brightness)}%` : 'On') : 'Off'}
            </span>
          </div>
          {hasBrightness && (
            <div style={{ marginTop: 14 }}>
              <div style={{ fontSize: 10, fontWeight: 600, textTransform: 'uppercase' as const, letterSpacing: '0.06em', color: 'var(--text-muted)', marginBottom: 6 }}>Brightness</div>
              <SliderControl value={brightness} className="slider-dimmer" accentColor="var(--accent-primary)" onCommit={v => cmd('light', { brightness: v })} />
            </div>
          )}
          <div style={{ display: 'flex', gap: 20, marginTop: 16, flexWrap: 'wrap' }}>
            {hasColor && (
              <div>
                <div style={{ fontSize: 10, fontWeight: 600, textTransform: 'uppercase' as const, letterSpacing: '0.06em', color: colorMode === 'xy' || colorMode === 'hs' ? 'var(--accent-primary)' : 'var(--text-muted)', marginBottom: 8 }}>Color</div>
                <ColorWheel
                  hue={colorH}
                  saturation={colorS}
                  onCommit={(h, s) => cmd('light', { color_h: h, color_s: s })}
                />
              </div>
            )}
            {hasColorTemp && (
              <div style={{ flex: 1, minWidth: 180 }}>
                <div style={{ fontSize: 10, fontWeight: 600, textTransform: 'uppercase' as const, letterSpacing: '0.06em', color: colorMode === 'color_temp' ? 'var(--accent-primary)' : 'var(--text-muted)', marginBottom: 8 }}>Color Temperature</div>
                <ColorTempSlider
                  value={colorTemp}
                  min={colorTempMin}
                  max={colorTempMax}
                  onCommit={v => cmd('light', { color_temp: v })}
                />
              </div>
            )}
            {colorCap && (
              <div>
                <div style={{ fontSize: 10, fontWeight: 600, textTransform: 'uppercase' as const, letterSpacing: '0.06em', color: 'var(--text-muted)', marginBottom: 8 }}>Color</div>
                <input
                  type="color"
                  value={isValidHex ? hexColor : '#ffffff'}
                  onChange={e => cmd('light_color', e.target.value)}
                  style={{
                    width: 56, height: 32, padding: 0, border: '1px solid var(--border-default)',
                    borderRadius: 'var(--radius-sm)', background: 'none', cursor: 'pointer',
                  }}
                />
              </div>
            )}
            {colorTempCap && (
              <div style={{ flex: 1, minWidth: 180 }}>
                <div style={{ fontSize: 10, fontWeight: 600, textTransform: 'uppercase' as const, letterSpacing: '0.06em', color: 'var(--text-muted)', marginBottom: 8 }}>Color Temperature</div>
                <ColorTempSlider
                  value={kelvin}
                  min={kelvinMin}
                  max={kelvinMax}
                  mode="kelvin"
                  onCommit={v => cmd('light_color_temp', v)}
                />
              </div>
            )}
            {whiteCap && (
              <div style={{ flex: 1, minWidth: 180 }}>
                <div style={{ fontSize: 10, fontWeight: 600, textTransform: 'uppercase' as const, letterSpacing: '0.06em', color: 'var(--text-muted)', marginBottom: 8 }}>White · {Math.round(whiteLevel)}%</div>
                <SliderControl value={whiteLevel} min={0} max={100} className="slider-dimmer" accentColor="var(--accent-primary)" onCommit={v => cmd('light_white', v)} />
              </div>
            )}
          </div>
        </div>
      );
    }
    case 'light_color':
    case 'light_white':
    case 'light_color_temp':
      // Rendered folded into the composite `light` card above — no separate card.
      return null;
    case 'cover': {
      const pos = typeof state['cover'] === 'number' ? (state['cover'] as number) : 0;
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color={accent} />
          <div style={capLabelStyle}><CapabilityIcon capability="cover" size={13} />Cover</div>
          <div style={capValueStyle('var(--accent-teal)')}>{Math.round(pos)}%</div>
          <div style={{ display: 'flex', gap: 8, marginTop: 14 }}>
            {[['Close', 0], ['50%', 50], ['Open', 100]].map(([label, val]) => (
              <button
                key={label as string}
                style={coverBtnStyle}
                onMouseEnter={e => { e.currentTarget.style.background = 'var(--accent-teal-dim)'; e.currentTarget.style.borderColor = 'var(--accent-teal)'; }}
                onMouseLeave={e => { e.currentTarget.style.background = 'var(--bg-hover)'; e.currentTarget.style.borderColor = 'var(--border-default)'; }}
                onClick={() => cmd('cover', val)}
              >
                {label}
              </button>
            ))}
          </div>
          <div style={{ marginTop: 12 }}>
            <SliderControl value={pos} className="slider-cover" accentColor="var(--accent-teal)" onCommit={v => cmd('cover', v)} />
          </div>
        </div>
      );
    }
    case 'temperature': {
      const temp = state['temperature'];
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color={accent} />
          <div style={capLabelStyle}><CapabilityIcon capability="temperature" size={13} />Temperature</div>
          <div style={capValueStyle(temp != null ? 'var(--accent-red)' : 'var(--text-muted)')}>
            {temp != null ? `${Number(temp).toFixed(1)} °C` : '— °C'}
          </div>
        </div>
      );
    }
    case 'motion': {
      const detected = Boolean(state['motion']);
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color={accent} />
          <div style={capLabelStyle}><CapabilityIcon capability="motion" size={13} />Motion</div>
          <div style={{ marginTop: 8 }}>
            <StatusDot active={detected} label={detected ? 'Detected' : 'Clear'} />
          </div>
        </div>
      );
    }
    case 'power': {
      const power = state['power'];
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color={accent} />
          <div style={capLabelStyle}><CapabilityIcon capability="power" size={13} />Power</div>
          <div style={capValueStyle(power != null ? 'var(--accent-blue)' : 'var(--text-muted)')}>
            {power != null ? `${Number(power).toFixed(1)} W` : '— W'}
          </div>
        </div>
      );
    }
    case 'energy': {
      const energy = state['energy'];
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color={accent} />
          <div style={capLabelStyle}><CapabilityIcon capability="energy" size={13} />Energy</div>
          <div style={capValueStyle(energy != null ? 'var(--accent-green)' : 'var(--text-muted)')}>
            {energy != null ? `${Number(energy).toFixed(2)} kWh` : '— kWh'}
          </div>
        </div>
      );
    }
    case 'humidity': {
      const hum = typeof state['humidity'] === 'number' ? (state['humidity'] as number) : 0;
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color={accent} />
          <div style={capLabelStyle}><CapabilityIcon capability="humidity" size={13} />Humidity</div>
          <div style={{ ...capValueStyle('var(--accent-blue)'), marginBottom: 12 }}>{Math.round(hum)}%</div>
          <ProgressBar value={hum} color="var(--accent-blue)" />
        </div>
      );
    }
    case 'action': {
      const lastAction = state['action'] as string | undefined;
      const actionValues = device.settings?.action_values?.split(',').filter(Boolean) ?? [];
      return (
        <div key={cap.key} style={{ ...capCardStyle, gridColumn: actionValues.length > 5 ? 'span 2' : undefined }}>
          <Indicator color={accent} />
          <div style={capLabelStyle}><CapabilityIcon capability="action" size={13} />Last Action</div>
          <div style={capValueStyle(lastAction ? 'var(--accent-primary)' : 'var(--text-muted)')}>
            {lastAction ?? '—'}
          </div>
          {actionValues.length > 0 && (
            <div style={{ marginTop: 12 }}>
              <div style={{ fontSize: 10, fontWeight: 600, textTransform: 'uppercase' as const, letterSpacing: '0.06em', color: 'var(--text-muted)', marginBottom: 8 }}>
                Available Actions
              </div>
              <div style={{ display: 'flex', flexWrap: 'wrap', gap: 4 }}>
                {actionValues.map(a => (
                  <span key={a} style={{
                    display: 'inline-block', padding: '3px 8px', borderRadius: 4, fontSize: 11, fontWeight: 500,
                    backgroundColor: a === lastAction ? 'var(--accent-primary-dim)' : 'var(--bg-hover)',
                    color: a === lastAction ? 'var(--accent-primary)' : 'var(--text-secondary)',
                    border: `1px solid ${a === lastAction ? 'var(--accent-primary)' : 'var(--border-subtle)'}`,
                  }}>
                    {a}
                  </span>
                ))}
              </div>
            </div>
          )}
        </div>
      );
    }
    case 'camera': {
      const rtspUrl = state['camera'] as string | undefined;
      return (
        <div key={cap.key} style={{ ...capCardStyle, gridColumn: 'span 2' }}>
          <Indicator color="var(--accent-blue)" />
          <div style={capLabelStyle}><CapabilityIcon capability="camera" size={13} />Camera</div>
          <CameraSnapshot deviceId={device.id} />
          {rtspUrl && (
            <div style={{ marginTop: 12 }}>
              <div style={{ fontSize: 10, fontWeight: 600, textTransform: 'uppercase' as const, letterSpacing: '0.06em', color: 'var(--text-muted)', marginBottom: 6 }}>
                RTSP Stream
              </div>
              <span
                role="button"
                title="Click to copy"
                onClick={() => navigator.clipboard.writeText(rtspUrl)}
                style={{
                  fontSize: 12, fontFamily: 'monospace', color: 'var(--text-secondary)',
                  cursor: 'pointer', padding: '4px 10px', borderRadius: 6,
                  background: 'var(--bg-hover)', border: '1px solid var(--border-subtle)',
                  transition: 'border-color 0.15s, color 0.15s', display: 'inline-block',
                  wordBreak: 'break-all' as const,
                }}
                onMouseEnter={e => { e.currentTarget.style.borderColor = 'var(--accent-primary)'; e.currentTarget.style.color = 'var(--accent-primary)'; }}
                onMouseLeave={e => { e.currentTarget.style.borderColor = 'var(--border-subtle)'; e.currentTarget.style.color = 'var(--text-secondary)'; }}
              >
                {rtspUrl}
              </span>
            </div>
          )}
        </div>
      );
    }
    case 'solarProduction': {
      const watts = typeof state['solarProduction'] === 'number' ? (state['solarProduction'] as number) : null;
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color="var(--accent-yellow, #f59e0b)" />
          <div style={capLabelStyle}><CapabilityIcon capability="solarProduction" size={13} />Solar Production</div>
          <div style={capValueStyle(watts != null ? 'var(--accent-yellow, #f59e0b)' : 'var(--text-muted)')}>
            {watts != null ? `${Math.round(watts)} W` : '— W'}
          </div>
          {watts != null && watts >= 1000 && (
            <div style={{ fontSize: 12, color: 'var(--text-muted)', marginTop: 2 }}>
              {(watts / 1000).toFixed(2)} kW
            </div>
          )}
        </div>
      );
    }
    case 'gridPower': {
      const watts = typeof state['gridPower'] === 'number' ? (state['gridPower'] as number) : null;
      const exporting = watts != null && watts < 0;
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color="var(--accent-blue)" />
          <div style={capLabelStyle}><CapabilityIcon capability="gridPower" size={13} />Grid</div>
          <div style={capValueStyle(watts != null ? 'var(--accent-blue)' : 'var(--text-muted)')}>
            {watts != null ? `${Math.abs(Math.round(watts))} W` : '— W'}
          </div>
          {watts != null && (
            <div style={{ fontSize: 12, color: exporting ? 'var(--accent-green)' : 'var(--accent-red)', marginTop: 2, fontWeight: 500 }}>
              {exporting ? 'Exporting' : watts > 0 ? 'Importing' : 'Balanced'}
            </div>
          )}
        </div>
      );
    }
    case 'consumption': {
      const watts = typeof state['consumption'] === 'number' ? (state['consumption'] as number) : null;
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color="var(--accent-red)" />
          <div style={capLabelStyle}><CapabilityIcon capability="consumption" size={13} />Consumption</div>
          <div style={capValueStyle(watts != null ? 'var(--accent-red)' : 'var(--text-muted)')}>
            {watts != null ? `${Math.round(watts)} W` : '— W'}
          </div>
          {watts != null && watts >= 1000 && (
            <div style={{ fontSize: 12, color: 'var(--text-muted)', marginTop: 2 }}>
              {(watts / 1000).toFixed(2)} kW
            </div>
          )}
        </div>
      );
    }
    case 'batteryCharge': {
      const raw = state[cap.key];
      const level = typeof raw === 'number' ? raw : null;
      const batteryWatts = typeof state['batteryPower'] === 'number'
        ? (state['batteryPower'] as number) : null;
      const charging = batteryWatts != null && batteryWatts > 0;
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color="var(--accent-green)" />
          <div style={capLabelStyle}><CapabilityIcon capability="battery" size={13} />Battery</div>
          <div style={capValueStyle(level != null ? 'var(--accent-green)' : 'var(--text-muted)')}>
            {level != null ? `${Math.round(level)}%` : '—'}
          </div>
          {level != null && (
            <div style={{ marginTop: 10 }}>
              <ProgressBar value={level} color="var(--accent-green)" />
            </div>
          )}
          {batteryWatts != null && (
            <div style={{ fontSize: 12, color: charging ? 'var(--accent-green)' : 'var(--accent-red)', marginTop: 6, fontWeight: 500 }}>
              {charging ? 'Charging' : 'Discharging'} {Math.abs(Math.round(batteryWatts))} W
            </div>
          )}
        </div>
      );
    }
    case 'presence': {
      const present = state['presence'] === true;
      const ip = device.settings?.ip;
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color="var(--accent-green)" />
          <div style={capLabelStyle}><CapabilityIcon capability="presence" size={13} />Presence</div>
          <div style={capValueStyle(present ? 'var(--accent-green)' : 'var(--text-muted)')}>
            {present ? 'Home' : 'Away'}
          </div>
          {ip && (
            <div style={{ marginTop: 10 }}>
              <div style={{ fontSize: 10, fontWeight: 600, textTransform: 'uppercase' as const, letterSpacing: '0.06em', color: 'var(--text-muted)', marginBottom: 6 }}>
                IP Address
              </div>
              <span
                role="button"
                title="Click to copy"
                onClick={() => navigator.clipboard.writeText(ip)}
                style={{
                  fontSize: 14, fontFamily: 'monospace', color: 'var(--text-secondary)',
                  cursor: 'pointer', padding: '4px 10px', borderRadius: 6,
                  background: 'var(--bg-hover)', border: '1px solid var(--border-subtle)',
                  transition: 'border-color 0.15s, color 0.15s', display: 'inline-block',
                }}
                onMouseEnter={e => { e.currentTarget.style.borderColor = 'var(--accent-primary)'; e.currentTarget.style.color = 'var(--accent-primary)'; }}
                onMouseLeave={e => { e.currentTarget.style.borderColor = 'var(--border-subtle)'; e.currentTarget.style.color = 'var(--text-secondary)'; }}
              >
                {ip}
              </span>
            </div>
          )}
        </div>
      );
    }
    case 'update': {
      const update = state['update'] as Record<string, unknown> | undefined;
      const updateState = (update?.state as string) ?? 'idle';
      const installedVersion = update?.installed_version;
      const latestVersion = update?.latest_version;
      const progress = typeof update?.progress === 'number' ? update.progress : null;
      const isAvailable = updateState === 'available';
      const isUpdating = updateState === 'updating' || updateState === 'downloading';
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color={isAvailable ? 'var(--accent-primary)' : isUpdating ? 'var(--accent-blue)' : 'var(--border-subtle)'} />
          <div style={capLabelStyle}><CapabilityIcon capability="update" size={13} />Firmware Update</div>
          <div style={capValueStyle(isAvailable ? 'var(--accent-primary)' : isUpdating ? 'var(--accent-blue)' : 'var(--text-muted)')}>
            {isUpdating ? 'Updating…' : isAvailable ? 'Update Available' : 'Up to Date'}
          </div>
          {installedVersion != null && (
            <div style={{ fontSize: 12, color: 'var(--text-muted)', marginTop: 4 }}>
              Installed: <span style={{ color: 'var(--text-secondary)', fontFamily: 'monospace' }}>{String(installedVersion)}</span>
            </div>
          )}
          {latestVersion != null && isAvailable && (
            <div style={{ fontSize: 12, color: 'var(--text-muted)', marginTop: 2 }}>
              Latest: <span style={{ color: 'var(--accent-primary)', fontFamily: 'monospace' }}>{String(latestVersion)}</span>
            </div>
          )}
          {isUpdating && progress != null && (
            <div style={{ marginTop: 10 }}>
              <ProgressBar value={progress} color="var(--accent-blue)" />
              <div style={{ fontSize: 11, color: 'var(--text-muted)', marginTop: 4, textAlign: 'center' }}>{Math.round(progress)}%</div>
            </div>
          )}
          {isAvailable && !updateSent && (
            <button
              className="btn-primary"
              style={{ marginTop: 12, fontSize: 12, padding: '8px 16px' }}
              onClick={async () => {
                setUpdateSent?.(true);
                // `update` is a composite: installing is commanded through its `state` field.
                const accepted = await cmd('update', { state: 'update' });
                if (!accepted) setUpdateSent?.(false);
              }}
            >
              Install Update
            </button>
          )}
          {isAvailable && updateSent && (
            <div style={{ marginTop: 12, fontSize: 12, color: 'var(--accent-blue)', fontWeight: 500 }}>
              Update command sent — waiting for device…
            </div>
          )}
          {isUpdating && (
            <div style={{
              marginTop: 10, fontSize: 12, color: 'var(--accent-blue)', fontWeight: 500,
            }}>
              Do not power off the device
            </div>
          )}
        </div>
      );
    }
    default: {
      const val = state[cap.key];
      // A composite (or anything that reports an object) reads field by field, each with its
      // own label and unit, instead of a raw object.
      if (cap.valueKind === 'Composite' || (val != null && typeof val === 'object')) {
        return (
          <div key={cap.key} style={capCardStyle}>
            <Indicator color={accent} />
            <div style={capLabelStyle}>{cap.label}</div>
            <CompositeFields cap={cap} value={val} accent={accent} />
          </div>
        );
      }
      return (
        <div key={cap.key} style={capCardStyle}>
          <Indicator color={accent} />
          <div style={capLabelStyle}>{cap.label}</div>
          <div style={capValueStyle()}>{val != null ? formatWithUnit(val, cap.unit) : '—'}</div>
        </div>
      );
    }
  }
}
