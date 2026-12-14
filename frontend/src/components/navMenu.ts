import { createContext, useContext } from 'react';

// On a phone the navigation is a drawer behind one menu entry: home and a room are what a phone
// is for, so nothing else gets a permanent place on its screen.
export const NavMenuContext = createContext({ openMenu: () => {} });

export function useNavMenu() {
  return useContext(NavMenuContext);
}
