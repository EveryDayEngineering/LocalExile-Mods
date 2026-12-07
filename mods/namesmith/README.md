# Namesmith

> **Compatibility:** LocalExile `0.7.2-beta`+ (both rare item names, `/rename`, and rare monster names work natively via `GameEvents.MonsterName`)  
> **Works with:** Any loot filter (generated/custom names never break filter rules)

Replaces repetitive two-word rare item and rare monster names with millions of thematic fantasy names — and lets you **rename any item on your cursor**.

---

## Features

- **Custom Item Renaming:** Pick up any item onto your cursor and give it a permanent custom name that persists across stash, trades, and sessions.
- **Thematic Rare Item Drops:** Rare drops receive item-class-appropriate names (e.g. *Edge of Embers*, *The Devourer's Sundered Eye*, *Duskspike Volley*) that stay when crafted on.
- **Thematic Rare Monster Names:** Rare monsters roll epithets tailored to their monster family (undead, beasts, demons, constructs, humans — e.g. *Balizar the Heartless*, *Judge Oglor the Graveborn*).
- **Fully Editable Word Lists:** Customize patterns, weights, and word pools in `names.json` (saving hot-reloads the mod).

---

## Commands (`/rename` & `/namesmith`)

| Command | Description |
| --- | --- |
| `/rename <new name>` | Give the item currently on your cursor a permanent custom name |
| `/rename random` | Assign a freshly generated thematic name to the item on your cursor |
| `/rename clear` | Remove your custom name from the item on your cursor |
| `/namesmith item [count]` | Preview `count` generated rare item names in chat |
| `/namesmith monster [count]` | Preview `count` generated rare monster names in chat |

> **Note on `/rename`:** Currency, gems, divination cards, and quest items without a `Mods` component cannot hold a custom name. Unique items are excluded from the default `rename.rarities` setting because core LocalExile uses `Item.CustomName` on certain uniques/relics for mercenary and anoint checks; enable `"unique"` in settings if you explicitly want to rename uniques.

---

## Settings

| Setting | Default | Description |
| --- | --- | --- |
| `rename.enabled` / `maxLength` | `true` / `40` | Toggle `/rename` and max character length |
| `rename.rarities` / `markup` | `normal`, `magic`, `rare` / `false` | Which rarities can be renamed (`unique` opt-in); allow game text markup |
| `items.enabled` / `chance` / `kinds` | `true` / `100%` / all | Automatic naming on rare item drops |
| `monsters.enabled` / `chance` / `rarities` | `true` / `100%` / rare | Automatic naming on monster spawns |
| `monsters.friendly` / `named` | `false` / `false` | Also rename minions or already-named unique monsters |
