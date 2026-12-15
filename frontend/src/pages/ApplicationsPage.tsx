import React, { useCallback, useEffect, useState } from 'react';
import { getApplications, getWebhookRoutes, saveApplication, invokeAction, oauthAuthorize } from '../api/client';
import { subscribePluginHealth } from '../api/sse';
import { useCoalescedReload } from '../utils/coalesce';
import type { Application, PluginAction, PluginActionResult, PluginField, WebhookRoute } from '../types';
import { ManifestForm, initialValues } from '../components/ManifestForm';
import { ActionDialog } from '../components/ActionDialog';
import { RoomMappingSection } from '../components/RoomMappingSection';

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

// ---- Helpers ----

/** The actions that name a list entry, grouped by entry in the order the entries first appear. */
function groupByItem(actions: PluginAction[]): { item: string; actions: PluginAction[] }[] {
  const rows: { item: string; actions: PluginAction[] }[] = [];
  for (const action of actions) {
    if (!action.item) continue;
    const row = rows.find(r => r.item === action.item);
    if (row) row.actions.push(action);
    else rows.push({ item: action.item, actions: [action] });
  }
  return rows;
}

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

// Everything the card shows about an integration — name, icon, description, status detail,
// settings fields, action buttons, the authorize control and the room-mapping section — follows
// what the integration declares or reports. Nothing here is chosen by integration name.
function ApplicationCard({ app, webhookRoutes, onSaved }: ApplicationCardProps) {
  const fields = app.manifest?.settings ?? EMPTY_FIELDS;
  const icon = app.manifest?.icon || FALLBACK_ICON;
  const description = app.manifest?.description ?? '';
  const allGeneral = (app.manifest?.actions ?? []).filter(a => a.kind === 'general');
  // Actions of a list entry (an account) are that entry's row; the rest are buttons of the card.
  const generalActions = allGeneral.filter(a => !a.item);
  const itemRows = groupByItem(allGeneral);

  const [enabled, setEnabled] = useState(app.enabled);
  const [settings, setSettings] = useState<Record<string, string>>(() => initialValues(fields, app.settings));
  // General actions: one with inputs runs in a dialog (through any follow-up steps); one without
  // runs on click, and its result is shown on the card.
  const [dialogAction, setDialogAction] = useState<PluginAction | null>(null);
  const [runningAction, setRunningAction] = useState<string | null>(null);
  const [actionResult, setActionResult] = useState<PluginActionResult | null>(null);
  const [expanded, setExpanded] = useState(false);
  const [saving, setSaving] = useState(false);
  const [saveError, setSaveError] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);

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

  async function runAction(action: PluginAction) {
    setRunningAction(action.id);
    setActionResult(null);
    try {
      const result = await invokeAction(app.id, action.id, {});
      setActionResult(result);
      if (result.outcome !== 'error') onSaved();
    } catch (e) {
      setActionResult({ outcome: 'error', message: e instanceof Error ? e.message : `${action.label} failed` });
    } finally {
      setRunningAction(null);
    }
  }

  // An action without inputs runs on click; one with inputs opens the dialog.
  function handleActionClick(action: PluginAction) {
    if (action.inputs.length === 0) {
      void runAction(action);
      return;
    }
    setActionResult(null);
    setDialogAction(action);
  }

  // Offered for exactly the integrations whose manifest declares the OAuth redirect flow.
  async function handleAuthorize() {
    setSaveError(null);
    try {
      const { authorizeUrl } = await oauthAuthorize(app.id);
      window.open(authorizeUrl, '_blank', 'noopener');
    } catch (e) {
      setSaveError(e instanceof Error ? e.message : 'Authorize failed');
    }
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

      {/* Status detail: a short line the integration attaches to its status */}
      {app.detail && (
        <div style={{ display: 'flex', alignItems: 'center', gap: 6, marginTop: 6 }}>
          <span style={{ width: 6, height: 6, borderRadius: '50%', background: sColor, flexShrink: 0, display: 'inline-block' }} />
          <span style={{ fontSize: 12, color: 'var(--text-muted)', fontFamily: 'var(--font-body)' }}>{app.detail}</span>
        </div>
      )}

      {/* Room mapping — renders itself only for an application that has external rooms */}
      <RoomMappingSection pluginId={app.id} appName={app.manifest?.displayName || app.name} />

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

      {/* What the integration keeps a list of (accounts), each entry with its own actions */}
      {itemRows.length > 0 && (
        <ul className="item-list">
          {itemRows.map(row => (
            <li key={row.item} className="item-row">
              <span className="item-name">{row.item}</span>
              <span className="item-actions">
                {row.actions.map(action => (
                  <button
                    key={action.id}
                    type="button"
                    className="item-action"
                    disabled={runningAction !== null}
                    onClick={() => setDialogAction(action)}
                    aria-label={`${action.label} ${row.item}`}
                    aria-haspopup="dialog"
                  >
                    {action.label}
                  </button>
                ))}
              </span>
            </li>
          ))}
        </ul>
      )}

      {/* Save error */}
      {saveError && (
        <div style={{ fontSize: 13, color: 'var(--accent-red)', marginTop: 12 }}>{saveError}</div>
      )}

      {/* Actions */}
      <div style={{ ...actionsRowStyle, marginTop: 16 }}>
        {/* Nothing to save where the integration declares no settings: the switch saves itself. */}
        {fields.length > 0 && (
          <button
            className="btn-secondary"
            disabled={saving}
            style={{ opacity: saving ? 0.6 : 1 }}
            onClick={() => handleSave()}
          >
            {saving ? 'Saving…' : 'Save'}
          </button>
        )}
        {saved && (
          <span style={{ fontSize: 13, color: 'var(--accent-primary)', fontWeight: 500 }}>
            Saved
          </span>
        )}
        {/* Right-hand group: the authorize control, then the manifest's general actions */}
        <div style={{ display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap', marginLeft: 'auto' }}>
          {app.manifest?.oauth && (
            <button type="button" className="btn-secondary" onClick={handleAuthorize}>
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
              aria-haspopup={action.inputs.length > 0 ? 'dialog' : undefined}
            >
              {runningAction === action.id ? 'Working…' : action.label}
            </button>
          ))}
        </div>
      </div>

      {/* Result of the last action that ran on click, styled by outcome */}
      {actionResult && (
        <div role="status" style={{ fontSize: 13, color: outcomeColor(actionResult.outcome), marginTop: 12 }}>
          {actionResult.message}
          {actionResult.details && actionResult.details.length > 0 && (
            <ul style={{ margin: '6px 0 0', paddingLeft: 18, color: 'var(--text-muted)' }}>
              {actionResult.details.map((line, i) => <li key={i}>{line}</li>)}
            </ul>
          )}
        </div>
      )}

      {/* An action with inputs runs here, through whatever follow-up steps the integration names */}
      {dialogAction && (
        <ActionDialog
          appId={app.id}
          appName={app.manifest?.displayName || app.name}
          icon={icon}
          action={dialogAction}
          actions={app.manifest?.actions ?? []}
          onClose={() => setDialogAction(null)}
          onChanged={onSaved}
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
