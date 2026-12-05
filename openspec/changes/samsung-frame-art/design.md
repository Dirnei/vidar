# Design

## Context

`SamsungTvDeviceActor` holds a WebSocket to the Frame's art channel (`com.samsung.art-app`) and uses it for `get_artmode_status` / `set_artmode_status` only. The host is vendor-neutral: it relays capability commands, manifest actions, snapshots and UI assets to plugins and knows no integration by name. Remoting frames are limited to 4 MB and wire messages are JSON, so a `byte[]` travels as base64 (4/3 of its size).

## What the TV does (verified on a 2023 32" Frame, art API `5.0.0.0`)

Request envelope: `{"method":"ms.channel.emit","params":{"event":"art_app_request","to":"host","data":"<JSON string>"}}`; the inner JSON carries `request`, `id` and `request_id` (same uuid). Answers are `d2d_service_message` events whose `data` is a JSON string with `event` and, for answers, `request_id`.

| Request | Sent | Answered |
| --- | --- | --- |
| `get_content_list` | `category: null` | `content_list`: JSON string, array of `content_id`, `category_id`, `matte_id`, `portrait_matte_id`, `width`, `height`, `image_date`, `content_type` (`mobile`, `preinstall`, `server`). 25 entries for 14 pictures: the same `content_id` is listed once per category (`MY-C0002` my photos, `MY-C0004` favourites, `MY-C0008` recent). |
| `get_current_artwork` | | `content_id`, `category_id`, `matte_id`, `portrait_matte_id`, `content_type` |
| `select_image` | `content_id`, `category_id: null`, `show: true` | event `select_image` with `content_id`, `is_shown: "Yes"`; then a push `image_selected` (no `request_id`) to every client |
| `get_thumbnail_list` | `content_id_list: [{content_id}]`, `conn_info: {d2d_mode:"socket", connection_id:<random>, id:<uuid>}` | `conn_info` (JSON string) with `ip`, `port` (string), `key`, `secured: true` |
| `get_thumbnail` | as the Python library does for older APIs | no answer at all on this TV; not used |
| `send_image` | `file_type: "jpg"`, `file_size`, `image_date` (`yyyy:MM:dd HH:mm:ss`), `matte_id: "none"`, `portrait_matte_id: "none"`, `conn_info` as above | event `ready_to_use` with `conn_info`; after the transfer an event `send_image` **with our `request_id`** and the new `content_id`, then a push `image_added` |
| `delete_image_list` | `content_id_list: [{content_id}]` | push `image_deleted`, then event `delete_image_list` with `request_id` and `content_id_list` (JSON string) |

File socket (thumbnails and upload): TCP to the announced port, TLS 1.2 (`ECDHE-RSA-AES256-GCM-SHA384`, self-signed "Content Sharing Service Cert"). Each file is a 4-byte big-endian header length, a JSON header, then the bytes.

- Thumbnails, TV → client: header `{fileID, fileType, fileLength, num, total, ...}` with `num`, `total` and `fileLength` as **strings**. One request for several ids delivers them over one socket in about 2 s; a thumbnail is a JPEG of 30–80 kB. A picture the TV has no thumbnail for is skipped without notice (`total` still counts it), so the reader must also stop at end of stream.
- Upload, client → TV: header `{num:0,total:1,fileLength,fileName:"image",fileType:"jpg",secKey:<key from conn_info>,version:"0.0.1"}`. A 47 kB 1920x1080 JPEG was stored as `MY_F0013`; the shown picture did not change.

Differences from the Python library `samsung-tv-ws-api`: `get_thumbnail` is unanswered; the upload is confirmed by a correlated `send_image` event, not only by the uncorrelated `image_added`; the TV closes the TLS handshake of the file socket when the client hello has no server name (seen with .NET on Windows; OpenSSL without a server name is accepted), so a fixed server name is always sent.

## Decisions

### D1 Device resources: one generic relay for what capabilities cannot carry

Thumbnails are binary and per picture, an upload is a binary request body, and both need an answer. Existing mechanisms do not fit: a capability state update is stored and written to history on every report (no place for images or a volatile list); the snapshot endpoint has no parameter besides the device; a manifest action takes string values only, must be declared as a user-visible action and is addressed to the plugin, not a device.

Added, usable by any plugin:

- Wire: `DeviceResourceRequest(NativeId, Method, Path, Body?, ContentType?)` → `DeviceResourceResult(Status, Body?, ContentType?, Message?, MaxAgeSeconds = 0)`. `Method` is `GET`, `POST` or `DELETE`. `Status` is an HTTP status the host passes on.
- `PluginActorBase.OnDeviceResource` (default: 404). `PluginRegistryActor` answers 503 when the plugin is not registered.
- Host: `GET|POST|DELETE /api/devices/{id}/resources/{**path}` (`DeviceResourceController`). Unknown device 404; request body over 2 MB 413 (2 MB is 2.7 MB as base64, inside the 4 MB frame); no answer within 60 s 504. A body is returned with its content type, otherwise `Message` as text. `Cache-Control` is `private, max-age=N` when the plugin sets `MaxAgeSeconds`, else `no-store`. The query string is not forwarded (a card may use it as a cache key).
- Card toolkit: `ctx.host.resourceUrl(deviceId, path)`, also exported by the plugin SDK. Additive, `apiVersion` stays 1.

No protocol version change: adding a message is additive and all containers are deployed together.

### D2 What is state and what is a resource

- Capability `art_picture` (Frame only, text, commandable, type `media.art_picture`): state is the shown `content_id`, reported when it changes (asked on every poll, and taken from `image_selected` pushes); a command selects and shows that picture. This is the part automations care about.
- Resources of the device (not stored, not in history):
  - `GET art/pictures` → `{ "current": id, "width": w, "height": h, "pictures": [{ "id", "width", "height", "date", "uploaded", "favourite" }] }`, asked from the TV on each request, one entry per `content_id` (categories merged; `uploaded` = id starts with `MY_F`; `favourite` = listed in `MY-C0004`). `width`/`height` at the top are the panel resolution from the TV's REST device info.
  - `GET art/thumbnails/{id}` → JPEG, cacheable for a day.
  - `POST art/pictures` with a JPEG or PNG body → 201 `{ "id" }`.
  - `DELETE art/pictures/{id}` → 204; 403 unless `uploaded`.
- Art channel closed or TV not a Frame: 503 / 404 with a message.

### D3 A picture library actor under the device actor

The art socket and its on/off handling stay in `SamsungTvDeviceActor` as they are. Pictures are a child actor, `SamsungArtLibraryActor`, which the device actor hands the open channel (`ISamsungArtChannel`, implemented by `SamsungRemoteClient`), every frame arriving on it, a tick per poll, the panel resolution, the `art_picture` command and the device's resource requests (only when the TV is a Frame; otherwise 404). A separate actor keeps the existing behaviour untouched and is testable with a stand-in channel and file transfer. `SamsungArtContent` is the pure protocol part (request frames, answers parsed into typed events), `SamsungArtTransfer` the file socket, with the stream framing separate from the socket so it is unit-tested.

- Requests that expect an answer are kept by request id with the asker's `IActorRef` and one timer each; an `error` event answers 502, the timeout 504, a closed channel 503.
- The shown picture is reported when it changes and again every 30 polls: every state report is stored and written to history, so it is not repeated on each poll.
- Thumbnails are cached in memory per `content_id`. When a picture list arrives, the missing thumbnails are fetched in one request; a request for a thumbnail not yet cached waits for that fetch. A failed transfer is asked again once before the waiters are told. Ids the TV delivered nothing for answer 404 until the list changes. The cache is pruned to the listed ids.
- One upload at a time (409 otherwise). The file socket connects to the configured host, never to an address from an answer; only the port and key are taken from `conn_info`.
- Socket work runs detached and returns as messages (`PipeTo`); `Sender` is captured before any asynchronous step. `SamsungRemoteClient.SendAsync` now serializes sends, because the channel has several askers and a WebSocket allows one send at a time.

### D4 The card

A "Pictures" section under the header of the Samsung card, shown when the device has `art_picture`: a grid of 16:9 thumbnails, the shown one outlined in the art-mode teal, click to show, a delete control on uploaded ones (with confirmation), an upload tile. The browser scales a chosen image down to fit the panel resolution and encodes it as JPEG (quality lowered until it is under 1.8 MB) before sending. The list is fetched on mount, after own changes and when `art_picture` names a picture the list does not contain (added elsewhere). The mark follows the `art_picture` state; a clicked picture is marked at once until the TV reports.

## Verified with the plugin's own classes

`SamsungArtLibraryActor` and `SamsungArtTransfer` were run against the Frame from a script (real art channel, real file socket): list 14 pictures in 0.3 s; 13 thumbnails (606 kB) in 2.7 s in one request, none for the art-store picture `SAM-S1110871` (404); upload 201 in 3.4 s with the socket closed right after the last byte; the upload listed and its thumbnail served; select and restore reported through `art_picture`; delete 204 in 0.1 s; deleting `SAM-F0222` refused locally with 403. One thumbnail socket was closed by the TV during the TLS handshake right after an upload; the next request worked, hence the single retry.

## Risks

- The file socket's TLS behaviour was verified from Windows (.NET/SChannel) and with OpenSSL; the worker runs on Linux (.NET/OpenSSL). Covered by the live check.
- Selecting a picture while the TV shows TV content uses `show: true`, which switches to art mode. Intended ("show this picture").
