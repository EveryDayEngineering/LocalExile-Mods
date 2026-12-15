# Crucible

Brings back the **Crucible (3.21)** league as a selectable league (`Crucible`) with Weapon Passive Skill Trees, in-zone Crucible Forges, Magmatic Ore, Igneous/Crystalline Geodes, Primeval/Primordial Remnants, the Crucible-only uniques, and the Forge of the Titans with its Remnant drop modifiers.

## Features

- **Crucible League**: Adds the `Crucible` league alongside standard leagues (without affecting Standard or other leagues).
- **Weapon Passive Skill Trees**: 5-column branching triangular trees on weapons, shields, and special Crucible uniques, serialized natively via the `Mods` component bit-7 record (`GameEvents.ItemModsWire`) and persisted in `Item.ContentData["crucible.tree"]`.
  - Allocated nodes apply local/global stats, weapon tooltip DPS, level/attribute requirements, granted skills/supports, Heist magnitude scaling (`GameEvents.ItemExtraMods`), and granted passive tree notables/keystones (`GameEvents.GrantedPassives`).
  - Orb of Scouring unallocates the deepest allocated node (`C→S 0x0116`), refunding back to the prior column's bar threshold.
  - Sell-bonus nodes (`SellBonus` `Type = 2`) award bonus currency, Geodes, Magmatic Ore, or specific Uniques when sold to vendors (`GameEvents.VendorRecipe`).
  - Trees survive reforges such as Ancient Orb (`GameEvents.CurrencyCrafted`) when the result can still carry a tree.
- **In-Zone Crucible Forges**: Areas roll `Crucible` rooms (`map_crucible_league`) with `CrucibleDevice`, fissure arms, molten pools, stasis-frozen monsters (`crucible_frozen`), tier merging, breakout combat, completion VFX (`CrucibleCompletePlayer` / `CrucibleCompletePlayerLevelUp`), and XP progression on completion.
- **Native Forge Popup Restoration (LECE 1.2.3+ optional client plugin)**: When running with LocalExile Client Extender (LECE), `crucible.Client.dll` restores the full 3.21 Crucible Forge popup on 3.29.3c/d without altering vanilla clients:
  - Weapon selector page (equipped weapon sets, unique Crucible helmet, and the Page 0 `MainInventory` slot) and Back button.
  - Interactive passive-tree branch picker and native popup click-and-hold channelling (no action-bar `crucible_channel` slot clutter).
  - For reliable Predictive click-and-hold, update both the Crucible server mod and its client plugin to 1.3.2 or later. Older plugins rely on timing between skill uses and can release early.
  - Live potential-XP preview bar and node fill glow while channelling.
  - Inventory item highlight on reveal/node allocation (`CrucibleRulesListener::OnCompleted`).
  - KB/M Orb of Scouring node unallocation directly inside the Forge popup (`C→S 0x0116` confirmation dialog).
  - Vanilla clients without LECE continue to work seamlessly via automatic target selection and action-bar `crucible_channel`.
- **Magmatic Ore**: Applies stored Crucible XP directly to eligible items (`GameEvents.CurrencyUse`), including Hinekora's Lock foresight previews.
- **Geodes & Forge of the Titans**: Right-click `Igneous Geode` / `Crystalline Geode` to roll `Primeval Remnant` / `Primordial Remnant`, open normal or Uber Forge of the Titans, fight Crucible monster packs, combine two weapon/shield trees at the Combining Bench (`C→S 0x0299` → `S→C 0x029a`), and use the **Antique Furnace** (adds a Crucible Passive Skill Tree to a Unique item) or **Scouring Furnace** (removes a tree from a non-Unique item) (`CrucibleUniqueForge`, `S→C 0x7b` kind `0x4b`, `C→S 0x029b` → `S→C 0x029c`) whenever rolled on the Remnant.
  - Because PoE 3.29's Atlas Map Device has no Crucible Atlas node and greys out Activate for standalone Remnants, you can open Forge of the Titans in three ways:
    1. Run `/crucible open` at your hideout (or Karui Shores) Map Device — consumes a Remnant from the Map Device (checked first) or your inventory and opens 6 portals around the device.
    2. Run `/crucible device` to open the classic 6-slot Map Device window (where Activate works on a standalone Remnant).
    3. Place the Remnant in a scarab/fragment slot alongside any Map in the center slot and click Activate — Forge of the Titans opens and **only the Remnant is consumed** (the map stays untouched in the device).

## Commands

| Command | Effect |
|---|---|
| `/crucible open` (alias `/crucible remnant`) | Opens Forge of the Titans from a `Primeval Remnant` or `Primordial Remnant` in the Map Device or inventory. |
| `/crucible device` | Opens the classic 6-slot Map Device window without 3.29 Atlas node gating. |

## Drops

Crucible's own drops roll in each kill's loot (`GameEvents.Drops`), so map rules such as "Monsters drop no Items" apply to
them. GGG never published most of these rates: every number marked *mod estimate* is ours and may change.

Monsters released by an in-map Crucible Forge drop no ordinary loot (items, currency, gold, maps), as in 3.21: only the
geodes and Crucible uniques below. Forge of the Titans monsters keep their ordinary loot.

- **Igneous Geode**: each kill of a monster released by an in-map Crucible Forge, in areas of level 68 or higher. More in
  higher-tier maps, and item quantity includes the nearby party bonus. Never in the Forge of the Titans.
  *Mod estimate:* chance `0.003 × rarity × (1 + 0.05 × (area level − 68)) × quantity × geodeDropRate`, with rarity 1
  (normal), 2 (magic) or 4 (rare, unique): about 0.15 to 0.20 geodes per full-charge encounter at area level 73 with 60%
  quantity.
- **Crystalline Geode**: each kill of a unique Forge monster when the Forge was charged to 100%, in areas of level 81 or
  higher (*mod estimate*). Item quantity applies. *Mod estimate:* chance `0.006 × (1 + 0.05 × (area level − 68)) ×
  quantity × geodeDropRate`, about 1 in 50 per full-charge T16 encounter.
- **El'Abin's Visage, The Geomantic Gyre, The Redblade**: from monsters of in-map Crucible Forges and of the Forge of the
  Titans, at or above their drop levels (43, 52 and 60, estimated). *Mod estimate:* chance `0.002 × rarity × quantity`
  per kill, about 1 in 17 per full encounter. They also stay in LocalExile's general unique drop pool.
- **Remnant drop modifiers in the Forge of the Titans**: each modifier rolls on its own, at its value in percent, for each
  Rare or Unique Crucible monster (or Unique only, as its text says):
  - a divination card whose reward is a unique weapon or shield;
  - a Magmatic Ore holding 40,000 or 100,000 experience (half and half, *mod estimate*);
  - a melee weapon, ranged weapon or shield with a revealed Crucible Passive Skill Tree (no experience, nothing
    allocated, *mod estimate*);
  - a unique melee weapon, ranged weapon or shield, by its drop weight, or (Primordial) a unique weapon or shield with a
    tree;
  - weapons and shields found fully linked, fully socketed, or corrupted with an implicit modifier: every weapon and
    shield the area's kills drop. Fractured weapons and shields come from LocalExile itself.
- **Rare monsters in the Forge of the Titans**: each non-boss pack monster is Rare at 10% (*mod estimate*), scaled by the
  Remnant's "more Rare Monsters"; its "more Unique Crucible Monsters" scales the bosses.

## Settings

Configured via `settings.json`:

- `experienceMultiplier` (default `1`, range `0.1–100`): Multiplier applied to Crucible weapon tree experience awarded on Forge completion.
- `geodeDropRate` (default `1`, range `0–100`): Multiplier on each Crucible monster's Igneous and Crystalline Geode drop chance in maps. Zero disables these rolls without changing vendor rewards.

## Compatibility

Requires LocalExile `0.7.3-beta` or later (the generic modding item hooks from `#1718`: `ItemModsWire`, `ItemExtraMods`, `GrantedPassives`, `CurrencyUse`, `CurrencyCrafted`, `MapDevice.MapArea.IsUniqueMapArea`; and, for the drops, `GameEvents.Drops` with `DropRoll.Made`/`Changes` and the game's `LootModifiersOf`, which `0.7.2-beta` does not have).

Because this mod adds the `Crucible` league, installing, enabling, or disabling it requires restarting the LocalExile servers.
