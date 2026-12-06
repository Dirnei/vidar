# Tasks

Commands: `dotnet test <project> -p:NuGetAudit=false` for .NET, `npm run build` in `frontend/`. The real lamp is the H60B0 at the address recorded in the user's device settings; restore its state (on/off, brightness, colour, the three lights) after every check that changes it.

## 1. Protocol verification

- [x] 1.1 Send `turn`, `brightness` and `colorwc` (colour and colour temperature) to the real H60B0 with a script and confirm each with `devStatus`; record the exact messages and answers in design.md
- [x] 1.2 Run the same `scan` and `devStatus` from inside a container on the compose network with `4002:4002/udp` published and confirm the answers arrive; if they do not, record it and switch design D2 to its fallback before continuing
- [x] 1.3 Read the rate-limit headers of a real cloud answer and activate one scene through `/device/control`; record the limit, the header names and the scene command's value shape in design.md and correct D7's numbers

## 2. Worker skeleton

- [x] 2.1 Create `src/Vidar.Communication.Govee` (csproj, `Program.cs` with `AddVidarPlugin("govee", defaultPort: 4071, ...)`, Dockerfile) and `tests/Vidar.Communication.Govee.Tests`, add both to `Vidar.slnx`; verify `dotnet build Vidar.slnx -p:NuGetAudit=false` succeeds
- [x] 2.2 Add service `vidar-comm-govee` to `docker-compose.yml` with the cluster environment and UDP port 4002 published (or the fallback from 1.2); verify `docker compose config` lists it
- [x] 2.3 `GoveeBridgeActor` with manifest (settings `apiKey` secret and `scanRanges`, actions "Add lamp by address" and "Refresh devices", device setting `host`); verify with a manifest test in the style of the Samsung worker's

## 3. Local protocol

- [x] 3.1 `GoveeLanMessages`: build `scan`, `devStatus`, `turn`, `brightness`, `colorwc`; parse scan and status answers, tolerating unknown fields; verify with unit tests built from the answers recorded in design.md
- [x] 3.2 `GoveeLanSocket`: one UDP socket on 4002 behind an interface, one status question at a time as in design D2, scan answers matched by their `ip` and `device` fields; a bind failure is reported, not thrown; verify with tests against a loopback fake lamp
- [x] 3.3 CIDR parsing and the address sweep (limit /22, pacing); verify with unit tests for valid, invalid and oversized ranges

## 4. Cloud client

- [x] 4.1 `GoveeCloudClient`: device list, state, control, scenes; maps HTTP 401 to "key rejected" and 429 to "limit reached"; verify with unit tests on a fake HTTP handler using the recorded answers
- [x] 4.2 `GoveeRequestBudget`: per-day counter, persisted, background stop at the threshold; verify with unit tests using a fake clock across midnight UTC

## 5. Devices

- [x] 5.1 `GoveeCapabilities`: descriptors from a model's cloud declaration (light, colour, colour temperature range, toggles except `dreamViewToggle`, scene and snapshot choices) and the local-only set when no declaration exists; verify with unit tests for the H60B0, H6199 and H6076 declarations
- [x] 5.2 `GoveeLampActor`: route per command (design D5), confirming poll, cloud retry, state mapping including colour versus colour-temperature mode, re-read after a cloud command, reachability; verify with actor tests using fake socket and cloud, including "third light switched on turns another off"
- [x] 5.3 Onboarding in the bridge: add by address, account discovery, search with address update, no duplicate device for a known id; verify with actor tests for each scenario of the spec's onboarding requirements
- [x] 5.4 Status detail and error states (key rejected, limit reached, socket bind failed); verify with actor tests

## 6. Integration check

- [x] 6.1 `dotnet test Vidar.slnx -p:NuGetAudit=false` and `npm run build` in `frontend/` are green
- [x] 6.2 Rebuild the full Docker stack; add the H60B0 by address without a key and verify on/off, brightness, colour and colour temperature from the device page, and that a change made in the Govee app shows up
- [x] 6.3 Save the API key and a scan range; verify the three account lamps are offered with their names, the H60B0 stays one device, its three lights switch and show the lamp's two-at-once behaviour, and a scene can be activated
- [x] 6.4 Stop the worker's internet access (or use an invalid key) and verify local control still works and the card states the account problem

## Workflow follow-up

- Hold the commit until the user confirms it works; then commit, archive and fast-forward master.
