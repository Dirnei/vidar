// The contract between the Vidar frontend and a device card delivered by an integration.
// See docs/plugin-ui.md. Types only: nothing in this file ends up in a card's bundle.

import type * as ReactNamespace from 'react';
import type { createRoot as createRootFn } from 'react-dom/client';
import type { Device } from '../src/types';

export type { Device, CapabilityDescriptor, CapabilityField, CapabilityOption } from '../src/types';

/** The version of this contract. A host that changes the toolkit incompatibly raises it. */
export type CardApiVersion = 1;

// --- The host's shared controls, as a card may use them ---

export interface SliderControlProps {
  value: number;
  min?: number;
  max?: number;
  step?: number;
  className?: string;
  accentColor: string;
  trackColor?: string;
  onCommit: (value: number) => void;
}

export interface ToggleSwitchProps {
  checked: boolean;
  onChange: (checked: boolean) => void;
  disabled?: boolean;
}

export interface ProgressBarProps {
  /** 0–100 */
  value: number;
  color?: string;
  label?: string;
}

export interface EnumPickerProps<T extends string | number> {
  options: { value: T; label: string }[];
  value?: T;
  accent: string;
  onChange: (value: T) => void;
}

export interface CapabilityIconProps {
  capability: string;
  size?: number;
  color?: string;
}

export interface StatusDotProps {
  active: boolean;
  label?: string;
}

export interface CardToolkitUi {
  SliderControl: (props: SliderControlProps) => ReactNamespace.ReactNode;
  ToggleSwitch: (props: ToggleSwitchProps) => ReactNamespace.ReactNode;
  ProgressBar: (props: ProgressBarProps) => ReactNamespace.ReactNode;
  EnumPicker: <T extends string | number>(props: EnumPickerProps<T>) => ReactNamespace.ReactNode;
  CapabilityIcon: (props: CapabilityIconProps) => ReactNamespace.ReactNode;
  StatusDot: (props: StatusDotProps) => ReactNamespace.ReactNode;
}

/** What the host lends a card: its React, its shared controls and a few addresses. */
export interface CardHost {
  React: typeof ReactNamespace;
  createRoot: typeof createRootFn;
  ui: CardToolkitUi;
  /** Address of a still image of the device's camera; add your own cache-busting query. */
  snapshotUrl(deviceId: string): string;
  /**
   * Address of a resource the device's own integration serves (an image, a list, an upload
   * target): use it with `fetch` (GET, POST with a body up to 2 MB, DELETE) or as an image
   * source. What `path` means is between the card and its integration. A query string you add
   * is not passed on, so it can serve as a cache key.
   */
  resourceUrl(deviceId: string, path: string): string;
  apiVersion: CardApiVersion;
}

export interface CardContext {
  /** The device with its capability descriptors. */
  device: Device;
  /** The device's live state by capability key. */
  state: Record<string, unknown>;
  /** Sends a command to one of the device's capabilities; the platform validates it. */
  cmd(capabilityKey: string, value: unknown): void;
  host: CardHost;
  /**
   * Tells the host the card failed after `mount` returned (e.g. while rendering). The host then
   * removes the card and shows the generic controls. Throwing from `mount`/`update` does the same.
   */
  onError?(error: unknown): void;
}

export interface CardHandle {
  /** Called whenever the device or its state changed. */
  update(next: { device: Device; state: Record<string, unknown> }): void;
  /** Called once when the card is removed; release timers, roots and listeners. */
  unmount(): void;
}

/** The one export of a card module. */
export type CardMount = (container: HTMLElement, ctx: CardContext) => CardHandle;

/** Props of a card written as a React component and wrapped with `defineCard`. */
export interface CardProps {
  device: Device;
  state: Record<string, unknown>;
  cmd: (capabilityKey: string, value: unknown) => void;
}

/** Where the host publishes its toolkit before it imports a card module. */
export const HOST_GLOBAL = '__vidarCardHost';
