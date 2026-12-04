import { pluginCardConfig } from '../../../frontend/plugin-sdk/vite.plugin-card.config';

// Builds ui/dist/card.js, which the worker embeds as the resource `ui.card.js`.
export default pluginCardConfig(import.meta.dirname);
