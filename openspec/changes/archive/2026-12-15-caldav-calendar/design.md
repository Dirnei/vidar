# Design

## Context

- Integrations are workers built on `PluginActorBase` with a manifest; sign-in is a manifest action handled
  in `OnAction`, results are stored with `SaveSettings`, and found things are offered through discovery.
- The host relays named resources of a device to the owning integration
  (`/api/devices/{id}/resources/{**path}`, spec `platform/device-resources`) without knowing what they are.
  That is exactly the shape of "events of a calendar for a range", so no host change is needed.
- A list of events over time does not fit capability state. A handful of derived values does.
- The dashboard screen comes from `energy-dashboard`; its widgets appear when their data exists.

## Goals / Non-Goals

**Goals:**
- Any standards-following CalDAV server (Nextcloud, iCloud, Fastmail, Radicale, Synology) with a user name
  and password.
- No calendar knowledge in the host.
- Recurring events shown correctly, including moved and cancelled occurrences.

**Non-Goals:**
- Writing to calendars; OAuth-only providers (Google needs OAuth and is out of scope); several accounts;
  reminders; a widget configuration.

## Decisions

### 1. Native worker, no sidecar
CalDAV is HTTP with a few WebDAV methods (`PROPFIND`, `REPORT`); `HttpClient` covers it. Project
`Vidar.Communication.CalDav`, Akka port 4072 (4064 to 4071 are taken on master or on unmerged branches).

### 2. Discovery follows the standard chain
From the entered address: `PROPFIND` for `current-user-principal`, then `calendar-home-set`, then the
collections of the home set, keeping those whose `supported-calendar-component-set` contains `VEVENT`. If
the address is not a principal URL, `/.well-known/caldav` is tried first. The display name and
`calendar-color` (Apple extension, widely served) go into discovery metadata; the collection URL is the
native id. Discovery is repeated every hour so that new calendars are offered.

### 3. One calendar is one device
Device class `calendar`. Capabilities, all read-only:

| Key | Type | Unit |
|---|---|---|
| `event_active` | `calendar.event_active` | YesNo |
| `next_event` | `calendar.next_event` | Text |
| `next_start` | `calendar.next_start` | Text (ISO 8601 instant) |
| `events_today` | `calendar.events_today` | Number |

The colour is device metadata (`color`), not a capability: it does not change and nothing commands it.

Alternative considered: one device for the whole account. Rejected: rooms, automations and the widget's
key all work per calendar, and a device per calendar matches how the server models it.

### 4. The worker keeps a window of expanded events
Per calendar a child actor polls every five minutes with a `calendar-query` `REPORT` limited to the range
from the start of today to 31 days ahead, parses the returned iCalendar data and expands recurrences into
occurrences (Ical.Net; its current API is checked against its documentation when implementing). It keeps
the occurrences in memory, derives the four values from them, and re-derives `event_active` on a timer
set to the next start or end, so that the value flips on the minute without a poll.

`ctag` is read first when the server offers it; an unchanged `ctag` skips the `REPORT`.

Time zones: timed events are converted to UTC instants using the event's `TZID`; all-day events stay
dates. "Today" for `events_today` uses the worker's configured time zone (`TZ` environment variable of the
container, as elsewhere in the stack).

### 5. Events are a device resource
`GET /api/devices/{id}/resources/events?from=<ISO>&to=<ISO>` answers from the in-memory window:
```json
[{ "id": "uid#2026-12-08T09:00:00Z", "title": "…", "start": "2026-12-08T08:00:00Z",
   "end": "2026-12-08T11:00:00Z", "allDay": false, "location": "…" }]
```
All-day events carry `"start": "2026-12-09"`, `"end": "2026-12-10"` (exclusive) and `"allDay": true`. A
range outside the window is read from the server on demand; more than 31 days is refused with 400. If the
relay does not pass the query string to the integration (to be checked in `DeviceResourceController`),
the range is carried in the path instead: `events/<from>/<to>`. Checked (task 3.1): the relay passes only the path, `DeviceResourceRequest` carries no query string, so the path form `GET /api/devices/{id}/resources/events/<from>/<to>` (both ISO 8601 instants) is the one implemented.

### 6. Accounts and credentials
Accounts are plugin-owned settings: one key `accounts` holding a JSON array of `{ id, server, username,
password }`. The host redacts the nested passwords as it does for other integrations' account lists. The
single account of the first version (`server` / `username` / `password`) is still read and is replaced by
`accounts` on the next change.

The manifest is rebuilt from the stored accounts and re-announced when they change: "Add account" with
three required inputs, and per account "Edit <account>" (address and user name as default values, password
optional: empty keeps the stored one) and "Remove <account>". No frontend change is needed; the generic
action dialog shows default values already.

- Why per-account actions instead of one action with an account picker: the edit form can open filled in,
  which a picker followed by a step cannot do, and an account is one click away.
- A discovered calendar carries its account's id as metadata, which becomes a device setting on accept, so
  a restart knows which credentials read it. A calendar without it is read with the first account on its
  server.
- Adding an account whose server and user name are stored already updates that account.

Basic authentication over HTTPS; plain HTTP is accepted only for private addresses and the action says so.
A server that answers 401 with a Digest challenge (all-inkl) gets the Digest answer (MD5 or SHA-256,
`qop=auth` or none); the challenge is kept per server and user and answered up front afterwards. A 401
that is no new challenge puts the account into the degraded state with a status line and keeps the cached
window.

### 7. The widget
`dashboard/CalendarWidget.tsx` with `data/useAgenda.ts`: finds devices of class `calendar`, reads each
one's `events` resource for the three local days, merges and groups them (`dashboard/agenda.ts`, pure and
unit-tested: grouping by local day, ordering, all-day placement, past and running flags). It reloads on a
state change of a calendar device and every ten minutes, and re-evaluates past and running once a minute.
Colours: the device's `color` metadata, or one of six fixed colours chosen by a hash of the device id.

## Risks / Trade-offs

- **Server differences** (iCloud's redirecting principal URLs, servers without `ctag`) → the chain follows
  redirects and treats `ctag` as optional; verified live against the owner's server, others on report.
- **Recurrence edge cases** (exceptions, time zone changes) → left to the library; unit tests cover a
  weekly event, a moved occurrence, a cancelled occurrence and an all-day series.
- **Memory** → 31 days of occurrences per calendar is small; no persistence, the window is rebuilt at start.
- **App passwords** → many providers require one; the action's description says so.
- **Depends on `energy-dashboard` for the screen** → the worker and its values are useful and testable on
  their own; the widget is the last task group.

### 7. Writing events
The events resource takes writes next to reads: `POST events` adds, `POST events/<id>` changes and
`DELETE events/<id>` removes, `<id>` being the event's id as base64url (it may hold any character). The
host's resource relay already carries POST and DELETE with a body.

- A new event is a resource of its own, `<uid>.ics`, put with `If-None-Match: *`. An existing one is found
  by a calendar-query for its UID (its address on the server is not known from the id), and put or deleted
  with `If-Match` on the version found; a 412 is reported as "changed elsewhere".
- A change edits the iCalendar text line by line instead of rebuilding it: only SUMMARY, DTSTART, DTEND
  (and DURATION), LOCATION, DESCRIPTION, DTSTAMP, LAST-MODIFIED and SEQUENCE of the event itself are
  replaced, so reminders, attendees and vendor properties survive. Timed events are written as UTC
  instants, all-day events as dates.
- Events that repeat are not changed here: "this one or all of them" needs exception handling that
  belongs to a calendar app. They can be removed, which removes the whole series.
- After a write the actor reads its window again before answering, so the page's reload shows the result.

The page is a built-in card chosen by the `calendar.` capability types (`cards/registry.ts`), like the
vacuum card. It reads six weeks in two requests (the resource answers at most 31 days).
