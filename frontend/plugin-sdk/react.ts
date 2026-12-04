// Stands in for the `react` package inside a card bundle (see vite.plugin-card.config.ts): every
// call is forwarded to the host's React, so a card ships no React of its own and shares the
// page's single instance. Only what cards need is listed; add a line when a card needs more.

import type * as ReactNamespace from 'react';
import { host } from './host';

type R = typeof ReactNamespace;

const forward = <K extends keyof R>(name: K): R[K] =>
  ((...args: unknown[]) => (host().React[name] as (...a: unknown[]) => unknown)(...args)) as R[K];

export const useState = forward('useState');
export const useEffect = forward('useEffect');
export const useLayoutEffect = forward('useLayoutEffect');
export const useRef = forward('useRef');
export const useMemo = forward('useMemo');
export const useCallback = forward('useCallback');
export const useReducer = forward('useReducer');
export const useContext = forward('useContext');
export const useId = forward('useId');
export const createContext = forward('createContext');
export const createElement = forward('createElement');
export const cloneElement = forward('cloneElement');
export const isValidElement = forward('isValidElement');
export const memo = forward('memo');
export const forwardRef = forward('forwardRef');

// `React.Fragment`, `React.Children`, `React.Component` … are values, not functions: resolve them
// on access. This also serves `import React from 'react'` followed by `React.useState(...)`.
const React = new Proxy({} as R, {
  get: (_target, name) => host().React[name as keyof R],
  has: (_target, name) => name in host().React,
});

export default React;
