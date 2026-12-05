# Tasks

Commands: `dotnet test <project> -p:NuGetAudit=false`, `npm run build` in `frontend/` and in `src/Vidar.Communication.Samsung/ui/`.

## 1. Protocol verification

- [x] 1.1 Verify list, current, select, thumbnails, upload and delete against the real Frame with a script and record the answers in design.md; delete the test picture and restore the shown picture

## 2. Device resources (platform)

- [x] 2.1 Add `DeviceResourceRequest` / `DeviceResourceResult` (design D1) with manifest entries and golden samples, and `PluginActorBase.OnDeviceResource` answering 404 by default; verify with `tests/Vidar.Core.Tests`
- [x] 2.2 `PluginRegistryActor` answers 503 for an unregistered plugin; add `DeviceResourceController` (GET, POST, DELETE; 404 unknown device, 413 over 2 MB, 504 timeout, cache header); verify with new `DeviceResourceControllerTests` and `tests/Vidar.Host.Tests`
- [x] 2.3 Add `resourceUrl` to the card toolkit, the contract and the plugin SDK; verify with `npm run build` in `frontend/`
- [x] 2.4 Document the messages in `docs/plugin-wire-contract.md` and the endpoint and toolkit function in `docs/plugin-ui.md`

## 3. Samsung plugin

- [x] 3.1 `SamsungArtContent`: request frames and parsing of art-channel answers (content list merged per picture, current, select, connection info, upload and delete answers, errors); verify with unit tests built from the recorded answers
- [x] 3.2 `SamsungArtTransfer`: file-socket framing (read files until `total` or end of stream, write one file) and the TLS socket with a server name; verify the framing with unit tests on memory streams
- [x] 3.3 Capability `art_picture` on Frames only and its command; resolution from the REST device info; verify with `SamsungCapabilitiesTests`, `SamsungArtLibraryActorTests`, `SamsungRestClientTests`
- [x] 3.4 `SamsungArtLibraryActor` (child of the device actor): shown picture polling and pushes, the four resources, thumbnail cache, pending requests with timeouts; device actor and bridge forward resource requests; verify with actor tests using a fake art channel and transfer, and that the existing art-mode tests still pass
- [x] 3.5 Verify the plugin's own classes against the real Frame with a script: list, thumbnails, upload, select, restore, delete; record deviations in design.md

## 4. Card

- [x] 4.1 Picture section in `ui/card.tsx` (design D4) with browser-side resize; verify with `npm run build` and `npm run typecheck` in `ui/`, and that the worker's tests pass without `ui/dist/card.js`

## 5. Integration check

- [x] 5.1 `dotnet test Vidar.slnx -p:NuGetAudit=false` and `npm run build` in `frontend/` are green
- [x] 5.2 Full Docker stack live check: on the Frame's device page the pictures appear with thumbnails and the shown one is marked; select, upload and delete work; a non-Frame Samsung TV shows no picture section; worker and host logs show no errors
