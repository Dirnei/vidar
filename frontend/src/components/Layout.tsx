import { useMemo, useState } from 'react';
import { Outlet, useLocation } from 'react-router-dom';
import { Menu } from 'lucide-react';
import { SideNav } from './TabNav';
import { NavMenuContext } from './navMenu';

export function Layout() {
  const location = useLocation();
  // The drawer is open for the location it was opened on, so following a link in it closes it.
  const [openedAt, setOpenedAt] = useState<string | null>(null);
  const menuOpen = openedAt === location.key;
  const setMenuOpen = (open: boolean) => setOpenedAt(open ? location.key : null);

  const value = useMemo(() => ({ openMenu: () => setOpenedAt(location.key) }), [location.key]);
  // Home has its own menu button and a room its own way back; every other view gets a bar.
  const ownsItsHeader = location.pathname === '/' || location.pathname.startsWith('/rooms/');

  return (
    <NavMenuContext.Provider value={value}>
      <div className="app-shell">
        <SideNav open={menuOpen} />
        <div
          className={`nav-backdrop${menuOpen ? ' open' : ''}`}
          onClick={() => setMenuOpen(false)}
          aria-hidden
        />
        <div className="main-content">
          {!ownsItsHeader && (
            <div className="mobile-bar only-mobile">
              <button type="button" className="icon-button" aria-label="Menu" onClick={() => setMenuOpen(true)}>
                <Menu aria-hidden size={20} />
              </button>
            </div>
          )}
          <Outlet />
        </div>
      </div>
    </NavMenuContext.Provider>
  );
}
