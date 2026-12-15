# Tasks

## 1. Platform types

- [x] 1.1 Add `DeviceClasses.Calendar` and the `calendar.*` capability type constants to `Vidar.Core`
- [x] 1.2 Map the calendar class to an icon in `frontend/src/components/iconMap.ts`

## 2. Worker skeleton

- [x] 2.1 Create `Vidar.Communication.CalDav` and its test project after the onboarding convention (worker, `PluginActorBase` bridge actor, manifest with display name, description and the sign-in action); Akka port 4072; add both to the solution
- [x] 2.2 Add the service to `docker-compose.yml` with `TZ`

## 3. CalDAV client

- [x] 3.1 Check in `DeviceResourceController` whether the query string reaches the integration; decide query or path form for the range and note it in the design
- [x] 3.2 Confirm the current Ical.Net API for parsing and recurrence expansion against its documentation and add the package
- [x] 3.3 Write the discovery chain (well-known, principal, home set, event calendars with name, colour and `ctag`) against recorded server responses; unit tests for Nextcloud-style and iCloud-style responses
- [x] 3.4 Write the event query for a range and the expansion into occurrences; unit tests for a single event, a weekly event, a moved occurrence, a cancelled occurrence, an all-day series and a `TZID` event
- [x] 3.5 Write the derivation of the four device values from a list of occurrences and a clock; unit tests including all-day and "nothing ahead"

## 4. Actors

- [x] 4.1 Sign-in action in `OnAction`: check, `SaveSettings`, status line, error messages per failure kind
- [x] 4.2 Discovery: offer calendars, repeat hourly, register accepted calendars as child actors
- [x] 4.3 Calendar actor: poll with `ctag` shortcut, hold the window, publish values, timer to the next start or end
- [x] 4.4 Serve the `events` resource from the window; on-demand read outside it; 400 beyond 31 days
- [x] 4.6 Several accounts: `accounts` setting, per-account discovery and problem state, calendars read with the account they were offered by; manifest rebuilt with edit and remove actions per account; tests for add, edit (kept password, rejected edit), remove and the first version's single account
- [x] 4.7 Digest authentication in `CalDavClient` (challenge kept per server and user, new nonce on a retired one); tests against the RFC 2617 example and a Digest-only server
- [x] 4.5 Degraded state on unreachable server or rejected credentials, calendars unreachable, recovery; tests with the Akka TestKit

## 5. Calendar widget

- [x] 5.1 `agenda.ts` (grouping by local day, ordering, flags, colour choice) with unit tests
- [x] 5.2 `useAgenda` hook: calendars by device class, read resources, reload on change and every ten minutes
- [x] 5.3 `CalendarWidget` on the dashboard: days, events, key, free day, unreachable note, phone layout
- [x] 5.4 Events resource takes writes (add, change, remove) with version checks; line-level iCalendar edit that keeps reminders; repeating events refused for change, removed as a series; tests for writer, client and actor
- [x] 5.5 Calendar card on the device page: month, picked day, event form with delete; `calendarMonth.ts` with unit tests; chosen by capability type
- [x] 5.6 Verified against the real server: add, change and delete of a test event

## 6. Verification

- [x] 6.1 `dotnet build` and `dotnet test` for Core and the new projects; `npm run build` and `npm test` in `frontend`

- [ ] 6.2 Rebuild the full Docker stack; add the real account (Digest server), edit it and add a second one; accept a calendar; compare the agenda with the calendar app, including a recurring and an all-day event
- [ ] 6.3 Change the password on the server (or enter a wrong one) and confirm the degraded state and the recovery
