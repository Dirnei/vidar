# Tasks

Commands: `dotnet test <project> -p:NuGetAudit=false`, `npm run build` in `src/Vidar.Communication.Samsung/ui/`.

## 1. Protocol verification

- [x] 1.1 Read the installed-app list of both TVs and the REST status of every listed id with a script (read-only); record the findings in design.md

## 2. Samsung plugin

- [x] 2.1 `SamsungInstalledApps`: request frames, parsing of the list and icon answers, image type from magic bytes, app-id check, merge with probe result and extra apps, order and hidden flag; verify with unit tests built from the recorded answers
- [x] 2.2 Capability `app_launch_id` and its command (REST POST, invalid ids ignored); `app_launch` unchanged; verify with `SamsungCapabilitiesTests` and device actor tests against a stand-in HTTP handler, including that a stored numeric option still launches the same app
- [x] 2.3 `SamsungAppLibraryActor`: list request on connect and on stale read, timeout and fallback, resources `apps` and `apps/icons/{id}[/{version}]`, bounded icon cache; device actor forwards remote frames, probe result and `apps` resources; verify with actor tests using a fake channel
- [x] 2.4 Verify the plugin's own classes against the real TVs with a script (read-only): list, icons; record deviations in design.md

## 3. Card

- [x] 3.1 App grid in `ui/card.tsx` (design D6); verify with `npm run build` and `npm run typecheck` in `ui/`, and that the worker's tests pass without `ui/dist/card.js`

## 4. Layout and arrangement (follow-up)

- [x] 4.1 `SamsungAppLayout`: parsing with validation (app-id rule, bounds), settings key, arranging entries; `GET apps` arrives arranged with `userHidden`; verify with unit tests and `SamsungAppLibraryActor` through the bridge
- [x] 4.2 Bridge: `POST apps/layout` stores through `SaveSettings` under the TV's key, tells the TV's actor, restores on registration and config change, does not restart the actor; verify with bridge tests against a registry probe
- [x] 4.3 Card: grid beside the controls on a wide card and under them on a narrow one (design D7); arrange mode with drag, hide and earlier/later buttons (design D8); verify with `npm run build` and `npm run typecheck` in `ui/`

## 5. Integration check

- [x] 5.1 `dotnet test Vidar.slnx -p:NuGetAudit=false` is green
- [x] 5.2 (confirmed by the user in use on the Q7 and the Frame; not checked one by one: second browser, worker restart, numeric `app_launch` from an automation) Full Docker stack live check: the Q7's device page shows its apps with icons beside the remote (under it on a phone), "show all" reveals the hidden entries, a click launches the app; arranging (drag, touch, buttons, hide) is kept after a reload, in another browser and after a worker restart, and does not restart the TV's actor; the Frame shows the fallback list in art mode and the TV's list after it was awake; an automation using a numeric `app_launch` value still launches; worker and host logs show no errors
