// The Vidar plugin card SDK: what a card imports instead of anything from the host's source.
//
//   import { defineCard, SliderControl, type CardProps } from '@vidar/plugin-sdk';
//   function MyCard({ device, state, cmd }: CardProps) { ... }
//   export const mount = defineCard(MyCard);
//
// See docs/plugin-ui.md.

import type { ReactNode } from 'react';
import type {
  CapabilityIconProps, CardContext, CardHandle, CardMount, CardProps, EnumPickerProps,
  ProgressBarProps, SliderControlProps, StatusDotProps, ToggleSwitchProps,
} from './contract';
import { captureHost, host } from './host';

export type * from './contract';

// --- The host's shared controls -------------------------------------------------------------
// Thin components that render the host's own control, so a card looks like the rest of the app.

const el = (pick: () => unknown, props: object): ReactNode =>
  (host().React.createElement as (type: unknown, props: object) => ReactNode)(pick(), props);

export const SliderControl = (props: SliderControlProps) => el(() => host().ui.SliderControl, props);
export const ToggleSwitch = (props: ToggleSwitchProps) => el(() => host().ui.ToggleSwitch, props);
export const ProgressBar = (props: ProgressBarProps) => el(() => host().ui.ProgressBar, props);
export const EnumPicker = <T extends string | number>(props: EnumPickerProps<T>) => el(() => host().ui.EnumPicker, props);
export const CapabilityIcon = (props: CapabilityIconProps) => el(() => host().ui.CapabilityIcon, props);
export const StatusDot = (props: StatusDotProps) => el(() => host().ui.StatusDot, props);

/** Address of a still image of the device's camera. */
export const snapshotUrl = (deviceId: string): string => host().snapshotUrl(deviceId);

/** Address of a resource the device's own integration serves; see `CardHost.resourceUrl`. */
export const resourceUrl = (deviceId: string, path: string): string => host().resourceUrl(deviceId, path);

/** The contract version of the host the card is running in. */
export const apiVersion = (): number => host().apiVersion;

// --- defineCard -----------------------------------------------------------------------------

/**
 * Turns a React component into the `mount` export of a card module. The component is rendered
 * with the host's React into its own root, re-rendered on every update, and unmounted on removal.
 * An error thrown while rendering is reported to the host, which falls back to generic controls.
 */
export function defineCard(Component: (props: CardProps) => ReactNode): CardMount {
  return function mount(container: HTMLElement, ctx: CardContext): CardHandle {
    captureHost(ctx.host);
    const { React, createRoot } = ctx.host;

    // The host's command function may change identity; always call the latest one given.
    const cmd = (capabilityKey: string, value: unknown) => ctx.cmd(capabilityKey, value);

    class Boundary extends React.Component<{ children?: ReactNode }, { failed: boolean }> {
      state = { failed: false };
      static getDerivedStateFromError() { return { failed: true }; }
      componentDidCatch(error: unknown) { ctx.onError?.(error); }
      render() { return this.state.failed ? null : this.props.children; }
    }

    const root = createRoot(container);
    const render = (device: CardProps['device'], state: CardProps['state']) =>
      root.render(React.createElement(Boundary, null, React.createElement(Component, { device, state, cmd })));

    render(ctx.device, ctx.state);
    return {
      update: (next) => render(next.device, next.state),
      unmount: () => root.unmount(),
    };
  };
}
