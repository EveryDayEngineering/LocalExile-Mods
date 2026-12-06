# Loot Tools

Filter-aware **Loot Magnet**, **AoE Pickup**, atomic **Ground Loot Merger**, and quick **Item Filter** reload for Path of Exile 3.29 on LocalExile.

## Features

1. **Loot Magnet (`Alt+M` / HUD button / `/loottools magnet`)**
   - With LECE, queries `game.World.GetWorldItems(filterVisibleOnly: true, ...)` backed by Path of Exile's real local `.filter` and sends only filter-visible ground entity IDs to the server.
   - Server validates session eligibility, allocation/visibility, lockstep admission, server-clamped radius (`<= 80` cells), batch cap (`<= 64`), and skips quest items and tracked tutorial/start-weapon drops.
   - Relocates items cleanly to walkable cells near the player via atomic `Ground.Take` → `Ground.Add(..., justDropped: false)` + `SendWorldRemoval` + `SendGroundItem(..., justDropped: false)` (never `0x01B7` Teleport — zero ghost labels and zero desync).
2. **AoE Pickup (`Alt+G` / HUD button / `/loottools pickup`)**
   - Picks up gold (`PickUpGold`), stackables (`TakeGroundStack` with any remainder synced via `SendGroundItem`), and non-stackables into `MainInventory` (plus `ExpandedInventory` when active) with `KeepOnGroundIfNotSaved` and coalesced `0x00BF` inventory updates.
   - Continues checking smaller or stackable items when a larger item cannot fit, and emits `InventoryFull` (`0x0117`) at most once per trigger.
3. **Atomic Ground Loot Merger (`Alt+R` / HUD button / `/loottools merge` + optional Auto-Merge)**
   - Groups nearby compatible partial ground stacks by strict item identity and ownership (never merging private items into shared piles or across owners).
   - Atomically claims every pile in a group before summing so concurrent pickups never duplicate items, then re-emits minimal consolidated stacks (`justDropped: false`).
   - Supports optional throttled `AreaTick` auto-merge (`/loottools automerge [on|off]` or panel checkbox).
4. **Quick Item Filter Reload & Status (`Alt+F` / `LootToolsPanel.ui`)**
   - Reloads the active local `.filter` file on demand via `game.ItemFilter.Reload()` and displays the active filter filename, current area, and nearby filter-visible ground item count in the Loot Tools panel (`Alt+L`).

## Optional LECE Client Plugin

This is a **dual mod** for LECE, the LocalExile Client Extender (`nativeClient.required = false`, zero `rawAccess` required):

- **With LECE 1.2.3 or later (`Client/` → `loottools.Client.dll` + `client-assets/`):**
  - Adds compact **Magnet**, **Pickup**, **Merge**, **Filter**, and **Loot Tools** toolbar buttons to `ScreenSlot.HudTopRight`, plus the native `LootToolsPanel.ui` settings & status panel.
  - Registers centralized keybinds (automatically ignored while typing in chat or text inputs):

| Keybind | Action |
|---|---|
| `Alt+M` | Pull filter-visible ground items nearby (Loot Magnet) |
| `Alt+G` | Pick up filter-visible ground items in range (AoE Pickup) |
| `Alt+R` | Merge nearby partial ground stacks (Ground Loot Merger) |
| `Alt+F` | Reload active local `.filter` file |
| `Alt+L` | Toggle the Loot Tools settings & status panel |

- **Without LECE (vanilla client):**
  - The server mod works cleanly out of the box using `/loottools` chat commands for radius-based magnet, AoE pickup, ground stack merging, and auto-merge.

## Chat commands

| Command | What it does |
|---|---|
| `/loottools magnet [radius]` | Pulls eligible nearby ground items (up to `maxBatchSize`) to walkable cells around you |
| `/loottools pickup [radius]` | Picks up eligible nearby gold, stackables, and non-stackables within radius |
| `/loottools merge [radius]` | Atomically merges compatible partial ground stacks within radius |
| `/loottools automerge [on\|off]` | Toggles or sets per-player automatic ground stack merging on throttled area ticks |
| `/loottools status` | Shows active radii, batch cap, auto-merge state, and whether the LECE client plugin is connected |
| `/loottools help` | Lists available `/loottools` commands |

## Settings

Editable in Waypoint or `data/mods/loottools.json`:

| Setting | Default | Description |
|---|---|---|
| `magnetRadius` | `60` | Maximum grid-cell radius around the player for Loot Magnet (`5`–`80`) |
| `pickupRadius` | `50` | Maximum grid-cell radius around the player for AoE Pickup (`5`–`80`) |
| `mergeRadius` | `60` | Maximum grid-cell radius around the player for Ground Loot Merger (`5`–`80`) |
| `maxBatchSize` | `64` | Hard server-enforced cap on ground item entities processed per trigger (`1`–`64`) |
| `autoMergeEnabled` | `false` | Automatically merges nearby compatible partial ground stacks on a throttled area tick |
| `autoMergeIntervalSeconds` | `1.0` | Minimum elapsed seconds between automatic ground stack merge passes (`0.5`–`10.0`) |
| `scopeMergeToFilter` | `false` | When `true`, manual Loot Merge from LECE only merges stackables currently visible under the active item filter |

## Compatibility

Works with LocalExile **0.7.1-beta** (zero server modifications required). For filter-aware magnet/pickup, HUD toolbar controls, keybinds, and quick item filter reload, enable LECE (`LocalExile.Client.Sdk >=1.2.3 <2.0.0`).
