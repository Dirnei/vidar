import { Link, NavLink } from 'react-router-dom';
import { useExpertMode } from './ExpertMode';
import { useHealth } from '../health/HealthContext';

const navItems = [
  { to: '/', label: 'Rooms', icon: '◻', end: true },
  { to: '/devices', label: 'All Devices', icon: '◈', end: false },
  { to: '/discovered', label: 'Setup', icon: '⊕', end: true },
  { to: '/applications', label: 'Applications', icon: '⧉', end: true },
  { to: '/webhooks', label: 'Webhooks', icon: '↯', end: true },
  { to: '/threshold-rules', label: 'Thresholds', icon: '⏛', end: true },
];

function UnreachableChip() {
  const { unreachableDevices } = useHealth();
  const count = unreachableDevices.length;
  if (count === 0) return null;
  return (
    <Link
      to="/devices?status=Unreachable"
      title={unreachableDevices.map((d) => `${d.name}${d.reason ? ` — ${d.reason}` : ''}`).join('\n')}
      style={{
        display: 'flex', alignItems: 'center', gap: 8,
        margin: '0 14px 10px', padding: '7px 12px',
        borderRadius: 'var(--radius-sm)',
        background: 'var(--accent-red-dim)',
        border: '1px solid rgba(252, 165, 165, 0.25)',
        color: 'var(--accent-red)',
        fontSize: 12, fontWeight: 600, textDecoration: 'none',
      }}
    >
      <span aria-hidden style={{ fontSize: 13 }}>⚠</span>
      {count} device{count === 1 ? '' : 's'} unreachable
    </Link>
  );
}

export function SideNav() {
  const { expert, toggle } = useExpertMode();
  return (
    <aside className="sidebar">
      <div className="sidebar-logo">vidar</div>
      <UnreachableChip />
      <nav className="sidebar-nav">
        {navItems.map(({ to, label, icon, end }) => (
          <NavLink
            key={to}
            to={to}
            end={end}
            className={({ isActive }) =>
              `sidebar-nav-item${isActive ? ' active' : ''}`
            }
          >
            <span className="sidebar-nav-icon">{icon}</span>
            {label}
          </NavLink>
        ))}
      </nav>
      <div style={{ marginTop: 'auto', padding: '16px 20px', borderTop: '1px solid var(--border-subtle)' }}>
        <button
          onClick={toggle}
          style={{
            display: 'flex', alignItems: 'center', gap: 8, width: '100%',
            padding: '6px 0', fontSize: 12, color: expert ? 'var(--accent-primary)' : 'var(--text-muted)',
            cursor: 'pointer', fontFamily: 'var(--font-body)', transition: 'color 0.15s',
          }}
        >
          <span style={{ fontSize: 14 }}>⚙</span>
          Expert Mode
          <span style={{
            marginLeft: 'auto', fontSize: 10, fontWeight: 600,
            padding: '1px 6px', borderRadius: 3,
            background: expert ? 'var(--accent-primary-dim)' : 'var(--bg-hover)',
            color: expert ? 'var(--accent-primary)' : 'var(--text-muted)',
          }}>
            {expert ? 'ON' : 'OFF'}
          </span>
        </button>
      </div>
    </aside>
  );
}

/** @deprecated use SideNav instead */
export function TabNav() {
  return <SideNav />;
}
