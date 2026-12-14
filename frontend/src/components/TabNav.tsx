import { Link, NavLink, useLocation } from 'react-router-dom';
import {
  Boxes, House, LayoutDashboard, LayoutGrid, PlusCircle, Settings, SlidersHorizontal, TriangleAlert, Webhook,
  type LucideIcon,
} from 'lucide-react';
import { useExpertMode } from './ExpertMode';
import { useHealth } from '../health/HealthContext';

const navItems: { to: string; label: string; icon: LucideIcon; end: boolean }[] = [
  { to: '/', label: 'Home', icon: House, end: true },
  { to: '/dashboard', label: 'Dashboard', icon: LayoutDashboard, end: true },
  { to: '/devices', label: 'All devices', icon: LayoutGrid, end: false },
  { to: '/discovered', label: 'Setup', icon: PlusCircle, end: true },
  { to: '/applications', label: 'Applications', icon: Boxes, end: true },
  { to: '/webhooks', label: 'Webhooks', icon: Webhook, end: true },
  { to: '/threshold-rules', label: 'Thresholds', icon: SlidersHorizontal, end: true },
];

/** Shown wherever a device cannot be reached; leads to exactly those devices. */
export function UnreachableChip() {
  const { unreachableDevices } = useHealth();
  const count = unreachableDevices.length;
  if (count === 0) return null;
  return (
    <Link
      to="/devices?status=Unreachable"
      className="unreachable-chip"
      title={unreachableDevices.map((d) => `${d.name}${d.reason ? `: ${d.reason}` : ''}`).join('\n')}
    >
      <TriangleAlert aria-hidden size={16} />
      {count} device{count === 1 ? '' : 's'} unreachable
    </Link>
  );
}

export function SideNav({ open = false }: { open?: boolean }) {
  const { expert, toggle } = useExpertMode();
  const inRoom = useLocation().pathname.startsWith('/rooms/');
  return (
    <aside className={`sidebar${open ? ' open' : ''}`}>
      <div className="sidebar-logo">vidar</div>
      <div className="sidebar-indicator"><UnreachableChip /></div>
      <nav className="sidebar-nav" aria-label="Main">
        {navItems.map(({ to, label, icon: Icon, end }) => (
          <NavLink
            key={to}
            to={to}
            end={end}
            // A room belongs to home, so home stays marked while a room is open.
            className={({ isActive }) => `sidebar-nav-item${isActive || (to === '/' && inRoom) ? ' active' : ''}`}
          >
            <span className="sidebar-nav-icon"><Icon aria-hidden size={18} strokeWidth={1.6} /></span>
            {label}
          </NavLink>
        ))}
      </nav>
      <div className="sidebar-foot">
        <button type="button" className="sidebar-expert" aria-pressed={expert} onClick={toggle}>
          <Settings aria-hidden size={16} strokeWidth={1.6} />
          Expert mode
          <span className="sidebar-expert-state">{expert ? 'On' : 'Off'}</span>
        </button>
      </div>
    </aside>
  );
}
