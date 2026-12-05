# integrations/samsung-frame-art Specification

## Purpose

Lets the owner of a Samsung The Frame see and manage the pictures the TV shows in art mode from the TV's device page.

## Requirements

### Requirement: The pictures on a Frame are shown with thumbnails

The device page of a Frame SHALL list the pictures stored on the TV, each once, with a thumbnail, and SHALL mark the picture the TV is showing. A Samsung TV that is not a Frame SHALL show no picture section and offer no picture capability.

#### Scenario: Frame with pictures

- **WHEN** the device page of a Frame is opened while the TV is reachable
- **THEN** every picture on the TV appears once with its thumbnail and the shown picture is marked

#### Scenario: Not a Frame

- **WHEN** the device page of a Samsung TV without art mode is opened
- **THEN** no picture section appears

#### Scenario: TV not reachable

- **WHEN** the pictures cannot be read from the TV
- **THEN** the section says so and the rest of the card keeps working

### Requirement: A picture can be selected to be shown

The integration SHALL expose the shown picture as a capability whose state is the picture's id and which accepts a picture id as a command. Selecting a picture on the device page SHALL show it on the TV, and the mark SHALL follow what the TV reports, including changes made elsewhere.

#### Scenario: Select on the page

- **WHEN** the user selects another picture
- **THEN** the TV shows it and it becomes the marked picture

#### Scenario: Changed on the TV

- **WHEN** the shown picture changes by other means
- **THEN** the capability state and the mark follow

### Requirement: A picture can be uploaded from the browser

The device page SHALL let the user choose an image file, SHALL reduce it to the TV's resolution before sending, and SHALL add it to the TV's pictures. The user SHALL see whether the upload succeeded.

#### Scenario: Upload

- **WHEN** the user uploads an image
- **THEN** it appears in the picture list and the shown picture does not change

#### Scenario: Not an image

- **WHEN** the data sent is neither a JPEG nor a PNG
- **THEN** it is refused and nothing is sent to the TV

### Requirement: An uploaded picture can be deleted

The device page SHALL offer deletion for pictures that were uploaded by a user, after confirmation, and SHALL NOT offer or perform deletion of any other picture.

#### Scenario: Delete an uploaded picture

- **WHEN** the user deletes an uploaded picture and confirms
- **THEN** it is removed from the TV and from the list

#### Scenario: Picture that was not uploaded

- **WHEN** deletion of a preinstalled or store picture is requested
- **THEN** it is refused and the TV is not asked
