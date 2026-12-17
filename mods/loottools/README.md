# Loot Tools

Pull nearby drops towards you, pick them up, or combine partial stacks on the ground. Loot Tools **1.2.4** targets **LocalExile 0.8.0-beta**, **0.9.0-beta** and **0.9.1-beta** and Path of Exile **3.29.3c** and **3.29.3d**. It uses the server's ground-item claim, publication, rollback and stacking APIs.

Install the mod through Waypoint. The chat commands work with the server mod alone. For the HUD, shortcuts and local item filter, enable the matching Loot Tools client plugin with **LocalExile Client Extender (LECE) 1.7.0 or later in the 1.x series**.

## HUD and shortcuts

Click the gear beside the minimap, choose **Loot Tools** in the HUD menu, or press **Alt+K**. When the toolbar collapses to the gear, hover over it to reveal the other actions. Tooltips show your current bindings. The shortcuts are inactive while typing.

| Default | Action |
|---|---|
| `Alt+M` | Pull filter-visible drops towards you. Items within four cells stay in place. |
| `Alt+G` | Pick up filter-visible drops, starting with gold and stackable items. |
| `Alt+R` | Combine compatible partial stacks, respecting **Filter only**. |
| `Alt+F` | Reload the active local item filter. |
| `Alt+K` | Open or close the settings panel. |

The panel shows the current area, filter and number of filter-visible drops within the **applied magnet radius**. The count refreshes once a second in combat areas. It includes visible items you may be unable to claim and can exceed the batch limit.

Edit the three radii, **Auto-merge** and **Filter only**, then choose **Apply**. Closing or cancelling discards edits. The immediate actions use the last applied settings. Preferences follow your character across areas until logout or a server mod reload.

## Chat commands

| Command | Action |
|---|---|
| `/loottools` or `/loottools status` | Show radii, batch limit, auto-merge interval and state, filter scope and client connection. |
| `/loottools help` | List commands. |
| `/loottools magnet [radius]` | Pull eligible drops within the radius. |
| `/loottools pickup [radius]` | Pick up eligible drops within the radius. |
| `/loottools merge [radius]` | Combine compatible partial stacks within the radius. |
| `/loottools automerge [on\|off]` | Turn automatic merging on or off. Omit the argument to toggle. |

A radius argument overrides the character's setting for one action, within the server limit. **Chat magnet and pickup ignore the local filter.** Use the HUD or shortcuts to limit these actions to filter-visible drops.

**Filter only** applies to every merge, including chat and automatic merges. The server schedules automatic passes. When filtering is required, it asks the client for visible drops and skips the pass if the plugin, area or filter is unavailable.

## Loot rules

Loot actions require a living character in a combat area. The server checks range, publication, ownership and party allocation. Magnet and merge skip allocated drops. Pickup can collect drops you are entitled to claim. Quest items, voidstones and tracked tutorial drops stay on the ground.

Pickup uses the main inventory and any granted expanded inventory. A partial pickup leaves the remainder on the ground with its allocation. If an item does not fit, pickup continues checking other items. The result reports only gold credited to your character.

Merging keeps ownership and item data intact. For example, stacks with conflicting notes stay separate. A compatible unlabelled stack can join a labelled stack and retain its note.

## Server settings

Edit the settings in Waypoint. Radii are in grid cells. Each maximum is also the starting radius for a character. Older `magnetRadius`, `pickupRadius` and `mergeRadius` settings migrate to their corresponding maximums.

| Setting | Default | Effect |
|---|---|---|
| `maxMagnetRadius` | `60` | Magnet radius limit, 5–80. |
| `maxPickupRadius` | `50` | Pickup radius limit, 5–80. |
| `maxMergeRadius` | `60` | Merge radius limit, 5–80. |
| `maxBatchSize` | `64` | Maximum ground items acted on per trigger, 1–64. Merging needs at least two. |
| `autoMergeEnabled` | `false` | Initial auto-merge setting for each character. |
| `autoMergeIntervalSeconds` | `1.0` | Minimum seconds between automatic passes, 0.5–10. |
| `scopeMergeToFilter` | `false` | Require filter-visible items for all merges. When enabled, players cannot turn **Filter only** off. |
