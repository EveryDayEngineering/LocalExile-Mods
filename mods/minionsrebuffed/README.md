# Minions Rebuffed

A server script for LocalExile `0.7.3-beta` in all leagues. It requires the Game module.
For source installs, `0.7.3-beta` adds script discovery in the `Server/` folder.

The default settings approximate earlier minion balance. A level 20 Raise Spectre gem raises
level 76 spectres, and a level 25 gem raises level 83 spectres. Other minion skills gain 25% more
life and, except for item-based damage, 25% more damage at every gem level. Regular Minion Damage
Support scales from 25% to 49% more damage over levels 1–20. Both regular and Awakened Minion
Damage Support lose the life penalty. Kills by your minions, totems, traps and mines also count
toward your own on-kill effects.

## Commands

- `/spectre` targets the nearest eligible corpse within 80 units.
- `/spectre <name>` limits the search to names containing the supplied text, ignoring case.
  For example, `/spectre flame sentinel` matches a multi-word name.

Use the command while alive and outside town with a usable, self-cast Raise Spectre skill.
It picks the first eligible base or transfigured version. Totems, traps and mines cannot aim
at a specific corpse. The corpse must belong to a hostile monster the server supports.
Shattered and consumed corpses are excluded. Some bosses may behave differently as spectres.

The command requests a normal cast. Costs, cast restrictions and summon limits still apply.
Another player can consume the corpse before the cast finishes. By default, the command
suppresses Spell Echo for that cast only. Manual casts keep their normal repeats.

## Settings

Saving changes in Waypoint reloads the mod without a server restart. Invalid values fall back
to their declared defaults. The game refreshes existing minions when it recalculates their stats.
Disabling the mod removes its command and modifiers. Spectres raised through the skill follow
the game's normal persistence rules.

| Setting | Default | Range / Type | Effect |
| --- | --- | --- | --- |
| `enabled` | `true` | bool | Enable the command and all modifiers. |
| `spectres.oldLevel` | `true` | bool | Approximate the pre-3.19 level curve for base and transfigured Raise Spectre. |
| `spectres.extraLevels` | `0` | `-20`..`30` | Adjust the chosen level curve before applying the cap. |
| `spectres.maxLevel` | `100` | `1`..`100` | Cap the final monster level. The minimum level is 1. |
| `spectres.moreDamage` | `0` | `-90`..`1000` (%) | Multiply spectre damage by this percentage adjustment. |
| `spectres.moreLife` | `0` | `-90`..`1000` (%) | Multiply spectre life by this percentage adjustment. |
| `spectres.anyCorpse` | `true` | bool | Allow normally restricted corpses. Turning this off disables `/spectre` and restores normal corpse rules. |
| `spectres.uniques` | `true` | bool | Include unique monsters when `anyCorpse` is on. Turning this off also excludes unique bosses. |
| `spectres.bosses` | `true` | bool | Include unique map, Atlas and pinnacle bosses when `uniques` is on. |
| `spectres.commandIgnoresSpellEcho` | `true` | bool | Suppress Spell Echo repeats for `/spectre`. |
| `minions.oldScaling` | `true` | bool | Apply the following two multipliers to non-spectre minion skills. |
| `minions.moreDamage` | `25` | `0`..`1000` (%) | Increase damage except for Animate Guardian, Animate Weapon, Blink Arrow, Mirror Arrow and their variants. |
| `minions.moreLife` | `25` | `0`..`1000` (%) | Increase life, including for skills excluded from the damage bonus. |
| `supports.oldMinionDamage` | `true` | bool | Increase regular Minion Damage Support scaling. Awakened damage stays unchanged. |
| `supports.noLifePenalty` | `true` | bool | Remove the 25% less maximum life penalty from both versions of Minion Damage Support. |
| `kills.minionKillsAreYours` | `true` | bool | Apply your on-kill effects to kills by your minions, totems, traps and mines. |
