import React from 'react';
import { createRoot } from 'react-dom/client';
import type { CardHost } from '../../plugin-sdk/contract';
import { HOST_GLOBAL } from '../../plugin-sdk/contract';
import { SliderControl } from '../components/SliderControl';
import { ToggleSwitch } from '../components/ToggleSwitch';
import { ProgressBar } from '../components/ProgressBar';
import { EnumPicker } from '../components/EnumPicker';
import { CapabilityIcon } from '../components/CapabilityIcon';
import { StatusDot } from '../components/StatusDot';

export type { CardContext, CardHandle, CardHost, CardMount } from '../../plugin-sdk/contract';

// What the host lends a plugin card (`ctx.host`): its own React, so a card shares the page's one
// instance; the shared controls, so a card looks like the rest of the app; and the address of a
// device's snapshot. Theme values reach a card as the CSS variables of theme/global.css, which it
// inherits by being mounted into the page.
//
// `apiVersion` is the version of this contract. Changing anything here incompatibly means raising
// it, so cards built against an older toolkit can tell.
export const hostToolkit: CardHost = {
  React,
  createRoot,
  ui: { SliderControl, ToggleSwitch, ProgressBar, EnumPicker, CapabilityIcon, StatusDot },
  snapshotUrl: (deviceId: string) => `/api/devices/${encodeURIComponent(deviceId)}/snapshot`,
  resourceUrl: (deviceId: string, path: string) =>
    `/api/devices/${encodeURIComponent(deviceId)}/resources/${path.split('/').map(encodeURIComponent).join('/')}`,
  apiVersion: 1,
};

/**
 * Publishes the toolkit where a card module finds it while it is being evaluated — before
 * `mount` hands it over as `ctx.host`. Called before a card module is imported.
 */
export function publishHostToolkit(): void {
  (globalThis as Record<string, unknown>)[HOST_GLOBAL] ??= hostToolkit;
}
