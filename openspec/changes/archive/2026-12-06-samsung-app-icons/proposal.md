# Proposal

## Why

The app picker on a Samsung TV's device page offers only the apps of a built-in id list that the TV answered a probe for, as text buttons. The TV itself can list every installed app with its name and icon over the remote-control socket the plugin already holds open. The page should show what is really on that TV, the way the TV shows it.

## What Changes

- **App grid from the TV.** The Samsung card shows the apps installed on the TV as a grid of the apps' own icons with their names; a click launches the app. The list and the icons are read from the TV at run time.
- **Fallback.** A TV that does not answer the list request (seen on a Frame in art mode) keeps today's probe result. The per-device `extraApps` setting is merged in either case; an app without an icon gets a neutral placeholder.
- **Launch by app id.** New commandable text capability `app_launch_id`: its command value is the TV's app id. The numeric `app_launch` capability and its option values are unchanged, so stored automations keep working.
- **Beside the remote.** On a wide card the app grid sits next to the remote controls, in the space that was empty there; on a narrow one directly under them.
- **Arranged by the owner.** Per TV, apps can be hidden and put in an own order from an arrange mode on the grid (drag, touch, or move-earlier/later buttons). The arrangement is kept by the plugin, the same in every browser.
- **Icons are passed through, never stored.** Icons are fetched from the TV on request, kept in memory per TV (bounded) and served as device resources.

Out of scope: the running/foreground app, closing apps, installing apps, changing the options of `app_launch`.

## Capabilities

### New Capabilities
- `integrations/samsung-app-launcher`: the apps of a Samsung TV on its device page and launching them.

### Modified Capabilities

None.

## Impact

- `src/Vidar.Communication.Samsung`: installed-app protocol (`SamsungInstalledApps`), `SamsungAppLibraryActor`, `SamsungAppLayout` stored through the plugin's own settings, device actor wiring, capability `app_launch_id`, card.
- No change to `src/Vidar.Host`, `src/Vidar.Core` or `frontend/src`: device resources and commands as they are suffice.
- All containers are rebuilt together as always.
