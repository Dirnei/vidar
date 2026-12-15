# frontend/calendar-widget Specification

## Purpose

The agenda on the dashboard: the events of the next days across all calendars, readable in passing.

## Requirements

### Requirement: The dashboard shows an agenda of the next three days
With at least one calendar device present, the dashboard SHALL show a Calendar widget listing the events
of today and the two following days from all calendars, grouped by day and ordered by start, with all-day
events of a day after its timed events. Each event SHALL show its start and, when it has one, its end, its
title, its place when it has one, and a bar in its calendar's colour. A day without events SHALL be listed
as free.

#### Scenario: Events from two calendars
- **WHEN** two calendars each have an event tomorrow
- **THEN** both are listed under Tomorrow in order of their start, each with its calendar's colour

#### Scenario: No calendar
- **WHEN** no calendar device exists
- **THEN** the dashboard has no Calendar widget

#### Scenario: A free day
- **WHEN** there is no event tomorrow
- **THEN** Tomorrow is listed with the note that nothing is planned

### Requirement: Today reads at a glance
Events of today that have ended SHALL be dimmed, and an event that is running SHALL be highlighted. The
widget SHALL keep this current as time passes, without a reload.

#### Scenario: An event ends
- **WHEN** a running event's end time passes while the dashboard is open
- **THEN** the event becomes dimmed within a minute

### Requirement: Calendars are told apart by colour and named
The widget SHALL name each calendar next to its colour in a key. A calendar without a colour from its
server SHALL get one from a fixed set, stable for that calendar.

#### Scenario: Server gives no colour
- **WHEN** a calendar has no colour
- **THEN** it is shown in a colour that is the same every time the dashboard is opened

### Requirement: The agenda follows the calendars
The widget SHALL reload its events when a calendar's values change and at least every ten minutes, and
SHALL say so when a calendar is unreachable while still showing what was last read.

#### Scenario: A new event is added on the phone
- **WHEN** an event for today is added to a calendar elsewhere
- **THEN** it appears on the dashboard within ten minutes

#### Scenario: Calendar unreachable
- **WHEN** a calendar is unreachable
- **THEN** the widget notes that the calendar may be out of date

### Requirement: The agenda works on a phone
On a narrow screen the Calendar widget SHALL take the full width below the other dashboard widgets, and
long titles SHALL be cut off with an ellipsis instead of widening the page.

#### Scenario: Long title
- **WHEN** an event has a title longer than the widget is wide
- **THEN** the title is shortened with an ellipsis

### Requirement: A calendar device's page is a calendar
The page of a device with calendar capabilities SHALL show a month with its days' events, the events of
the picked day, and a form to add, change and delete events. It SHALL depend only on the calendar
capability types and the events resource, not on the integration.

#### Scenario: Looking at a month
- **WHEN** the page of a calendar is opened
- **THEN** the current month is shown with today marked, each day in a box of the same size with its
  events, and today's events listed beside it

#### Scenario: Adding an event
- **WHEN** the user picks a day, chooses "New event", enters a title and saves
- **THEN** the event appears on that day

#### Scenario: Changing and deleting
- **WHEN** the user opens an event
- **THEN** its fields can be changed and saved, and the event can be deleted after confirming

#### Scenario: Event that repeats
- **WHEN** the user opens an event that repeats
- **THEN** its fields are shown but cannot be changed, and deleting says that every repetition goes

#### Scenario: Phone
- **WHEN** the page is shown at 390 px width
- **THEN** the month fits without horizontal scrolling and days with events carry a mark
