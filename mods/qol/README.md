# Quality of Life

> **Needs:** LocalExile 0.7.1-beta or newer.  
> **Works with:** Live Economy (for pickup price popups), State Control (`/state organise_stash` creates tabs named for Deposit All), and Expanded Currencies (Deposit All automatically routes registered currencies there when installed).  
> **In-game UI:** Includes an optional LECE client mod (`Client/`, `qol.Client.dll`, `LocalExile.Client.Sdk >=1.3.0 <2.0.0`). With LECE enabled, Waypoint installs it into `Client\Mods\qol`. Without LECE, a Windows overlay (`overlay/`) provides buttons and hotkeys, and every action also works via `/qol` chat commands.

## Actions & Commands

| Action | Button | Key (default) | Command |
|---|---|---|---|
| Bring filter-shown loot to your feet | Loot | `F5` | `/qol loot` |
| Sort the inventory | Sort | `F6` | `/qol sort` |
| Deposit inventory into stash | Deposit all (stash open) | `F7` | `/qol deposit` |
| Toggle currency pickup price popups | Prices | `F8` | `/qol prices [on\|off]` |
| Toggle auto-collect gold (no ground drops) | | | `/qol autogold [on\|off]` |
| Open a portal without a Portal Scroll | | PoE's portal keybind | `/qol portal` |
| Hide or show buttons | | `F9` | |
| Sort the current normal, premium or quad tab | Sort tab (stash open) | | `/qol sorttab` |
| Vendor everything in the shown stash tab (press twice) | Vendor tab (stash open) | | `/qol vendor` |
| Upgrade maps 3-to-1 in the map tab | Upgrade maps (map tab) | | `/qol maps` |
| Show current QoL status | | | `/qol status` |

## Features

- **Deposit All:** Routes items to special tabs first (currency, fragments, essences, maps, uniques, etc.), then tabs with matching stash affinities, then tabs named after the item kind (such as `Boots`, `Gloves`, `Wands`, `Axes`, `Weapons`, `Armour`, `Jewellery`, `Jewels`, `Flasks`, `Gems`, or combined names like `Boots / Gloves`), and finally the currently open tab. Charts and Dead Man's Sulphur route to the Chart Locker first (`deposit.chartLocker`, `deposit.sulphurToLocker`). Portal Scrolls and Scrolls of Wisdom stay in your inventory (`deposit.keep`).
- **Unique Copies:** Duplicate uniques that are already in your Unique tab go to a quad tab named `Unique Copies` (created automatically). When you take a unique out of the Unique tab, the next copy moves into its slot.
- **Bring Loot:** Reads your active loot filter from `Documents\My Games\Path of Exile` and pulls shown items (and gold) to your feet.
- **Auto-Collect Gold** (`loot.autoCollectGold`, or `/qol autogold [on|off]`): Prevents gold from dropping on the ground; gold from kills, chests, strongboxes, and encounters is collected directly into your stash with the native gold popup.
- **Scroll-Free Portal Keybind** (`freePortalKey`, on by default, or `/qol portal`): With LECE active, pressing PoE's own **Use Portal Scroll** keybind (from Options -> Input) opens a portal directly without needing or consuming a Portal Scroll.
- **Stash Open Defaults** (`stashOpen.*`, all toggleable in settings): Always opens your personal stash on the leftmost visible tab (including the first tab inside a leftmost folder), opens directly on your Currency tab when holding `Shift` while clicking the stash, and automatically starts with the top-right stash tab list drawer closed (LECE client mod).
- **Price Popups:** Uses Live Economy's Faustus rates to show pickup values as native world popups (1+ chaos) and/or floating text in the overlay. Per-character toggle state is saved in `data/mods/qol/prices.json`.
- **Item Restrictions (optional):** Off by default; settings under `requirements` let you disable item level or attribute requirements on gear.

## Overlay & Client Notes

- With LECE enabled, the in-game client mod (`qol.Client.dll`) attaches buttons directly to the HUD, Inventory, and Stash panels and binds PoE's portal keybind automatically.
- Without LECE, the Windows overlay (`overlay/qol-overlay.ps1`) requires the game in windowed or borderless windowed mode. Custom overlay keys live in `overlay/qol-overlay-keys.json`.
