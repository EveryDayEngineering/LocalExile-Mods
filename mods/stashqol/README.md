# Stash QoL 1.2.0

Stash QoL adds an action rail beside your personal stash, bulk stack use, custom affinities and per-character Path of Building plans. The server also provides chat commands for players without the client plugin.

## Compatibility

This version needs LocalExile's vendor reward reveal and recipe completion hooks, verified at `38c956d966`. The manifest lists `0.7.3-beta` provisionally until a release includes those hooks. The unmodified 0.7.3-beta server lacks the required API.

The optional client plugin supports Path of Exile 3.29.3c and 3.29.3d with LECE SDK `>=1.6.11 <2.0.0`. Use the LECE build with the stash mode, cursor source ID and layout updates, verified at `42806391`. Install both halves at version 1.2.0 for the new messages. The client package includes its assembly, manifest, settings, three UI layouts and seven icon atlases.

## Using the rail

Open a private personal stash tab and stay within reach. The rail sits just outside the stash and moves clear of the expanded tab list. It hides on guild, merchant, public, remove-only, folder and hidden tabs, during trades and when the measured gap is too narrow. Hover a button for details. Close the tab list to make room for a dialog. Escape or the close button returns to the rail.

- **Deposit All** tries matching custom routes, then stock affinities, then the selected tab. A partial stack can continue to the next tab. The result distinguishes full transfers, partial stacks and skipped items.
- **Sort** packs the main inventory by size, class, base, rarity and stack size. Use the chat command to sort the expanded inventory separately in the same operation.
- **Regex Roller** checks the current item first. A match costs nothing. See the steps below before spending currency.
- **Path of Building** imports a passive tree for this character. Importing can spend available passive points immediately.
- **Upgrade maps** appears on Map tabs. It exchanges triples of ordinary map keys from tiers 1–15 for the next tier. It uses the selected tier when available. It skips unique, mirrored, special, guardian and blighted maps.
- **Upgrade oils** appears on Blight tabs. It combines three of one oil into one of the next, revisiting stacks as space opens up. It leaves crafting cells, special oils and unchanged stacks alone.
- **Vendor All** sells eligible items from the selected tab. Map and Unique collections cannot be sold. Quest items, items with socketed gems or skin transfers, protected items and crafting cells are excluded. The default preview shows the tab, eligible count and reward stack count. Click again within 12 seconds to confirm. Switching tabs cancels the preview. Any change to the quoted contents invalidates it. **Turning confirmation off makes the first click sell immediately.**

Finish active trades, vendor sales and foresight previews before moving or crafting items. Sales and upgrades require room for the entire result.

## Regex Roller

1. Select **Choose item**. Click a target in your main inventory, expanded inventory or selected stash tab. Chaos Orb is the default. To use a different currency, click its stack before clicking the target. This selects a currency type.
2. Enter a .NET regular expression such as `\+\d+ to maximum Life` or `Sockets: R-G-B`. Matching uses English stat descriptions, base name, rarity, item level, quality, socket colours and links. Choose case sensitivity and whether to match each line or the entire card.
3. Set the limit and check the maximum spend. Available funds include eligible stacks in your main inventory and writable personal stash tabs. **Roll until match** stops at a match, an inapplicable roll or the spending limit. An unsuccessful search still spends the rolls used and keeps the last result. An invalid pattern, timeout, changed target or failed transaction spends nothing.

Supported orbs include Chaos, Alteration, Alchemy, Transmutation, Augmentation, Scouring, Regal, Exalted, Annulment, Chromatic, Jeweller's and Fusing. Each completed request needs a fresh selection. Closing the dialog, changing tabs or leaving the area clears the selection.

## Bulk stack use and affinities

Press **Ctrl+Shift+right-click** over a Stacked Deck, Orb of Regret or Orb of Unmaking. Cards open directly into free inventory space. To apply repeatable currency, start using a supported currency and press the shortcut over a valid target. Supported types include Chaos, Alteration, Chromatic, Jeweller's, Fusing, Divine, Blessed and equipment, gem, flask and map quality currencies. Item-use rules and the server action cap still apply. Rebind **Bulk stack use** in LECE. Unsupported stacks retain their normal right-click.

Custom routes match item classes, common gear groups, exact base names or metadata prefixes. For example, `Helmets=4` and `Metadata/Items/Armours/Boots/=6` use zero-based tab indices. LECE Ctrl+click offers the first matching custom route alongside stock routing. Chat edits persist for the current account and league. They override the settings list, including when cleared.

## Path of Building

Paste a PoB export code or XML with **Paste** or **Ctrl+V**, or type comma-separated passive node IDs. A mastery may use `node:effect`. Scroll the input preview with the mouse wheel. The limit is 1,048,576 characters. XML imports use the active tree and check its class and ascendancy.

**Import plan** saves the plan for this character and tries to allocate connected nodes with available points. Confirm a replacement or **Clear plan** by pressing the same button again. Clearing a plan leaves allocated points unchanged. **Apply on level up** sets the preference for an import. Use **Save setting** to update an existing plan. Select the matching ascendancy in game before its nodes can be allocated. The result reports pending nodes so you can check prerequisites or missing points. Synthetic cluster nodes require manual allocation.

## Chat commands

Use zero-based tab indices. A command that omits a tab uses the first eligible tab of the requested type in stash order.

| Command | Effect |
|---|---|
| `/stashqol` or `/stashqol help` | Show command syntax. |
| `/stashqol status` | Show client connection, limits, affinity count and saved plan state. |
| `/stashqol deposit [tab]` | Deposit with the specified fallback tab. |
| `/stashqol sort [expanded]` | Sort the main inventory, optionally also the unlocked expanded inventory. Works with the stash closed. |
| `/stashqol vendor <tab> [confirm]` | Preview a sale and repeat with `confirm` when requested. |
| `/stashqol maps [tab] [tier]` | Upgrade eligible triples from one tier or all tiers. |
| `/stashqol oils [tab] [stopTier]` | Upgrade through a named tier such as `Silver Oil`. Unknown or ambiguous names are rejected. |
| `/stashqol affinity list` | List the current routes. |
| `/stashqol affinity add <pattern> <tab>` | Add or replace a route. Patterns may contain spaces. |
| `/stashqol affinity remove <pattern>` | Remove a route. |
| `/stashqol affinity clear` | Save an empty route list. |

## Settings

Edit these in Waypoint. Reloading the mod refreshes the client settings and routes.

| Setting | Default | Meaning |
|---|---|---|
| `maxRegexRolls` | 500 | Maximum rolls per request, clamped to 1–2,000. Each regex match has a 50 ms timeout. |
| `vendorAllRequiresConfirmation` | true | Require a fresh sale preview and a second action. |
| `bulkUseMaxActions` | 200 | Maximum uses per shortcut, clamped to 1–500. |
| `pobAutoApplyOnLevelUp` | true | Permit automatic allocation for opted-in plans. Turning this off overrides character preferences. |
| `upgradeCorruptedMaps` | false | Permit corrupted maps in tier upgrades. |
| `customAffinityRoutes` | [] | Ordered default list of `pattern=tab` entries for accounts without saved overrides. |
