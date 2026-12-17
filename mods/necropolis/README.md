# Necropolis Craft & Coffins

Implements the core corpse-crafting mechanic from the Necropolis league for LocalExile.

Instead of visiting a separate graveyard instance, all coffin management and crafting take place inside a clean, PoE-styled 2D interface featuring a 64-plot Morgue Graveyard (with adjacency chains and live base/modifier previews) and an adaptive Coffin Locker grid with multi-layer tag filters. You can open the interface via `/necro_morgue`, by talking to **Undertaker Arimor** or clicking the **Necropolis Locker** in your Hideout, or through the compact coffin icon next to your Skill Bar in the Hideout.

With magnetic Auto-Collect enabled in the settings, Filled Coffins are automatically picked up within a configurable radius and deposited straight into your Coffin Locker with a brief HUD notification—so they never clutter your inventory like in the original league. *(Lantern of Arimoor and Allflame Embers are intentionally omitted to keep the focus on deterministic crafting.)*

> [!IMPORTANT]
> **Installing, enabling, or disabling this mod requires a server restart**, because it applies SQL migrations from `sql/updates/world/` when the server starts.

## Features

- **64-Plot Morgue Graveyard & Estimated Craft Result:** Place Filled Coffins into an interactive 14×7 graveyard grid (64 plots) with adjacency, row, and column effect chains, smart auto-bury clustering, live `Tier Rating` (`cuts up to T#`), `Active Craft Modifiers`, and on-demand Monte Carlo modifier odds via **Estimate Result**.
- **Drag-and-Drop with Live Adjacency Preview:** Drag coffins directly from the Morgue Craft locker sidebar onto graveyard plots with real-time highlights of affected neighbors/rows/columns and live green bonus calculations `(+N)` / `(+N%)`.
- **Quick Deposit ("Paint" Mode):** Select a coffin stack and hold Left Mouse Button while dragging across empty graveyard plots to rapidly bury one coffin per slot.
- **Adaptive Coffin Locker & Auto-Delete:** Full-width responsive grid with multi-layer filtering (search, corpse category, base tags, modifier types `All`/`More`/`Tier Rating`/`Scarcer`, and `More Tags` / `Reset Filters`), bulk deletion, and **Auto-Delete Filtered Coffins** with tag/sub-tag rules and minimum `iLvl` threshold.
- **Magnetic Auto-Collect:** Automatically collects dropped Filled Coffins within a configurable radius directly into your Coffin Locker and displays a customizable HUD toast (`+ Coffin Stored: ...`).
- **Instant Morgue Access & `Esc` Navigation:** Click the HUD coffin icon next to the skill bar to open Morgue Craft directly, and press `Esc` at any time to close modal windows cleanly and return focus to the game.
- **Hideout Integration:** Talk to **Undertaker Arimor** (`Visit Necropolis` / `View Necropolis Corpses`), click the **Necropolis Locker** hideout station, use the compact coffin widget next to the Skill Bar, or run `/necro_morgue`.
- **Reward Tray:** Persistent crafted item output supporting Fractured, Split, Mirrored, and Additional Copy outcomes.
- **Account & League Isolation:** All Morgue graveyard layouts, Coffin Locker inventories, Reward Trays, and auto-delete filters are stored per account and league under `data/mods/necropolis/`.

Preservation modifiers are consumed when crafting, even when the combined preservation chance reaches 100%. A successful unique roll grants the selected Necropolis family’s reward.

## Chat Commands

- `/necro_morgue` — Opens the 2D Morgue Craft & Coffin Locker interface (or prints a chat summary when LECE is not connected).
- `/necro_morgue claim` — Claims available crafted rewards into your inventory, including when LECE is disabled.

## Settings

Waypoint sets the server defaults. The in-game auto-collect and toast duration controls override those defaults for your account and league.

| Setting | Default | Description |
|---|---|---|
| `coffin_drop_rate_multiplier` | `1.0` | Multiplier for the base Filled Coffin drop chance from monsters (`0.1–5.0`, step `0.1`). |
| `boss_guaranteed_coffin` | `true` | Guarantee at least one Filled Coffin drops when slaying a map or act boss. |
| `auto_collect_coffins` | `true` | Automatically pick up dropped Filled Coffins within radius directly into the Coffin Locker. |
| `auto_collect_radius` | `140` | Radius (in game units) for magnetic auto-collection (`50–300`, step `10`). |
| `toast_duration_sec` | `3.5` | Duration in seconds of the auto-collect toast notification (`0.0–10.0`, step `0.5`; `0.0` disables). |
| `adjacency_effect_multiplier` | `1.0` | Multiplier for graveyard adjacency, row, and column bonuses (`0.5–2.0`, step `0.1`). |
| `show_hideout_widget` | `true` | Show the compact Necropolis coffin icon widget to the left of the Skill Bar in Hideout. |
| `enableMonsterDrops` | `true` | Allow slain monsters to drop Filled Coffins with Necropolis crafting mods. |
| `coffinDropChancePct` | `3.0` | Base percentage chance for a normal monster to drop a Filled Coffin (`0–100`, step `0.5`). |
| `debugLogging` | `false` | Log Necropolis catalog loads and coffin drops to the Gateway console. |

The mod locker is separate from the game’s native locker. Move native coffins into your inventory before depositing them in the mod locker.

## Installation

> **Server restart required:** Because this mod ships world database migrations in `sql/updates/world/`, **installing, enabling, or disabling `necropolis` requires a server restart** so the database updater runs cleanly at startup.

### Via Waypoint
1. Add the mod repository URL in Waypoint's **Browse** panel (or install `necropolis-1.0.7.zip` from disk).
2. Enable **Necropolis Craft & Coffins** on the **Mods** page.
3. **Restart the server** so the `sql/updates/world/` migrations are applied at startup.

### Manual Installation
1. Extract `necropolis-1.0.7.zip` into `Mods/Binaries/necropolis/` in your LocalExile directory (so `mod.json`, `necropolis.dll`, `necropolis.Client.dll`, `settings.json`, `icon.png`, `README.md`, and `sql/` sit inside `Mods/Binaries/necropolis/`).
2. **Restart LocalExile (`LocalExile.exe`)** so the Gateway loads the mod and applies `sql/updates/world/` migrations.
3. For the 2D in-game UI, ensure **LECE (NativeMods)** is enabled in Waypoint (`sdkVersionRange: >=1.6.0 <2.0.0`, client builds `3.29.3c` / `3.29.3d`).

### Troubleshooting Client UI (Manual Client Setup)
Waypoint occasionally installs only the server files and skips the client folder. If the 2D Morgue/Locker interface does not open in-game:
- **From Release / Binaries:** Copy `necropolis.Client.dll` from `LocalExile/Mods/Binaries/necropolis/` (or from `necropolis-1.0.7.zip`) into `LocalExile/Client/Mods/necropolis/` so the final path is `LocalExile/Client/Mods/necropolis/necropolis.Client.dll`.
- **From Source:** Run `dotnet build mods/necropolis/Client/necropolis.Client.csproj -c Release -p:NativeModsRoot=<path-to-LECE> -p:LocalExileRoot=<path-to-LocalExile>` (or copy the compiled `necropolis.Client.dll` into `LocalExile/Client/Mods/necropolis/`).

## Compatibility

- **LocalExile:** `0.8.0-beta`, `0.9.0-beta` and `0.9.1-beta` (requires native Filled Coffin serialization from [LocalExile #2236](https://github.com/LocalExile/LocalExile/pull/2236))
- **Client Builds:** `3.29.3c`, `3.29.3d`
- **LECE SDK:** `>=1.6.0 <2.0.0` (optional; graceful fallback when disabled)
