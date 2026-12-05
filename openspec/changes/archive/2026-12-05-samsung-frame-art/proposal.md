# Proposal

## Why

A Samsung The Frame shows pictures while it is "off", and choosing those pictures is the main thing its owner does with it. Vidar already holds a connection to the Frame's art channel but uses it only for the art-mode switch, so pictures can only be managed from Samsung's phone app. The TV's art channel can list, show, add and remove pictures; the device page should offer that.

## What Changes

- **Pictures on the device page of a Frame.** The Samsung card gets a picture section: thumbnails of the pictures stored on the TV, a mark on the one being shown, select to show another, upload a picture from the browser, delete an uploaded one. Other Samsung TVs show nothing new.
- **Shown picture as a capability.** A Frame gets the capability `art_picture`: its state is the id of the shown picture, a command with a picture id shows that picture. Automations can use it like any other capability.
- **Device resources (generic platform addition).** A plugin can serve named resources of one of its devices (read, add, remove; binary or JSON) through one host endpoint, `/api/devices/{id}/resources/{path}`. The host relays the request to the owning plugin and knows nothing about what a resource is. Cards get the address through the card toolkit. Used here for the picture list, thumbnails, upload and delete.

Out of scope: mattes, photo filters, slideshow settings, favourites, Samsung Art Store purchases, deleting pictures that were not uploaded by a user.

## Capabilities

### New Capabilities
- `platform/device-resources`: resources of a device served by its plugin through the host.
- `integrations/samsung-frame-art`: pictures of a Samsung The Frame.

### Modified Capabilities

None.

## Impact

- `src/Vidar.Core`: two new wire messages (`DeviceResourceRequest.v1`, `DeviceResourceResult.v1`) with golden samples; `PluginActorBase.OnDeviceResource`. Additive: no protocol version change.
- `src/Vidar.Host`: new `DeviceResourceController`; `PluginRegistryActor` answers a resource request for an absent plugin.
- `frontend`: `resourceUrl` in the card toolkit and the plugin SDK (additive, `apiVersion` stays 1).
- `src/Vidar.Communication.Samsung`: art content protocol, file transfer socket, device actor, capability, card.
- Docs: `docs/plugin-wire-contract.md`, `docs/plugin-ui.md`.
- All containers are rebuilt together as always.
