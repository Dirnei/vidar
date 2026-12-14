# frontend/value-controls Specification

## Purpose

One control for every adjustable value: the card itself is the slider. It is easy to hit on a touch screen, never moves the layout, and is honest about the difference between what was asked for and what the device reports.

## Requirements

### Requirement: The card is the slider

A device card for an adjustable value (brightness, cover position, volume) SHALL act as the slider over its whole area: dragging along the card SHALL change the value, and the card's fill SHALL show the value. There SHALL be no separate slider element inside the card. The drag SHALL be relative to where it starts, so the value never jumps to the pointer.

#### Scenario: Dimming a light from its card

- **WHEN** the user drags sideways anywhere on a light's card
- **THEN** the brightness follows the drag, starting from its current value

#### Scenario: Device that is off

- **WHEN** the user drags on the card of a device that is off
- **THEN** no value changes

### Requirement: A tap switches, a drag adjusts

A tap on a device card SHALL switch the device on or off. A drag SHALL adjust and SHALL NOT switch. A horizontal card SHALL let vertical swipes scroll the page.

#### Scenario: Tap

- **WHEN** the user taps a light's card without moving
- **THEN** the light toggles and its value is unchanged

#### Scenario: Scrolling over cards

- **WHEN** the user swipes vertically across a column of device cards on a phone
- **THEN** the page scrolls and no value changes

### Requirement: A room control zone slides only after a hold

A zone of the room control SHALL become a slider only after it has been held for a short moment. A quick tap SHALL run the zone's tap action without showing the slider state. A swipe that starts without a hold SHALL neither slide nor tap, and SHALL scroll the page. A hold released without dragging SHALL do nothing.

#### Scenario: Quick tap

- **WHEN** the user taps the lights zone
- **THEN** the next scene is activated and the zone never shows the slider state

#### Scenario: Hold then drag

- **WHEN** the user holds the blinds zone and then drags up
- **THEN** the zone shows the slider state and the value follows the drag

#### Scenario: Immediate swipe

- **WHEN** the user swipes across a zone without holding first
- **THEN** no value changes, no tap action runs, and the page scrolls

### Requirement: Values are sent on release only

While a value is being dragged, the control SHALL show the value under the finger and SHALL NOT send any command. Exactly one command with the final value SHALL be sent when the drag is released. A drag that is cancelled SHALL send nothing and restore the display.

#### Scenario: Slow drag across the range

- **WHEN** the user drags a cover's card from 0 % to 80 % over three seconds and releases
- **THEN** one command for 80 % is sent, at release

#### Scenario: Cancelled drag

- **WHEN** the system interrupts a drag before release
- **THEN** no command is sent and the control shows the previous value

### Requirement: Requested and reported value are shown separately

A control SHALL fill up to the value the device reports. From the moment a value is requested until the device reports it, the part between the reported and the requested value SHALL be shown in a dedicated "pending" colour used for nothing else, and the text SHALL show both values. When the device reports the requested value, the pending part SHALL disappear.

#### Scenario: Raising a blind

- **WHEN** the user requests 80 % on a cover that reports 40 %
- **THEN** the fill shows 40 %, the range from 40 % to 80 % is shown in the pending colour, the text reads "40% → 80%", and the pending range shrinks as the cover reports progress

#### Scenario: Lowering a value

- **WHEN** the user requests 20 % on a device that reports 60 %
- **THEN** the normal fill ends at 20 % and the range from 20 % to 60 % is shown in the pending colour until the device reports 20 %

### Requirement: A pending value does not stay forever

A requested value that the device rejects SHALL be dropped at once with the rejection reason shown. A requested value the device does not reach within a bounded time SHALL be dropped, after which the control shows the reported value only.

#### Scenario: Command rejected

- **WHEN** the platform rejects a command
- **THEN** the pending range disappears and the reason is shown on the control

#### Scenario: Device never arrives

- **WHEN** a cover does not report the requested position within the time limit
- **THEN** the pending range disappears and the control shows the position the cover reports

### Requirement: Cards never change size with state

A card, tile or zone SHALL have the same size in every state: on, off, pending, pressed, dragging and unreachable. State SHALL be shown inside the constant box by colour, fill or content, never by growing, shrinking or scaling.

#### Scenario: Switching a light on

- **WHEN** a light's card changes from off to on
- **THEN** the card and its neighbours do not move or resize

#### Scenario: Holding a zone

- **WHEN** the user holds a zone of the room control
- **THEN** the zone's content changes to the value and its outline does not move

### Requirement: Value controls work without a pointer

Every value control SHALL be reachable by keyboard focus, SHALL switch with Enter or Space, SHALL adjust with the arrow keys, and SHALL expose its name and value to assistive technology.

#### Scenario: Keyboard

- **WHEN** a light's card has focus and the user presses the right arrow
- **THEN** the brightness is raised by one step and sent
