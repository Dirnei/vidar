# integrations/caldav Specification

## Purpose

Connects CalDAV accounts to Vidar: their calendars become devices with a few live values, and their
events can be read for a time range, so that screens and automations can use what is in the calendar.

## Requirements

### Requirement: Adding a CalDAV account
The integration SHALL offer an action that takes a server address, a user name and a password, checks them
against the server, and stores them as an account. Any number of accounts SHALL be stored next to each
other. Passwords SHALL be stored as secrets and never returned to the frontend.

#### Scenario: Correct sign-in
- **WHEN** the user enters a reachable server address and valid credentials
- **THEN** the action succeeds, names the account and lists the calendars it found

#### Scenario: Wrong password
- **WHEN** the server rejects the credentials
- **THEN** the action fails, says that the sign-in was rejected, and stores nothing

#### Scenario: Not a CalDAV server
- **WHEN** the address answers but offers no calendars
- **THEN** the action fails and says that no calendars were found at that address

#### Scenario: A second account
- **WHEN** an account is stored and the user adds another one
- **THEN** both are stored, the calendars of both are offered, and the application card says how many
  accounts and calendars there are

#### Scenario: The same account again
- **WHEN** the user adds an account whose server and user name are stored already
- **THEN** that account is updated with what was entered and no second one is created

### Requirement: Editing and removing an account
For every stored account the integration SHALL offer an action to edit it and an action to remove it, both
named after the account. The edit form SHALL open with the stored server address and user name; a password
left empty SHALL keep the stored one. Edited data SHALL be checked against the server before it replaces
what is stored.

#### Scenario: Changing the password
- **WHEN** the user edits an account and enters a new password
- **THEN** the account is checked with it and, if the server accepts it, read with it from then on

#### Scenario: Changing the address without retyping the password
- **WHEN** the user edits an account's server address or user name and leaves the password empty
- **THEN** the new data is checked with the stored password and stored if the server accepts it

#### Scenario: Rejected edit
- **WHEN** the server rejects the edited data
- **THEN** the action fails and the account stays as it was

#### Scenario: Removing an account
- **WHEN** the user removes an account
- **THEN** it is forgotten, its calendars are no longer read, and the answer says how many of its
  calendars are still devices

### Requirement: Calendars are read with their own account
Each calendar SHALL be read with the credentials of the account it was offered by, also after a restart.

#### Scenario: Two accounts on different servers
- **WHEN** calendars of two accounts are devices
- **THEN** each is read with its own account's credentials

### Requirement: Basic and Digest authentication
The integration SHALL sign in with HTTP Basic authentication and SHALL answer a server that asks for HTTP
Digest authentication instead.

#### Scenario: Server that only accepts Digest
- **WHEN** the server answers a request with a Digest challenge
- **THEN** the request is repeated with the Digest answer and later requests answer the challenge up front

### Requirement: Calendars are discovered as devices
For every stored account the integration SHALL offer each calendar of the account as a discovered
device, named as on the server and carrying the calendar's colour when the server provides one. Calendars
that hold no events (task lists, address books) SHALL NOT be offered.

#### Scenario: Three calendars
- **WHEN** the account has three event calendars and one task list
- **THEN** three devices are offered in Setup

#### Scenario: A calendar is added on the server later
- **WHEN** a new calendar appears in the account
- **THEN** it is offered in Setup without signing in again

### Requirement: A calendar device reports what is on
An accepted calendar SHALL report whether an event is running now, the title and start of its next event,
and the number of its events today. The values SHALL follow the calendar within ten minutes of a change on
the server, and the "running now" value SHALL change at the minute an event starts or ends.

#### Scenario: An event starts
- **WHEN** an event of the calendar starts at 14:00
- **THEN** from 14:00 the device reports that an event is running

#### Scenario: Nothing ahead
- **WHEN** the calendar has no event in the next fourteen days
- **THEN** the next-event values are empty

#### Scenario: All-day event
- **WHEN** today's only event is an all-day event
- **THEN** it counts as one event today and does not make the device report "running now"

### Requirement: Events can be read for a time range
The integration SHALL serve, per calendar, the events that overlap a requested time range of at most 31
days as a list with, for each event, an identifier, title, start, end, whether it is all-day, and its
place when it has one. A recurring event SHALL appear once per occurrence in the range. Timed events SHALL
be given as instants; all-day events SHALL be given as calendar dates without a time zone.

#### Scenario: A weekly event
- **WHEN** a range of seven days is requested and the calendar holds an event repeating every Monday
- **THEN** the list contains one occurrence of it

#### Scenario: An occurrence was moved or cancelled
- **WHEN** one occurrence of a recurring event was moved to another time or deleted
- **THEN** the list shows it at its new time, or not at all

#### Scenario: Range too long
- **WHEN** a range of more than 31 days is requested
- **THEN** the request is refused as invalid

### Requirement: Events can be added, changed and removed
The events resource of a calendar SHALL accept a new event, a change to an event and the removal of an
event, and SHALL write them to the server. A write SHALL be answered only after the calendar was read
again, so that the next read shows it. A change SHALL keep everything of the event that was not entered
(reminders, attendees, a provider's own properties). A write SHALL name the version it replaces, so that a
change made elsewhere in the meantime is not lost.

#### Scenario: Adding an event
- **WHEN** a title, a start and an end are sent to the events resource
- **THEN** the event is stored on the server and is part of the next read of its day

#### Scenario: Changing an event
- **WHEN** new values are sent for an existing event
- **THEN** the event on the server has the new title, times, place and notes and still has its reminders

#### Scenario: Removing an event
- **WHEN** an event is removed
- **THEN** it is gone from the server and from the calendar's values

#### Scenario: Event that repeats
- **WHEN** a change is sent for an event that repeats
- **THEN** it is refused with the hint to change it in the calendar app
- **AND WHEN** it is removed
- **THEN** it is removed with all its repetitions

#### Scenario: Changed elsewhere in the meantime
- **WHEN** the event on the server is no longer the version that was read
- **THEN** the write is refused and says so

#### Scenario: Calendar that may not be written
- **WHEN** the server does not allow changes to the calendar
- **THEN** the write is refused and says so

### Requirement: Server problems are visible and do not lose state
While the server cannot be reached or rejects the stored credentials, the integration SHALL report itself
as degraded with the reason, mark its calendars unreachable, and keep retrying. It SHALL serve the events
it last read until the server answers again.

#### Scenario: Password changed on the server
- **WHEN** the server starts rejecting the stored credentials
- **THEN** the application card says that the sign-in is no longer accepted, names the account when there are several, and points to
  editing it

#### Scenario: Server back
- **WHEN** the server answers again
- **THEN** the calendars become reachable and their values update without a restart
