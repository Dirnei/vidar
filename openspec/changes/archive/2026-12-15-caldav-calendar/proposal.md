## Why

The household's appointments live in CalDAV calendars, and the dashboard is the screen that is looked at
in passing. Showing the next few days there answers "what is on today" without opening a phone, and makes
calendar state (an event is running, the next event) available to the rest of Vidar like any other device
value.

## What Changes

- A new integration, **CalDAV**: a native worker that signs in to one CalDAV account (server address, user
  name, password or app password), finds its calendars and offers each one as a discovered device.
- An accepted calendar is a **device of class `calendar`** with a few values: whether an event is running
  now, the title and start of the next event, and the number of events today.
- The worker serves a calendar's **events for a time range** as a device resource, with recurring events
  expanded into their occurrences. The host relays it and knows nothing about calendars.
- A **Calendar widget** on the dashboard: an agenda of the next three days across all calendars, grouped
  by day, each event with its time, title, place and its calendar's colour. Past events of today are
  dimmed, the running one is highlighted. The widget appears once a calendar exists.
- A calendar device's page is a calendar: a month, the events of the picked day, and a form to add,
  change and delete events on the server. Events that repeat can be deleted (all repetitions) but are
  changed in the calendar app.
- Any number of accounts: each can be added, edited (address, user name, password) and removed from the
  application card.

Not in this change: month or week grids, reminders or notifications for events,
choosing which calendars the widget shows, and using events as automation triggers beyond the device
values above.

## Capabilities

### New Capabilities

- `integrations/caldav`: signing in to a CalDAV account, discovering calendars, the values of a calendar
  device and the events resource.
- `platform/calendar-capabilities`: the calendar device class and the semantic types of a calendar's
  values.
- `frontend/calendar-widget`: the agenda on the dashboard.

### Modified Capabilities

None.

## Impact

- **New project** `src/Vidar.Communication.CalDav` with tests in `tests/Vidar.Communication.CalDav.Tests`,
  following the integration onboarding convention; Akka port 4072; a service in `docker-compose.yml`.
- **Core**: the calendar device class and capability types.
- **Host**: no code change; the existing device resource relay and plugin manifest are used as they are.
- **Frontend**: one widget on the dashboard and a small data hook. Depends on the dashboard screen of
  `energy-dashboard`.
- **Dependency**: an iCalendar parser with recurrence expansion (Ical.Net), to be confirmed against its
  current documentation when implementing.
- The account password is stored in the plugin's settings as a secret field, as other integrations store
  theirs.
