# React + TypeScript + Vite

This template provides a minimal setup to get React working in Vite with HMR and some ESLint rules.

Currently, two official plugins are available:

- [@vitejs/plugin-react](https://github.com/vitejs/vite-plugin-react/blob/main/packages/plugin-react) uses [Oxc](https://oxc.rs)
- [@vitejs/plugin-react-swc](https://github.com/vitejs/vite-plugin-react/blob/main/packages/plugin-react-swc) uses [SWC](https://swc.rs/)

## React Compiler

The React Compiler is not enabled on this template because of its impact on dev & build performances. To add it, see [this documentation](https://react.dev/learn/react-compiler/installation).

## Expanding the ESLint configuration

If you are developing a production application, we recommend updating the configuration to enable type-aware lint rules:

```js
export default defineConfig([
  globalIgnores(['dist']),
  {
    files: ['**/*.{ts,tsx}'],
    extends: [
      // Other configs...

      // Remove tseslint.configs.recommended and replace with this
      tseslint.configs.recommendedTypeChecked,
      // Alternatively, use this for stricter rules
      tseslint.configs.strictTypeChecked,
      // Optionally, add this for stylistic rules
      tseslint.configs.stylisticTypeChecked,

      // Other configs...
    ],
    languageOptions: {
      parserOptions: {
        project: ['./tsconfig.node.json', './tsconfig.app.json'],
        tsconfigRootDir: import.meta.dirname,
      },
      // other options...
    },
  },
])
```

You can also install [eslint-plugin-react-x](https://github.com/Rel1cx/eslint-react/tree/main/packages/plugins/eslint-plugin-react-x) and [eslint-plugin-react-dom](https://github.com/Rel1cx/eslint-react/tree/main/packages/plugins/eslint-plugin-react-dom) for React-specific lint rules:

```js
// eslint.config.js
import reactX from 'eslint-plugin-react-x'
import reactDom from 'eslint-plugin-react-dom'

export default defineConfig([
  globalIgnores(['dist']),
  {
    files: ['**/*.{ts,tsx}'],
    extends: [
      // Other configs...
      // Enable lint rules for React
      reactX.configs['recommended-typescript'],
      // Enable lint rules for React DOM
      reactDom.configs.recommended,
    ],
    languageOptions: {
      parserOptions: {
        project: ['./tsconfig.node.json', './tsconfig.app.json'],
        tsconfigRootDir: import.meta.dirname,
      },
      // other options...
    },
  },
])
```

## Colour contrast

The theme tokens are in `src/theme/global.css`. Text has to reach 4.5:1 against the surface it sits
on, in every state. These are the measured ratios (WCAG 2 relative luminance) of every pair the
theme uses; recompute them when a token changes.

| Text | Surface | Ratio |
|---|---|---|
| text `#F3F1ED` | card `#383A3F` | 10.09 |
| text `#F3F1ED` | page ground `#2B2C30` | 12.36 |
| text `#F3F1ED` | sidebar `#25262A` | 13.40 |
| secondary text `#D2CFC9` | card `#383A3F` | 7.32 |
| muted text `#B9B6B0` | card `#383A3F` | 5.63 |
| muted text `#B9B6B0` | page ground `#2B2C30` | 6.89 |
| muted text `#B9B6B0` | sidebar `#25262A` | 7.47 |
| light accent `#F3BE6C` | card `#383A3F` | 6.72 |
| light accent `#F3BE6C` | sidebar `#25262A` | 8.92 |
| heating `#FF9447` | card `#383A3F` | 5.19 |
| problem `#FF9E8C` | card `#383A3F` | 5.70 |
| problem `#FF9E8C` | page ground `#2B2C30` | 6.99 |
| pending `#7FB2E5` | card `#383A3F` | 5.10 |
| content on lit `#2A2520` | lit `#F6EFE2` | 13.27 |
| muted on lit `#54493F` | lit `#F6EFE2` | 7.65 |
| light accent on lit `#9A5B08` | lit `#F6EFE2` | 4.74 |
| heating on lit `#B0480A` | lit `#F6EFE2` | 4.86 |
| problem on lit `#B03A28` | lit `#F6EFE2` | 5.27 |

A value control draws a fill and, while a value is on its way, a pending band behind its text.
The text that can sit over them is measured against the blended colour:

| Text | Over | Ratio |
|---|---|---|
| text `#F3F1ED` | fill on a gray card (14 %) `#525457` | 6.73 |
| text `#F3F1ED` | pending band on a gray card (40 %) `#546A81` | 4.96 |
| content on lit `#2A2520` | fill on a lit card (50 %) `#F0D29F` | 10.42 |
| muted on lit `#54493F` | fill on a lit card (50 %) `#F0D29F` | 6.01 |
| content on lit `#2A2520` | pending band on a lit card (50 %) `#BBD1E4` | 9.65 |
| muted on lit `#54493F` | pending band on a lit card (50 %) `#BBD1E4` | 5.56 |

The dashboard draws the flow of energy in colours of their own (`--good`, `--battery-flow`,
`--export` in `src/theme/global.css`) and puts fills behind text. The fill strengths of the power
card are chosen so that its key, in the text colour, passes over every segment. The problem colour
and the good colour do not pass over a fill, so where they are text (the title of an importing
card, the battery tile's charging figure) they sit on a patch of the surface's own ground.

| Text | Over | Ratio |
|---|---|---|
| good `#9CCB8F` | card `#383A3F` | 6.15 |
| text `#F3F1ED` | power card, roof (good 36 %) `#5C6E5C` | 4.85 |
| text `#F3F1ED` | power card, battery (battery flow 34 %) `#556C7B` | 4.88 |
| text `#F3F1ED` | power card, import (problem 42 %) `#8C645F` | 4.54 |
| text `#F3F1ED` | power card, export, stripe (export 40 %) `#83694C` | 4.55 |
| text `#F3F1ED` | power card, export, between stripes (export 14 %) `#524B44` | 7.60 |
| problem `#FF9E8C` | power card, title of an importing card on its own ground `#383A3F` | 5.70 |
| text `#F3F1ED` | battery tile, empty (red 30 %) `#7A5E5C` | 5.20 |
| text `#F3F1ED` | battery tile, half (amber 30 %) `#766853` | 4.80 |
| text `#F3F1ED` | battery tile, full (green 30 %) `#5C6C5D` | 4.95 |
| good `#9CCB8F` | battery tile, charging figure on the tile's ground `#414348` | 5.35 |
| problem `#FF9E8C` | battery tile, discharging figure on the tile's ground `#414348` | 4.96 |
| text `#F3F1ED` | charge level of a car (14 %) `#525457` | 6.73 |
| text `#F3F1ED` | stretch a car is charging towards (pending 40 %) `#546A81` | 4.96 |

Only the full text tone is used over these fills. The accent colours do not reach 4.5:1 there
(good is 3.30 over the grid fill), so the figure and the "enough for" line of the spare power card
sit on a plate in the card colour, and the muted tone is not used on a car card. The six fixed
calendar colours (`src/dashboard/agenda.ts`) are bars and dots, not text; the lowest is 5.10 on the
card.

Three things are below 4.5:1 on purpose: an icon in an accent colour on a lit card (a graphic, 3:1
applies), the 42 px value shown while a room control zone is being dragged (large text, 3:1
applies), and the dimmed name of an unreachable device (inactive content). The dashboard dims in the same
way what is not current: the last figures of an unreachable energy system or car, and the events of
today that are over.

## Tests

`npm test` runs the unit tests of the logic that has no markup: the room summary, the gesture of
the value controls, the store of values that are still on their way, and for the dashboard the
segments of the spare power card, the car card, the wording of the charging notices, today's curve
and the agenda.
