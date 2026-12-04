// Shared Vite configuration for a plugin card: one ES module `dist/card.js` exporting `mount`,
// with `react` and the Vidar toolkit resolved to this folder's shims, so the bundle carries
// neither React nor any host code.
//
// A plugin's `ui/vite.config.ts` is two lines:
//
//   import { pluginCardConfig } from '../../../frontend/plugin-sdk/vite.plugin-card.config';
//   export default pluginCardConfig(import.meta.dirname);
//
// This file deliberately imports nothing but Node built-ins: it is loaded from a plugin's `ui/`
// folder, whose `node_modules` is not on this file's resolution path.

import { resolve } from 'node:path';

const sdk = import.meta.dirname;

export function pluginCardConfig(uiDir: string, entry = 'card.tsx') {
  return {
    root: uiDir,
    // A card is loaded by address from the host; it has no public folder and no HTML.
    publicDir: false as const,
    resolve: {
      alias: [
        { find: /^react\/jsx-(dev-)?runtime$/, replacement: resolve(sdk, 'jsx-runtime.ts') },
        { find: /^react$/, replacement: resolve(sdk, 'react.ts') },
        { find: /^@vidar\/plugin-sdk$/, replacement: resolve(sdk, 'index.ts') },
      ],
    },
    define: { 'process.env.NODE_ENV': '"production"' },
    build: {
      outDir: resolve(uiDir, 'dist'),
      emptyOutDir: true,
      target: 'es2022',
      lib: {
        entry: resolve(uiDir, entry),
        formats: ['es' as const],
        fileName: () => 'card.js',
      },
    },
  };
}
