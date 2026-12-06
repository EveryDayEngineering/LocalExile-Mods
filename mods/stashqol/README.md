# Stash QoL

Adds a complete suite of stash and inventory quality-of-life actions — **Deposit All**, **Vendor All**, **12×5 Inventory Sort**, **Map Tier 3→1 Upgrade**, **Blight Oil Cascade Upgrade**, **Roll Until Regex Match**, **`Ctrl+Shift+RMB` Bulk Stack Use**, **PoB Passive Tree Auto-Apply on Level Up**, and **Custom Stash Affinities** — with native in-client buttons/dialogs via LECE and a `/stashqol` chat fallback for vanilla clients.

## Features

1. **Deposit All** (`ScreenSlot.InventoryToolbar` / `/stashqol deposit [tab]`) — Routes eligible main-inventory items to matching custom or stock stash affinity tabs with active-tab (or first non-public tab) fallback, skipping quest items and active trade imprints.
2. **Vendor All** (`ScreenSlot.StashHeader` / `/stashqol vendor <tab> [confirm]`) — Two-step confirmation guard; refuses public/trade-listed, folder, hidden, and parent Map/Unique tabs as well as items with socketed gems or skin transfers; quotes via `GameEvents.QuoteVendor` and commits atomically.
3. **Inventory Sort** (`ScreenSlot.InventoryToolbar` / `/stashqol sort`) — Deterministic 12×5 2D bin-pack sort (area → height → width → item class → base name → rarity → stack size) committed in one atomic batch; refuses to run while a trade or vendor sale is open.
4. **Map Tier 3→1 Upgrade** (`ScreenSlot.MapTabBar` / `/stashqol maps [tab] [tier]`) — Upgrades group-0 normal maps 3-to-1 inside the Map Stash using `MapUpgrade_BaseItemTypesKey`, skipping unique, mirrored, blighted, and (by default) corrupted maps.
5. **Blight Oil Cascade Upgrade** (`ScreenSlot.BlightTabBar` / `/stashqol oils [tab] [stopTier]`) — Cascades 3-to-1 upgrades across the 13-tier linear oil chain (`Clear Oil` → `Golden Oil`), skipping special oils and anoint input slots while respecting the 5,000 stack cap.
6. **Roll Until Regex Match** (`RegexRoller.ui`) — Captures a hovered item and currency via `IHoverService`, runs bounded server-side currency rolls (configurable hard cap + 50 ms regex timeout), and guards worn, mirrored, corrupted, Hinekora's Lock, and public-tab items.
7. **`Ctrl+Shift+RMB` Bulk Stack Use** (`IInputService` + `IHoverService`) — Suppresses PoE's native right-click (when not typing in a text box) to bulk-open Stacked Decks (direct to inventory, stopping when full), bulk-use Orbs of Regret / Unmaking from inventory or non-public stash tabs, or bulk-apply targeted currency until completion or cap.
8. **PoB Passive Tree Auto-Apply** (`PobImport.ui`) — Pastes PoB export codes (Base64/zlib), XML trees, or node lists via `IClipboardService`, allocates connected frontier passives immediately (isolating mastery choices per call), and auto-allocates newly earned points on `GameEvents.LevelUp` with HUD toast notifications.
9. **Custom Stash Affinities** (`IStashAffinityService` + `settings.json` / `/stashqol affinity`) — Optional gear/item-class affinity routes (for example `Helmets=4`, `Rings=5`) honored by both server-side Deposit All and LECE `Ctrl+Click` stash routing.

## Optional LECE Client Plugin

This is a **dual mod** for LECE (LocalExile Client Extender) with `nativeClient.required = false` and `rawAccess = false`:

- **With LECE 1.2.3 or later (`Client/` → `stashqol.Client.dll` + `client-assets/`):**
  - Adds **Deposit All**, **Sort**, **Regex Roll**, and **PoB Import** buttons to `ScreenSlot.InventoryToolbar`.
  - Adds **Vendor All** to `ScreenSlot.StashHeader`, **Upgrade 3->1** to `ScreenSlot.MapTabBar`, and **Upgrade Oils** to `ScreenSlot.BlightTabBar`.
  - Loads native `RegexRoller.ui` and `PobImport.ui` dialogs, enables `Ctrl+Shift+RMB` bulk stack use, registers custom `Ctrl+Click` stash affinities via `IStashAffinityService`, and displays HUD toast notifications.
- **Without LECE (vanilla client):**
  - The server half runs cleanly out of the box with `/stashqol` chat commands for Deposit All, Sort, Vendor All, Map Upgrades, Blight Oil Upgrades, and Custom Affinities.

## Chat commands

| Command | What it does |
|---|---|
| `/stashqol` or `/stashqol help` | Shows command usage |
| `/stashqol status` | Shows active settings, PoB plan state, custom affinity count, and whether the LECE client plugin is connected |
| `/stashqol deposit [tab]` | Deposits eligible main-inventory items to affinity tabs or the optional fallback tab index |
| `/stashqol sort` | Deterministically sorts and bin-packs the 12×5 main inventory |
| `/stashqol vendor <tab> [confirm]` | Vendors eligible items in personal stash tab `<tab>` (requires two-step confirmation when enabled) |
| `/stashqol maps [tab] [tier]` | Upgrades normal group-0 maps 3-to-1 in the Map Stash (auto-detects the first Map Stash tab if omitted) |
| `/stashqol oils [tab] [stopTier]` | Cascades 3-to-1 Blight oil upgrades in the Blight Stash (auto-detects the first Blight tab if omitted) |
| `/stashqol affinity [list \| add <pattern> <tab> \| remove <pattern> \| clear]` | Lists or updates custom stash affinity routes for Deposit All and LECE `Ctrl+Click` routing |

## Settings

Editable in Waypoint or `data/mods/stashqol.json`:

| Setting | Default | Description |
|---|---|---|
| `maxRegexRolls` | `500` | Hard upper limit (`1`–`2000`) on rolls executed in a single Roll Until Regex Match request |
| `vendorAllRequiresConfirmation` | `true` | Requires a confirmation click or repeat command before vendoring a stash tab |
| `bulkUseMaxActions` | `200` | Maximum actions (`1`–`500`) executed per `Ctrl+Shift+RMB` bulk stack trigger |
| `pobAutoApplyOnLevelUp` | `true` | Automatically allocates connected planned PoB passive nodes when the character levels up |
| `upgradeCorruptedMaps` | `false` | When `false`, corrupted maps are skipped during Map Stash 3-to-1 tier upgrades |
| `customAffinityRoutes` | `[]` | List of `Pattern=TabIndex` entries (e.g. `Helmets=4`, `Rings=5`, `Metadata/Items/Armours/Boots/=6`) |

## Compatibility

Works with LocalExile **0.7.1-beta** (and optional LECE SDK `>=1.2.3 <2.0.0` on PoE client builds `3.29.3d` and `3.29.3c`).
