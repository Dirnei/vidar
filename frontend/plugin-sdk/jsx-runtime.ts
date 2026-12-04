// Stands in for `react/jsx-runtime` inside a card bundle: JSX compiles to these calls, which
// build elements with the host's React.

import type { ReactElement } from 'react';
import { host } from './host';

type Props = Record<string, unknown> & { children?: unknown };

function build(type: unknown, props: Props, key: unknown, staticChildren: boolean): ReactElement {
  const { children, ...rest } = props ?? {};
  if (key !== undefined) rest.key = key;
  const create = host().React.createElement as (...args: unknown[]) => ReactElement;
  if (children === undefined) return create(type, rest);
  // `jsxs` hands over a static child list: spread it so React does not ask for keys.
  return staticChildren && Array.isArray(children) ? create(type, rest, ...children) : create(type, rest, children);
}

export const jsx = (type: unknown, props: Props, key?: unknown) => build(type, props, key, false);
export const jsxs = (type: unknown, props: Props, key?: unknown) => build(type, props, key, true);
export const jsxDEV = jsx;

// A getter-backed binding is not possible for a named export, and Fragment is only ever passed
// back to `jsx` as a type — so a marker resolved in `build` would also do. React's Fragment is a
// well-known symbol shared by every React copy, which is simpler and exact.
export const Fragment = Symbol.for('react.fragment');
