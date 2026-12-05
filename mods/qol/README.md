# Quality of Life

> **Needs:** LocalExile `0.7.1-beta` or newer.  
> **Recommended companion mod:** **State Control** — run `/state organise_stash confirm` (or `/state organize_stash confirm`) in chat to create 9 pre-organised stash folders and named quad tabs (`Dump`, `Armour`, `Weapons`, `Jewellery`, `Unique Copies`, `Currency & Crafting`, `Mapping`, `Gems`, `Flasks & Cards`, `Projects`) so QoL's **Deposit All** can automatically sort every item type by extra tab affinities. *(You can always revert with `/state undo_stash`.)*  
> **Also works with:** **Live Economy** (for live currency pickup price popups) and **Expanded Currencies** (Deposit All automatically routes registered currencies there when installed).  
> **In-game UI:** Includes an optional LECE client mod (`Client/`, `qol.Client.dll`, `LocalExile.Client.Sdk >=1.3.0 <2.0.0`). With LECE enabled, Waypoint installs it into `Client\Mods\qol`. Without LECE, the included Windows overlay (`overlay/`) provides buttons and hotkeys, and every action also works via `/qol` chat commands.

## Commands, Buttons & Default Keys

| Command | Button (LECE / Overlay) | Default Key | What it does |
|---|---|---|---|
| `/qol deposit` | **Deposit all** (stash open) | `F7` | Deposits your inventory into your stash: Chart Locker, Expanded Currencies (if installed), special tabs, affinity tabs, named tabs, then the active tab |
| `/qol sort` | **Sort** (inventory open) | `F6` | Compacts and sorts your 12×5 inventory cleanly |
| `/qol sorttab` | **Sort tab** (stash open) | | Sorts the currently visible normal, premium, or quad stash tab |
| `/qol vendor` | **Vendor tab** (stash open) | | Sells every item in the currently visible grid stash tab (asks for a second press to confirm) |
| `/qol maps` | **Upgrade maps** (map tab) | | Upgrades normal/magic/rare maps 3-to-1 inside your Map Stash tab |
| `/qol loot` | **Loot** (HUD) | `F5` | Pulls nearby items shown by your active PoE loot filter (and gold) to your feet |
| `/qol portal` | | PoE's own Portal keybind | Opens a Town Portal directly without needing or consuming a Portal Scroll |
| `/qol recipes` | | | Unlocks every Crafting Bench recipe in your current league immediately |
| `/qol autogold [on\|off]` | | | Toggles zero-ground Auto-Collect Gold (gold goes straight to your stash with the native popup) |
| `/qol autohide [on\|off]` | | | Toggles automatic removal of ground items hidden by your active loot filter (never removes gold, quest items, or player-dropped items) |
| `/qol autostash [on\|off]` | | | Toggles automatic pickup & stashing of dropped currency, fragments, scarabs, essences, fossils, oils, catalysts, splinters, breachstones, divination cards, incubators, and vault keys into matching stash tabs |
| `/qol prices [on\|off]` | **Prices** (HUD) | `F8` | Toggles currency pickup price popups (powered by Live Economy) |
| `/qol status` | | | Prints current QoL status and toggle states in chat |
| *(client only)* | | `F9` | Hides or shows the QoL HUD buttons |
| *(client only)* | | `F10` | Toggles the Alternate Quality Gems panel (when an alt-gem mod is installed) |

## Features

- **Smart Deposit All:** Routes items in priority order:
  1. Allflame **Chart Locker** (charts and Dead Man's Sulphur, toggleable under `deposit`)
  2. **Expanded Currencies** (automatically handed off when the standalone `expandedcurrencies` mod is installed)
  3. **Special tabs** (Currency, Fragment, Essence, Map, Unique, Divination, Delve, Blight, Delirium, Ultimatum, Flask, Gem, Breach)
  4. Tabs with matching **stash affinities**
  5. Tabs **named after the item kind** (e.g. `Boots`, `Gloves`, `Helmets`, `Body Armour`, `Shields`, `Wands`, `Axes`, `Bows`, `Weapons`, `Armour`, `Jewellery`, `Rings`, `Amulets`, `Belts`, `Jewels`, `Flasks`, `Gems`, or combined names like `Boots / Gloves`)
  6. The **currently open grid tab** (`deposit.shownTabLast`)
  - Items in `deposit.keep` (default: `Portal Scroll`, `Scroll of Wisdom`) always stay in your inventory.
  - **Tip — set up sorted folders in one command:** Install **State Control** and run `/state organise_stash confirm` in chat. It automatically builds 9 organised folders with named quad tabs and affinities tailored for QoL's Deposit All (and `/state undo_stash` restores your previous layout at any time).
- **Stash Open Defaults (`stashOpen.*`, all toggleable in settings):**
  - **Default to leftmost tab** (`stashOpen.defaultLeftmost`, default on): Always opens your personal stash on the leftmost visible tab — accounting for folders by opening the first tab inside a leftmost folder — instead of whatever tab you last viewed.
  - **Hold `Shift` to open Currency tab** (`stashOpen.shiftOpensCurrency`, default on): Holding `Shift` while clicking your stash opens directly on your Currency tab (even if it is inside a folder).
  - **Start with tab list closed** (`stashOpen.collapseTabList`, default on, LECE): Automatically collapses PoE's top-right stash tab list drawer when opening your stash so it never blocks your screen until you manually open it.
- **Unique Copies Overflow Tab (`uniqueCopies`):** Duplicate uniques that are already in your Unique Stash tab are routed automatically into a quad tab named `Unique Copies` (created automatically). Taking a unique out of the Unique tab automatically refills the slot from `Unique Copies`.
- **Inventory & Stash Tab Sort:** Bin-packs your inventory (`/qol sort`) or active grid stash tab (`/qol sorttab`) cleanly by size, class, and type.
- **Vendor Tab (`/qol vendor`):** Sells everything in the active normal, premium, or quad tab in one go, with a two-press confirmation guard (`vendorConfirm`, on by default).
- **3-to-1 Map Upgrade (`/qol maps`):** Automatically upgrades eligible maps 3-to-1 in your Map Stash tab (configurable rarities, corrupted toggle, and max tier under `maps`).
- **Filter-Aware Bring Loot (`/qol loot`):** Reads your active `.filter` file from `Documents\My Games\Path of Exile` and pulls filter-shown loot (and gold) to your feet.
- **Auto-Collect Gold (`loot.autoCollectGold`, `/qol autogold [on|off]`):** Prevents gold from dropping on the ground; gold from kills, chests, strongboxes, and encounters goes straight to your stash with the native gold popup.
- **Scroll-Free Portal Keybind (`freePortalKey`, `/qol portal`):** Reads your own **Use Portal Scroll** keybind from PoE's `production_Config.ini` and opens a portal directly without needing or consuming a Portal Scroll.
- **Unlock All Crafting Bench Recipes (`/qol recipes`):** Unlocks every Crafting Bench recipe in your current league and syncs the flags live to the client.
- **Pickup Price Popups (`prices.*`):** Uses **Live Economy**'s Faustus rates to show item worth as native in-game popups (`1+` chaos) and/or floating price lines. Per-character toggle state is saved in `data/mods/qol/prices.json`.
- **Optional Item Restrictions (`requirements.*`, all off by default):** Optional toggles to ignore item level or Strength/Dexterity/Intelligence requirements on gear.

## Settings & Client Notes

- Every feature and threshold is configurable via Waypoint's **Mods** settings panel (`settings.json`) or `data/mods/qol.json` and hot-reloads cleanly while playing.
- With **LECE** enabled, `qol.Client.dll` attaches lightweight, event-driven buttons directly inside the HUD, Inventory, and Stash panels (zero idle per-frame polling), binds PoE's portal keybind, and collapses the stash tab list drawer on open.
- Without LECE, the Windows overlay (`overlay/qol-overlay.ps1`) works in windowed or borderless windowed mode (custom keys in `overlay/qol-overlay-keys.json`), and all actions remain available via `/qol` chat commands.
