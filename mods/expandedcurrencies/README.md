# Expanded Currencies

A dynamic, mod-extensible virtual stash for unspecialized Path of Exile currencies (Ducats, Scouting Reports, Runes, Omens, Tattoos, Recombinators, Reflecting Mists, Heist enchanting orbs, and more) as well as custom currencies added by other mods.

- Works standalone on stock LocalExile (`0.7.1-beta` and later) with **no dependencies on other mods**.
- Persists per account and league inside `AccountStash.ModuleData("expandedcurrencies.counts")`.
- Optional **LECE native UI** (`expandedcurrencies.Client.dll`) over `HostRuleset` (`0xA0`) with zero HTTP ports and zero polling, plus full **`/ec` chat fallback** when LECE is not installed.

## In-game UI (LECE)

Open your **Currency Stash** tab and click **Expanded** in the bottom-right corner (or bind the optional `Expanded Currencies: toggle panel` keybind in LECE):

- **Search, Category & Held filters:** Filter across `All`, `Mod Orbs`, `Ducats`, `Special`, `Reports`, `Runes`, `Omens`, and `Tattoos`, toggle `Held: On/Off`, or search by name/description.
- **Language and search** — Stock items use the active LECE tables when available. Missing names and descriptions fall back independently to server text. Registered mod currencies keep their custom text. Search matches both localized and server text. Use Ctrl+V for non-ASCII text. Chinese tables and recognized Chinese patches switch the panel labels to Chinese. Other languages keep English controls. Reopen the panel or click Sync to refresh the tables.
- **Withdraw from panel:**
  - `LMB`: Take 1
  - `Shift+LMB`: Take 10
  - `Ctrl+LMB`: Take 20
  - `Ctrl+Shift+LMB`: Take up to 100 (capped at item stack size)
- **Deposit into panel:**
  - `RMB` on a slot: Deposit 1 stack from inventory / Wildwood backpack
  - `Shift+RMB` on a slot: Deposit all stacks of that currency
  - `Shift+RMB` on any registered currency in your inventory (while stash is open): Quick-deposit all stacks of that currency
  - `Ctrl+LMB` / `Ctrl+RMB` in personal stash (when `quickStash` is enabled): Automatically routes registered currencies straight into Expanded Currencies
  - **Deposit All** button: Deposits all matching currencies from your inventory and Wildwood backpack (respecting `keep`).

## Chat commands (`/ec`)

Works with or without the LECE client plugin:

- `/ec` or `/ec status` — show stored kinds, total stored units, and catalog size
- `/ec deposit` — deposit all matching expanded currencies from your inventory and Wildwood backpack (stash must be open)
- `/ec list [filter]` — list stored currencies matching an optional name or category filter
- `/ec take <name> [count|stack]` — withdraw currencies into your inventory (stash must be open)
- `/ec catalog [filter]` — search all currencies supported by Expanded Currencies

## Settings

- `quickStash` (default `true`): Route `Ctrl+LMB` / `Ctrl+RMB` of registered currencies in your personal stash straight into Expanded Currencies.
- `keep` (default `[]`): Currency display names left in inventory during Deposit All.

## Registering custom currencies from other mods

Any server mod can register custom currencies (regardless of load order) via `AppDomain.CurrentDomain` with no compile-time reference:

- `"localexile.expandedcurrencies.mods"`: `ConcurrentDictionary<string, List<(string MetadataId, string DisplayName, string Category, string Description, int SortOrder)>>`
- `"localexile.expandedcurrencies.register"`: `Action<string, string, string?, string?, string?, int>` (`modId, metadataId, displayName, category, description, sortOrder`)
- `"localexile.expandedcurrencies.unregister"`: `Action<string>` (`modId`)
- `"localexile.expandedcurrencies.tryDeposit"`: `Func<Player, InventoryItem, Task<bool>>` (soft hook for stash Deposit All mods)

## Compatibility

- LocalExile `0.7.1-beta` and later
- Optional LECE client SDK `>=1.6.0 <2.0.0` (PoE `3.29.3d` / `3.29.3c`)

## Differences in Official Standalone Version (`1.0.1`)

- Inventory Deposit All integration (`localexile.expandedcurrencies.tryDeposit`) is included.
- The direct ground-item auto-stash hook (`localexile.expandedcurrencies.tryDepositItem`, used by EXile QoL auto-stash on `1.0.3`) is **not included** in this standalone official release (ground drops can still be deposited from inventory via `Ctrl+Click`, Deposit All, or `/ec deposit`).
