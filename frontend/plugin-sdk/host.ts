import type { CardHost } from './contract';
import { HOST_GLOBAL } from './contract';

// The host toolkit a card runs against. The host publishes it on `globalThis` before importing a
// card module (so JSX at a module's top level already works) and passes the same object as
// `ctx.host` to `mount`, which pins it here.

let captured: CardHost | null = null;

export function captureHost(host: CardHost): void {
  captured = host;
}

export function host(): CardHost {
  const h = captured ?? (globalThis as Record<string, unknown>)[HOST_GLOBAL] as CardHost | undefined;
  if (!h) throw new Error('Vidar card toolkit is not available: the module was not loaded by a Vidar host');
  return h;
}
