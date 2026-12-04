import React, { useCallback, useEffect, useState } from 'react';
import { getApplications, getWebhookRoutes, saveApplication, invokeAction, dysonGetAccount, roborockGetAccount, dreoGetAccount, loxoneGetAccount, oauthAuthorize } from '../api/client';
import { subscribePluginHealth } from '../api/sse';
import { useCoalescedReload } from '../utils/coalesce';
import type { Application, PluginAction, PluginActionResult, PluginField, WebhookRoute } from '../types';
import { ManifestForm, initialValues, firstMissingRequired } from '../components/ManifestForm';
import { DysonOnboardingWizard } from './DysonOnboardingPage';
import { RoborockOnboardingWizard } from './RoborockOnboardingPage';
import { DreoOnboardingWizard } from './DreoOnboardingPage';
import { LoxoneOnboardingWizard, LoxoneRoomMappingSection } from './LoxoneOnboardingPage';

// ---- Status colors ----

function statusColor(status: Application['status']): string {
  switch (status) {
    case 'running': return 'var(--accent-green)';
    case 'starting': return 'var(--accent-blue)';
    case 'degraded': return 'var(--accent-primary)';
    case 'stopped': return 'var(--text-muted)';
    case 'error': return 'var(--accent-red)';
    case 'unreachable': return 'var(--accent-red)';
    case 'unconfigured': return 'var(--text-muted)';
    case 'awaiting_auth': return 'var(--accent-primary)';
    default: return 'var(--text-muted)';
  }
}

// ---- Styles ----

const pageStyle: React.CSSProperties = {
  maxWidth: 720,
};

const headingStyle: React.CSSProperties = {
  fontFamily: 'var(--font-heading)',
  fontSize: 26,
  fontWeight: 700,
  color: 'var(--text-primary)',
  letterSpacing: '-0.02em',
  marginBottom: 6,
};

const subtitleStyle: React.CSSProperties = {
  fontSize: 13,
  color: 'var(--text-muted)',
  marginBottom: 32,
};

const sectionLabelStyle: React.CSSProperties = {
  fontSize: 11,
  fontWeight: 600,
  color: 'var(--text-muted)',
  textTransform: 'uppercase',
  letterSpacing: '0.08em',
  marginBottom: 12,
  marginTop: 28,
};

const cardStyle: React.CSSProperties = {
  background: 'var(--bg-elevated)',
  border: '1px solid var(--border-default)',
  borderRadius: 'var(--radius-md)',
  padding: '22px 24px',
  boxShadow: 'var(--shadow-card)',
  marginBottom: 16,
};

const cardHeaderStyle: React.CSSProperties = {
  display: 'flex',
  alignItems: 'center',
  gap: 12,
  flexWrap: 'wrap',
};

const cardTitleStyle: React.CSSProperties = {
  fontFamily: 'var(--font-heading)',
  fontSize: 17,
  fontWeight: 700,
  color: 'var(--text-primary)',
};

const typeBadgeStyle: React.CSSProperties = {
  fontSize: 10,
  fontWeight: 600,
  textTransform: 'uppercase',
  letterSpacing: '0.06em',
  padding: '2px 8px',
  borderRadius: 'var(--radius-sm)',
  background: 'var(--accent-primary-dim)',
  color: 'var(--accent-primary)',
};

const statusDotStyle = (color: string): React.CSSProperties => ({
  width: 8,
  height: 8,
  borderRadius: '50%',
  background: color,
  flexShrink: 0,
});

const statusLabelStyle = (color: string): React.CSSProperties => ({
  fontSize: 12,
  fontWeight: 500,
  color,
});

const deviceCountStyle: React.CSSProperties = {
  fontSize: 12,
  color: 'var(--text-muted)',
};

const fieldLabelStyle: React.CSSProperties = {
  fontSize: 11,
  fontWeight: 600,
  color: 'var(--text-muted)',
  textTransform: 'uppercase',
  letterSpacing: '0.06em',
  display: 'block',
  marginBottom: 5,
};

const actionsRowStyle: React.CSSProperties = {
  display: 'flex',
  alignItems: 'center',
  gap: 10,
  marginTop: 4,
};

const dysonLinkStyle: React.CSSProperties = {
  background: 'none',
  border: 'none',
  padding: 0,
  fontSize: 12,
  fontFamily: 'var(--font-body)',
  color: 'var(--accent-primary)',
  cursor: 'pointer',
};

// ---- Helpers ----

// Shown for an integration whose manifest declares no icon.
const FALLBACK_ICON = '\u{1F4E6}';

function outcomeColor(outcome: PluginActionResult['outcome']): string {
  switch (outcome) {
    case 'ok': return 'var(--accent-green)';
    case 'pending': return 'var(--accent-blue)';
    case 'error': return 'var(--accent-red)';
  }
}

// ---- Toggle Switch ----

function ToggleSwitch({ checked, onChange }: { checked: boolean; onChange: (v: boolean) => void }) {
  return (
    <button
      type="button"
      role="switch"
      aria-checked={checked}
      onClick={() => onChange(!checked)}
      style={{
        position: 'relative',
        display: 'inline-flex',
        alignItems: 'center',
        width: 42,
        height: 24,
        borderRadius: 12,
        border: 'none',
        cursor: 'pointer',
        padding: 0,
        flexShrink: 0,
        background: checked ? 'var(--accent-primary)' : 'var(--border-default)',
        transition: 'background 0.2s',
      }}
    >
      <span style={{
        position: 'absolute',
        left: checked ? 20 : 2,
        width: 20,
        height: 20,
        borderRadius: '50%',
        background: 'white',
        transition: 'left 0.2s',
        boxShadow: '0 1px 3px rgba(0,0,0,0.3)',
      }} />
    </button>
  );
}

// ---- Webhook URL row ----

function WebhookUrlRow({ route }: { route: WebhookRoute }) {
  const [copied, setCopied] = useState(false);
  const url = `${window.location.origin}${route.path}`;
  const canCopy = typeof navigator !== 'undefined' && !!navigator.clipboard;

  async function copy() {
    try {
      await navigator.clipboard.writeText(url);
      setCopied(true);
      setTimeout(() => setCopied(false), 2000);
    } catch {
      // clipboard unavailable — the URL is still selectable below
    }
  }

  return (
    <div>
      <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
        <code
          style={{
            background: 'var(--bg-surface)',
            border: '1px solid var(--border-default)',
            borderRadius: 'var(--radius-sm)',
            padding: '6px 10px',
            fontSize: 12,
            color: 'var(--text-primary)',
            overflowX: 'auto',
            whiteSpace: 'nowrap',
            flex: 1,
            userSelect: 'all',
          }}
        >
          {url}
        </code>
        {canCopy && (
          <button
            type="button"
            onClick={copy}
            style={{
              background: 'none',
              border: '1px solid var(--border-default)',
              borderRadius: 'var(--radius-sm)',
              padding: '5px 10px',
              cursor: 'pointer',
              fontSize: 12,
              color: copied ? 'var(--accent-primary)' : 'var(--text-muted)',
              fontFamily: 'var(--font-body)',
              flexShrink: 0,
            }}
          >
            {copied ? 'copied' : 'copy'}
          </button>
        )}
      </div>
      {route.authMode === 'HeaderToken' && route.headerName && (
        <div style={{ fontSize: 11, color: 'var(--text-muted)', marginTop: 3 }}>
          requires token in header {route.headerName}
        </div>
      )}
    </div>
  );
}

// ---- ApplicationCard ----

interface ApplicationCardProps {
  app: Application;
  webhookRoutes: WebhookRoute[];
  onSaved: () => void;
}

const EMPTY_FIELDS: PluginField[] = [];

// Everything the card shows about an integration — name, icon, description, settings fields and
// action buttons — comes from the manifest the integration declares.
function ApplicationCard({ app, webhookRoutes, onSaved }: ApplicationCardProps) {
  const fields = app.manifest?.settings ?? EMPTY_FIELDS;
  const icon = app.manifest?.icon || FALLBACK_ICON;
  const description = app.manifest?.description ?? '';
  const generalActions = (app.manifest?.actions ?? []).filter(a => a.kind === 'general');

  const [enabled, setEnabled] = useState(app.enabled);
  const [settings, setSettings] = useState<Record<string, string>>(() => initialValues(fields, app.settings));
  // General actions: which one is asking for its inputs, which one is running, and the last result.
  const [openAction, setOpenAction] = useState<PluginAction | null>(null);
  const [actionValues, setActionValues] = useState<Record<string, string>>({});
  const [runningAction, setRunningAction] = useState<string | null>(null);
  const [actionResult, setActionResult] = useState<PluginActionResult | null>(null);
  const [expanded, setExpanded] = useState(false);
  const [saving, setSaving] = useState(false);
  const [saveError, setSaveError] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);
  const [showDysonWizard, setShowDysonWizard] = useState(false);
  const [dysonAccount, setDysonAccount] = useState<{ connected: boolean; email?: string; deviceCount?: number } | null>(null);
  const [showRoborockWizard, setShowRoborockWizard] = useState(false);
  const [roborockAccount, setRoborockAccount] = useState<{ connected: boolean; email?: string; deviceCount?: number } | null>(null);
  const [showDreoWizard, setShowDreoWizard] = useState(false);
  const [dreoAccount, setDreoAccount] = useState<{ connected: boolean; email?: string; deviceCount?: number } | null>(null);
  const [showLoxoneWizard, setShowLoxoneWizard] = useState(false);
  const [loxoneAccount, setLoxoneAccount] = useState<{ connected: boolean; miniservers: { serial: string; host: string }[] } | null>(null);

  // Fetch Dyson account info once (and when wizard completes)
  useEffect(() => {
    if (app.id !== 'dyson') return;
    dysonGetAccount().then(setDysonAccount).catch(() => setDysonAccount(null));
  }, [app.id, showDysonWizard]);

  // Fetch Roborock account info once (and when wizard completes)
  useEffect(() => {
    if (app.id !== 'roborock') return;
    roborockGetAccount().then(setRoborockAccount).catch(() => setRoborockAccount(null));
  }, [app.id, showRoborockWizard]);

  // Fetch Dreo account info once (and when wizard completes)
  useEffect(() => {
    if (app.id !== 'dreo') return;
    dreoGetAccount().then(setDreoAccount).catch(() => setDreoAccount(null));
  }, [app.id, showDreoWizard]);

  // Fetch Loxone Miniserver list once (and when wizard completes)
  useEffect(() => {
    if (app.id !== 'loxone') return;
    loxoneGetAccount().then(setLoxoneAccount).catch(() => setLoxoneAccount(null));
  }, [app.id, showLoxoneWizard]);

  // Sync when app data reloads
  useEffect(() => {
    setEnabled(app.enabled);
    setSettings(initialValues(fields, app.settings));
  }, [app, fields]);

  async function handleSave(overrides?: { enabled?: boolean }) {
    setSaving(true);
    setSaveError(null);
    setSaved(false);
    try {
      await saveApplication(app.id, {
        enabled: overrides?.enabled ?? enabled,
        settings,
      });
      setSaved(true);
      onSaved();
      setTimeout(() => setSaved(false), 2000);
    } catch (e) {
      setSaveError(e instanceof Error ? e.message : 'Failed to save');
    } finally {
      setSaving(false);
    }
  }

  function handleToggle(value: boolean) {
    setEnabled(value);
    handleSave({ enabled: value });
  }

  async function runAction(action: PluginAction, values: Record<string, string>) {
    setRunningAction(action.id);
    setActionResult(null);
    try {
      const result = await invokeAction(app.id, action.id, values);
      setActionResult(result);
      if (result.outcome !== 'error') setOpenAction(null);
    } catch (e) {
      setActionResult({ outcome: 'error', message: e instanceof Error ? e.message : `${action.label} failed` });
    } finally {
      setRunningAction(null);
    }
  }

  // An action without inputs runs on click; one with inputs asks for them first.
  function handleActionClick(action: PluginAction) {
    if (action.inputs.length === 0) {
      void runAction(action, {});
      return;
    }
    setActionResult(null);
    setActionValues(initialValues(action.inputs));
    setOpenAction(prev => (prev?.id === action.id ? null : action));
  }

  const sColor = statusColor(app.status);

  return (
    <div style={cardStyle}>
      {/* Header */}
      <div style={cardHeaderStyle}>
        <span style={{ fontSize: 22, lineHeight: 1 }}>{icon}</span>
        <div style={cardTitleStyle}>{app.manifest?.displayName || app.name}</div>
        <span style={typeBadgeStyle}>{app.type}</span>
        <div style={{ display: 'flex', alignItems: 'center', gap: 6, marginLeft: 'auto' }}>
          <span style={statusDotStyle(sColor)} />
          <span style={statusLabelStyle(sColor)}>{app.status}</span>
        </div>
        <span style={deviceCountStyle}>
          {app.deviceCount} device{app.deviceCount !== 1 ? 's' : ''}
        </span>
        <ToggleSwitch checked={enabled} onChange={handleToggle} />
      </div>

      {/* Description */}
      {description && (
        <div style={{ fontSize: 13, color: 'var(--text-muted)', marginTop: 8 }}>{description}</div>
      )}

      {/* Account wizards (Dyson, Roborock, Dreo, Loxone) and the Spotify Authorize button further
          down are the only integration-specific branches left on this page. They are multi-step
          flows a manifest cannot describe yet; they move out with the `host-vendor-extraction`
          change. */}

      {/* Dyson account status */}
      {app.id === 'dyson' && dysonAccount?.connected && (
        <div style={{ display: 'flex', alignItems: 'center', gap: 6, marginTop: 6 }}>
          <span style={{ width: 6, height: 6, borderRadius: '50%', background: 'var(--accent-green)', flexShrink: 0, display: 'inline-block' }} />
          <span style={{ fontSize: 12, color: 'var(--text-muted)', fontFamily: 'var(--font-body)' }}>
            Connected as {dysonAccount.email} · {dysonAccount.deviceCount} device{dysonAccount.deviceCount !== 1 ? 's' : ''} ·{' '}
            <button type="button" style={dysonLinkStyle} onClick={() => setShowDysonWizard(true)}>
              Reconnect
            </button>
          </span>
        </div>
      )}
      {app.id === 'dyson' && dysonAccount && !dysonAccount.connected && (
        <div style={{ display: 'flex', alignItems: 'center', gap: 6, marginTop: 6 }}>
          <span style={{ fontSize: 12, color: 'var(--text-muted)', fontFamily: 'var(--font-body)' }}>
            Account not connected.{' '}
            <button type="button" style={dysonLinkStyle} onClick={() => setShowDysonWizard(true)}>
              Connect now
            </button>
          </span>
        </div>
      )}

      {/* Roborock account status */}
      {app.id === 'roborock' && roborockAccount?.connected && (
        <div style={{ display: 'flex', alignItems: 'center', gap: 6, marginTop: 6 }}>
          <span style={{ width: 6, height: 6, borderRadius: '50%', background: 'var(--accent-green)', flexShrink: 0, display: 'inline-block' }} />
          <span style={{ fontSize: 12, color: 'var(--text-muted)', fontFamily: 'var(--font-body)' }}>
            Connected as {roborockAccount.email} · {roborockAccount.deviceCount} device{roborockAccount.deviceCount !== 1 ? 's' : ''} ·{' '}
            <button type="button" style={dysonLinkStyle} onClick={() => setShowRoborockWizard(true)}>
              Reconnect
            </button>
          </span>
        </div>
      )}
      {app.id === 'roborock' && roborockAccount && !roborockAccount.connected && (
        <div style={{ display: 'flex', alignItems: 'center', gap: 6, marginTop: 6 }}>
          <span style={{ fontSize: 12, color: 'var(--text-muted)', fontFamily: 'var(--font-body)' }}>
            Account not connected.{' '}
            <button type="button" style={dysonLinkStyle} onClick={() => setShowRoborockWizard(true)}>
              Connect now
            </button>
          </span>
        </div>
      )}

      {/* Dreo account status */}
      {app.id === 'dreo' && dreoAccount?.connected && (
        <div style={{ display: 'flex', alignItems: 'center', gap: 6, marginTop: 6 }}>
          <span style={{ width: 6, height: 6, borderRadius: '50%', background: 'var(--accent-green)', flexShrink: 0, display: 'inline-block' }} />
          <span style={{ fontSize: 12, color: 'var(--text-muted)', fontFamily: 'var(--font-body)' }}>
            Connected as {dreoAccount.email} · {dreoAccount.deviceCount} device{dreoAccount.deviceCount !== 1 ? 's' : ''} ·{' '}
            <button type="button" style={dysonLinkStyle} onClick={() => setShowDreoWizard(true)}>
              Reconnect
            </button>
          </span>
        </div>
      )}
      {app.id === 'dreo' && dreoAccount && !dreoAccount.connected && (
        <div style={{ display: 'flex', alignItems: 'center', gap: 6, marginTop: 6 }}>
          <span style={{ fontSize: 12, color: 'var(--text-muted)', fontFamily: 'var(--font-body)' }}>
            Account not connected.{' '}
            <button type="button" style={dysonLinkStyle} onClick={() => setShowDreoWizard(true)}>
              Connect now
            </button>
          </span>
        </div>
      )}

      {/* Loxone Miniserver status */}
      {app.id === 'loxone' && loxoneAccount?.connected && (
        <div style={{ display: 'flex', alignItems: 'center', gap: 6, marginTop: 6 }}>
          <span style={{ width: 6, height: 6, borderRadius: '50%', background: 'var(--accent-green)', flexShrink: 0, display: 'inline-block' }} />
          <span style={{ fontSize: 12, color: 'var(--text-muted)', fontFamily: 'var(--font-body)' }}>
            {loxoneAccount.miniservers.length} Miniserver{loxoneAccount.miniservers.length !== 1 ? 's' : ''} added
            {loxoneAccount.miniservers.length > 0 && ` (${loxoneAccount.miniservers.map(m => m.host).join(', ')})`} ·{' '}
            <button type="button" style={dysonLinkStyle} onClick={() => setShowLoxoneWizard(true)}>
              Manage
            </button>
          </span>
        </div>
      )}
      {app.id === 'loxone' && loxoneAccount && !loxoneAccount.connected && (
        <div style={{ display: 'flex', alignItems: 'center', gap: 6, marginTop: 6 }}>
          <span style={{ fontSize: 12, color: 'var(--text-muted)', fontFamily: 'var(--font-body)' }}>
            No Miniserver added yet.{' '}
            <button type="button" style={dysonLinkStyle} onClick={() => setShowLoxoneWizard(true)}>
              Add one now
            </button>
          </span>
        </div>
      )}

      {/* Loxone room mapping — renders itself only once at least one Loxone room has been discovered */}
      {app.id === 'loxone' && <LoxoneRoomMappingSection />}

      {/* Error banner */}
      {app.errorMessage && (
        <div style={{
          background: 'color-mix(in srgb, var(--accent-red) 12%, transparent)',
          border: '1px solid color-mix(in srgb, var(--accent-red) 35%, transparent)',
          borderRadius: 'var(--radius-sm)',
          padding: '10px 14px',
          marginTop: 12,
          fontSize: 13,
          color: 'var(--accent-red)',
        }}>
          {app.errorMessage}
        </div>
      )}

      {/* Webhook URLs (live registrations) */}
      {webhookRoutes.length > 0 && (
        <div style={{ marginTop: 14 }}>
          <div style={{ ...fieldLabelStyle, marginBottom: 8 }}>Webhooks</div>
          <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
            {webhookRoutes.map(r => (
              <WebhookUrlRow key={r.routeKey} route={r} />
            ))}
          </div>
        </div>
      )}

      {/* Expandable settings */}
      {fields.length > 0 && (
        <>
          <button
            type="button"
            onClick={() => setExpanded(prev => !prev)}
            style={{
              display: 'flex',
              alignItems: 'center',
              gap: 6,
              marginTop: 16,
              padding: 0,
              background: 'none',
              border: 'none',
              cursor: 'pointer',
              fontSize: 13,
              fontWeight: 600,
              color: 'var(--text-muted)',
              fontFamily: 'var(--font-body)',
            }}
          >
            <span style={{
              display: 'inline-block',
              transition: 'transform 0.15s',
              transform: expanded ? 'rotate(90deg)' : 'rotate(0deg)',
              fontSize: 11,
            }}>
              {'▶'}
            </span>
            Settings
          </button>

          {expanded && (
            <div style={{ marginTop: 14 }}>
              <ManifestForm fields={fields} values={settings} onChange={setSettings} />
            </div>
          )}
        </>
      )}

      {/* Save error */}
      {saveError && (
        <div style={{ fontSize: 13, color: 'var(--accent-red)', marginTop: 12 }}>{saveError}</div>
      )}

      {/* Actions */}
      <div style={{ ...actionsRowStyle, marginTop: 16 }}>
        <button
          className="btn-primary"
          disabled={saving}
          style={{ opacity: saving ? 0.6 : 1 }}
          onClick={() => handleSave()}
        >
          {saving ? 'Saving…' : 'Save'}
        </button>
        {saved && (
          <span style={{ fontSize: 13, color: 'var(--accent-primary)', fontWeight: 500 }}>
            Saved
          </span>
        )}
        {/* Right-hand group: integration-specific launchers, then the manifest's general actions */}
        <div style={{ display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap', marginLeft: 'auto' }}>
          {app.id === 'dyson' && (
            <button
              type="button"
              className="btn-secondary"
              onClick={() => setShowDysonWizard(true)}
            >
              Connect account
            </button>
          )}
          {app.id === 'roborock' && (
            <button
              type="button"
              className="btn-secondary"
              onClick={() => setShowRoborockWizard(true)}
            >
              Connect account
            </button>
          )}
          {app.id === 'dreo' && (
            <button
              type="button"
              className="btn-secondary"
              onClick={() => setShowDreoWizard(true)}
            >
              Connect account
            </button>
          )}
          {app.id === 'loxone' && (
            <button
              type="button"
              className="btn-secondary"
              onClick={() => setShowLoxoneWizard(true)}
            >
              Add Miniserver
            </button>
          )}
          {app.id === 'spotify' && (
            <button
              type="button"
              className="btn-secondary"
              onClick={async () => {
                try {
                  const { authorizeUrl } = await oauthAuthorize('spotify');
                  window.open(authorizeUrl, '_blank', 'noopener');
                } catch (e) {
                  setSaveError(e instanceof Error ? e.message : 'Authorize failed');
                }
              }}
            >
              Authorize
            </button>
          )}
          {generalActions.map(action => (
            <button
              key={action.id}
              type="button"
              className="btn-secondary"
              disabled={runningAction !== null}
              onClick={() => handleActionClick(action)}
              style={{ opacity: runningAction !== null ? 0.6 : 1 }}
              title={action.description ?? undefined}
              aria-expanded={action.inputs.length > 0 ? openAction?.id === action.id : undefined}
            >
              {runningAction === action.id ? 'Working…' : action.label}
            </button>
          ))}
        </div>
      </div>

      {/* Inputs of a general action that asks for some before it runs */}
      {openAction && (
        <div style={{
          marginTop: 14,
          padding: '14px 16px',
          border: '1px solid var(--border-default)',
          borderRadius: 'var(--radius-sm)',
          background: 'var(--bg-surface)',
        }}>
          <div style={{ fontSize: 13, fontWeight: 600, color: 'var(--text-primary)', marginBottom: openAction.description ? 4 : 12 }}>
            {openAction.label}
          </div>
          {openAction.description && (
            <div style={{ fontSize: 12, color: 'var(--text-muted)', marginBottom: 12 }}>{openAction.description}</div>
          )}
          <ManifestForm
            fields={openAction.inputs}
            values={actionValues}
            onChange={setActionValues}
            disabled={runningAction !== null}
          />
          <div style={{ ...actionsRowStyle, marginTop: 14 }}>
            <button
              type="button"
              className="btn-primary"
              disabled={runningAction !== null || !!firstMissingRequired(openAction.inputs, actionValues)}
              style={{ opacity: runningAction !== null || firstMissingRequired(openAction.inputs, actionValues) ? 0.6 : 1 }}
              onClick={() => runAction(openAction, actionValues)}
            >
              {runningAction === openAction.id ? 'Working…' : openAction.label}
            </button>
            <button type="button" className="btn-secondary" onClick={() => setOpenAction(null)}>
              Cancel
            </button>
          </div>
        </div>
      )}

      {/* Result of the last action, styled by outcome */}
      {actionResult && (
        <div role="status" style={{ fontSize: 13, color: outcomeColor(actionResult.outcome), marginTop: 12 }}>
          {actionResult.message}
        </div>
      )}

      {/* Dyson onboarding wizard */}
      {showDysonWizard && (
        <DysonOnboardingWizard
          onClose={() => setShowDysonWizard(false)}
          onSuccess={() => {
            setShowDysonWizard(false);
            onSaved();
          }}
        />
      )}

      {/* Roborock onboarding wizard. onSuccess only refreshes the list — the wizard stays
          mounted so its success screen renders; the user closes it via Close / Go to Setup. */}
      {showRoborockWizard && (
        <RoborockOnboardingWizard
          onClose={() => setShowRoborockWizard(false)}
          onSuccess={onSaved}
        />
      )}

      {/* Dreo onboarding wizard. onSuccess only refreshes the list — the wizard stays
          mounted so its success screen renders; the user closes it via Close / Go to Setup. */}
      {showDreoWizard && (
        <DreoOnboardingWizard
          onClose={() => setShowDreoWizard(false)}
          onSuccess={onSaved}
        />
      )}

      {/* Loxone onboarding wizard. Repeatable — onSuccess refreshes the list but the
          wizard stays mounted so the user can add multiple Miniservers before closing. */}
      {showLoxoneWizard && (
        <LoxoneOnboardingWizard
          onClose={() => setShowLoxoneWizard(false)}
          onSuccess={onSaved}
        />
      )}
    </div>
  );
}

// ---- ApplicationsPage ----

export function ApplicationsPage() {
  const [apps, setApps] = useState<Application[]>([]);
  const [webhookRoutes, setWebhookRoutes] = useState<WebhookRoute[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(async () => {
    try {
      const [appsData, routesData] = await Promise.all([
        getApplications(),
        getWebhookRoutes().catch(() => [] as WebhookRoute[]),
      ]);
      setApps(appsData);
      setWebhookRoutes(routesData);
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Failed to load applications');
    } finally {
      setLoading(false);
    }
  }, []);

  const scheduleReload = useCoalescedReload(load);

  useEffect(() => {
    load();
    // Live status: a watchdog outage can emit plugin-health events every couple of seconds
    // during its first minute — coalesce bursts into a single in-flight reload.
    const unsub = subscribePluginHealth(() => scheduleReload());
    return unsub;
  }, [load, scheduleReload]);

  if (loading) {
    return (
      <div className="main-inner">
      <div className="page-content" style={{ color: 'var(--text-muted)', fontFamily: 'var(--font-body)' }}>
        Loading applications...
      </div>
      </div>
    );
  }

  const providers = apps.filter(a => a.type === 'provider');
  const consumers = apps.filter(a => a.type === 'consumer');

  return (
    <div className="main-inner">
    <div className="page-content" style={pageStyle}>
      <div style={headingStyle}>Applications</div>
      <div style={subtitleStyle}>Manage provider and consumer applications.</div>

      {error && (
        <div style={{
          background: 'color-mix(in srgb, var(--accent-red) 12%, transparent)',
          border: '1px solid color-mix(in srgb, var(--accent-red) 35%, transparent)',
          borderRadius: 'var(--radius-sm)',
          padding: '10px 14px',
          marginBottom: 20,
          fontSize: 13,
          color: 'var(--accent-red)',
        }}>
          {error}
        </div>
      )}

      {providers.length > 0 && (
        <>
          <div style={sectionLabelStyle}>Providers</div>
          {providers.map(app => (
            <ApplicationCard key={app.id} app={app} webhookRoutes={webhookRoutes.filter(r => r.integrationId === app.id)} onSaved={load} />
          ))}
        </>
      )}

      {consumers.length > 0 && (
        <>
          <div style={sectionLabelStyle}>Consumers</div>
          {consumers.map(app => (
            <ApplicationCard key={app.id} app={app} webhookRoutes={webhookRoutes.filter(r => r.integrationId === app.id)} onSaved={load} />
          ))}
        </>
      )}

      {apps.length === 0 && !error && (
        <div style={{ fontSize: 14, color: 'var(--text-muted)', marginTop: 24 }}>
          No applications found.
        </div>
      )}
    </div>
    </div>
  );
}
