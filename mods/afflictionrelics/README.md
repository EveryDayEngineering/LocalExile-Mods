# Affliction Relics

Brings back two pieces of the Affliction league (3.23) as natural drops, through LocalExile's own mod API (no server
change):

- **That Which Was Taken** (Crimson Jewel): four random Wildwood charm modifiers, one per group, tiers up to its item
  level (the server's own roll), limited to 1. The server already gives it with The Light of Meaning from the King in
  the Mists; this mod makes it also drop like any jewel unique, with its own weight.
- **Wildwood charms** (Ursine, Lupine, Corvine): drop from kills, chests and strongboxes, always magic, with modifiers
  from their attribute's pool, tiers up to their item level. By default they get one or two modifiers (one prefix
  and/or one suffix): **an addition by this mod's author, not Affliction's rule**, which the `charmTwoModifiers`
  setting turns off for one modifier, as in Affliction. They go in the
  Wildwood Primalist's three Charm Sockets, which LocalExile already supports; `/wildwood` makes a character a
  Primalist without the league's quests.

Works with LocalExile 0.7.3-beta. Depends on the Game module. Disabling the mod removes its overlays and hooks: That Which
Was Taken is encounter-only again and charms stop dropping (items already found stay).

## Chat commands

- `/afflictionrelics`: what is on, and That Which Was Taken's weight and whether it can drop at the current area level.
- `/wildwood`: unlocks the Wildwood Primalist for the character (its Azmeri class flag and its four point flags) and opens
  the game's own Descendancy class selector on it. After the area reloads, its tree has eight points of its own; the
  three Charm Sockets take all eight. It takes the place of a Bloodline (one second ascendancy layer). Only the
  Primalist's own flags are set. A character with another Wildwood class's flag (Warden or Voodoo Shaman, which
  gm-commands' `/descendancy` gives) is refused until that class is cleared (`/descendancy none`). The choice is the
  character's and stays when the mod is off.
- `/wildwood remove`: leaves the Wildwood Primalist (its passives go; charms in its sockets go back to the inventory) and
  takes its flags off again. Leave enough inventory space for the charms. With a full inventory the game keeps
  them in inactive sockets until there is room on a later area load. If you closed the selector without choosing,
  this command clears the Primalist unlock and keeps your current class.

## Settings

| Setting | Default | Meaning |
|---|---|---|
| `enableTWWT` | `true` | That Which Was Taken drops |
| `twwtDropWeight` | `0.0605` | its weight among jewel uniques (game data T3; about 1.7% of jewel uniques) |
| `twwtMinAreaLevel` | `0` | 0: the game data's floor (20); 68: areas of level 68 or higher |
| `twwtDropChance` | `0.0002` | an extra chance of it per kill (times its item quantity), chest or strongbox: about 1 in 5,000 kills; 0 leaves only the jewel unique pool |
| `enableCharms` | `true` | charms drop |
| `charmDropRate` | `0.002` | chance per kill (times its item quantity), chest or strongbox |
| `charmMinAreaLevel` | `0` | 0: everywhere; 68: areas of level 68 or higher |
| `charmTwoModifiers` | `true` | **mod addition**: charms drop with one or two modifiers; off: one, as in Affliction |
| `excludeInertModifiers` | `true` | the 9 charm modifiers whose stats the server does not implement yet (6 stats: Banner, Maim vs Blinded, Berserker rage, …) never roll on new charms, That Which Was Taken or with currency; items that have one keep it. Checked against LocalExile 0.7.3-beta and its main branch of 2026-12-11: four more charm modifiers (flask charges from enemies with ailments, Guardian's no charges, Link beam ailments, corpse life) roll and work from the LocalExile release after 0.7.3-beta; on 0.7.3-beta they roll but do nothing yet |

The jewel weight redistributes existing unique drops. The extra chance adds drops and respects the level 20 floor.
The three charm bases roll independently, each at one third of the configured rate. At 100% this averages one charm
per roll before quantity scaling. A roll can give zero or multiple charms. Item rarity does not affect these rolls.

## Image

`icon.png`, the mod's image in Waypoint, was generated with ChatGPT for this mod by its author, who claims no rights to it:
anyone may use it.
