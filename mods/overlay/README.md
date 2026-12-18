# In-Game Overlay (`overlay`)

Dual-side Dear ImGui + ImPlot in-game overlay and shared **Mod-Tab Hub** for LocalExile, powered by **LocalExile-ClientExtender (LECE) 1.5.0+** on DirectX 12 (Windows) and Vulkan (Linux/Proton).

Unmodified clients receive zero custom overlay packets and can still run `/overlay` in chat for a quick area/position summary.

The connection notification identifies the running LocalExile Gateway. Open **Status** for the server build,
network mode observed by the server, PoE build, LECE SDK and overlay version. Packaged releases show their
version. A playtest launcher can supply the revision and local changes. An unstamped local build shows
`development build`. Network mode stays unconfirmed until the server observes a mode-specific message.
Status hides the network mode row until it receives a sync update that includes the mode. Older server
overlays omit this field.

## Hotkeys

- **`Insert`** — Toggle overlay window open/closed (game input pauses only when the overlay wants mouse/keyboard; held keys always release cleanly)
- **`Home`** — Capture snapshot bundle (`snapshots/<timestamp>/screen.png`, `state.txt`, `log.txt`)
- **`Ctrl+P`** — Quick page/command palette
- **`Ctrl+F`** — Focus active page filter box
- **`Ctrl+PageUp` / `Ctrl+PageDown`** — Cycle sidebar pages
- **`Escape`** — Close palette or cancel hotkey capture

## Pages

- **PLAY:** `Status`, `Player` (`Overview`, `Stats` with 3 s change highlights, `Quest Flags`), `Entities`
- **MODS:** Shared Mod-Tab Hub — any LECE 1.5.0+ mod calling `context.Game.Overlay.RegisterTab(...)` shows up here automatically without referencing this mod
- **DEBUG:** `Console` (history Up/Down, Tab completion), `Help` (searchable auto-generated forms from `Program.CommandUsages()`, including `gm-commands`), `World / Travel`, `Character`, `Minimap` (chunked compressed server walkable grid, drag pan, wheel zoom, right-click teleport)
- **RESEARCH:** `Sync` (client vs server position drift chart), `Timing` (frame ms, server tick ms, pkt/s chart), `Packets` (S→C opcode counters + notes saved to `packet_notes.tsv`), `Capture checklist` (built-in sample + `checklists/*.json`, bindable pass-through hotkeys, `markers.jsonl`, compact click-through HUD strip while overlay is hidden)
- **Footer:** `Log` (merged native + managed ring), `Settings` (auto/manual UI scale, opaque background toggle, persisted to `overlay-settings.json` and `imgui.ini`)

## Server Permissions (`settings.json`)

Edit through Waypoint or `data/mods/overlay.json`:

- `allowGmActions` (default `true`)
- `allowWorldTravel` (default `true`)
- `allowCharacterEdits` (default `true`)
- `allowMinimapTeleport` (default `true`)
- `allowPacketCounters` (default `true`)
- `syncIntervalMs` (`50..5000`, default `200`)
- `allowedAccounts` (optional comma-separated allowlist; empty = all accounts for solo local play)

## Opt-In Loopback Playtest Control

This mod opens **no** sockets. When launching the client with `LECE_CTL_PORT=<port>`, LECE itself hosts an authenticated `127.0.0.1` JSON control server and delegates `results`, `packets`, `drift`, `navigate`, and `cmd` actions to this mod via `IOverlayService.RegisterControlAction`.

- POST `/action/cmd` with `{"command":"/overlay"}`. A queued command returns `{"queued":true,"requestId":1,"command":"/overlay","via":"overlay_bridge"}`. Match the ID in `/results` (latest 40 entries) for the server's `ok` result. A `chat_fallback` entry has `"status":"sent"` and `"ok":null` because chat provides no acknowledgement. A failed send returns `queued: false`. An area transfer can close the connection before a reply arrives.
- `/action/packets` requests fresh counters and returns the latest cached snapshot with `receivedUtc` and `ageMs`. Poll again for the asynchronous reply. Before the first snapshot, `available` is false and `ageMs` is null.
- `/action/drift` samples only after both positions stay still for 200 ms. Check `stationary` before interpreting the last sample. The history and peak reset on area changes or when posting `{"reset":true}`.
- The hidden checklist HUD defaults to off. Enable it in Settings or on the Checklist page.
