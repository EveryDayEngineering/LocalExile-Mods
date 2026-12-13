# Passive Loadouts

Keep several named passive skill trees per character and switch between them, the way the Atlas keeps its trees.

The active loadout is the character's own passive tree: allocate, refund and respec it as always, and its nodes give
the character's stats. Switching to another loadout stores the current tree in its loadout, then puts the chosen one's
nodes in its place. The new tree is checked as an allocation is (the character's passive points, a connected path
from the class start, ascendancy points) and saved with the loadouts in one write. Then the stats are rebuilt and the
client's passive tree is redrawn. Switching is free and works anywhere.

The client has no passive tree selector of its own (its tree selector belongs to the Atlas). With the optional LECE
client half installed, loadout tabs appear in the passive skill tree header; without it (or for renaming and removing
loadouts), the `/tree` chat command does the same.

## Passive tree & inventory tabs (LECE)

When the LECE client half (`passiveloadouts.Client.dll`) is loaded:

- Opening the **passive skill tree** shows 3 fixed loadout buttons (`Tree 1`, `Tree 2`, `Tree 3`) centred across the
  bottom of the tree header, with the active loadout marked in brackets (`[ Tree 1 ]`).
  - Click another loadout's tab to switch to it immediately; the server saves, swaps your gear and tree, and updates the tabs.
  - Click the active loadout's tab to rename it inline (type the new name and press Enter or click `Save`).
- Opening the **inventory** shows the 3 loadout buttons stacked vertically between the helmet and offhand slots (above
  the amulet) so you can switch gear and passive tree loadouts directly from the inventory screen.

## Commands

| Command | Does |
|---|---|
| `/tree` (or `/tree list`) | lists the 3 loadouts, their passive/jewel/gear counts and which is active |
| `/tree <n\|name>` | switches to loadout `n` (1–3) or the one with that name |
| `/tree rename [<n\|name>] <name>` | renames a loadout (without the first argument, the active one) |

A loadout's name is up to 32 characters long. It cannot be only a number, because numbers pick loadouts by position.
Each character has 3 loadouts (`Tree 1`, `Tree 2`, `Tree 3`), with `Tree 1` starting as its current tree.

## What a loadout holds

- The allocated passives and their mastery effects.
- Socketed passive tree jewels (including cluster jewels) and their cluster passives, plus all equipped gear (armour,
  weapons including weapon swap, jewellery, and flasks, with their socketed gems). Each loadout keeps its own items so
  you can switch without unequipping anything; unused loadouts start with empty gear slots.
- Skill bar bindings, so each loadout keeps your skills in their assigned hotbar slots when switching back and forth.
- The ascendancy class and its allocated ascendancy passives. New loadouts start with your character's current
  ascendancy; if you change ascendancy in the Labyrinth on one loadout, your other loadouts keep theirs. Switching
  between loadouts with different ascendancies reloads the current area in place so the client updates your ascendancy
  tree. Earned Labyrinth ascendancy points stay on the character.
- The second ascendancy layer's passives (a Wildwood or Bloodline choice), under the same rule.

These are the character's and stay the same in every loadout: the level and passive points, refund points, Wildwood
charms, and tattoos. A loadout that no longer fits the character (fewer points, say) is refused with the reason, and the
active tree stays as it was.

## Saves

A character's loadouts are saved in its character save, under the module data key `passiveloadouts`. They are written
in the same transaction as the passives a switch changes. Removing the mod leaves the character's current tree as it is.

## LocalExile versions

Built and tested against LocalExile `main` after v0.7.3-beta. It needs no change in LocalExile.
