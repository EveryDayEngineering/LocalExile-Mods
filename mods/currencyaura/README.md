# Currency Aura

Auto-loots currency around you while you play, the same way gold is picked up: walk near it and it goes into your
inventory. That covers all stackable currency (orbs, scrolls, essences, fossils, oils, catalysts, splinters, Stacked
Decks, Lifeforce ...) and, if you want them, divination cards, scarabs and the other fragments: Sacrifice and Mortal
fragments, Shaper, Elder and Uber Elder fragments, Yriel's Key, crests, Timeless emblems, Simulacrum, Breachstones,
Maven and other invitations, Reliquary Keys, Allflame Embers and Echoes.

- Gear, flasks, gems and maps are never picked up.
- A stack is picked up only when all of it fits in your inventory, and an item that doesn't stack (a Breachstone, an
  emblem, a key ...) only into a free cell; with a full inventory it stays on the ground.
- Items left behind when you leave an area are picked up when you come back to it.
- **Pickup delay** (on by default, 2 seconds): drops land and show their label and beam first, so you still see the big
  ones, and go into your inventory after the delay. The timer starts when an item drops within about a screen of you
  (60 cells), or when you first come that close to it. Turn it off to pick up at once.
- In a party, items the loot allocation gives to another player are left for them.
- Only your own or shared drops; items you dropped yourself stay where you put them.

Enable it with Waypoint or `/mod_enable currencyaura`.

## Chat commands

| Command | What it does |
|---|---|
| `/currencyaura` | Shows the current settings |
| `/currencyaura on` / `off` | Turns auto-loot on or off |
| `/currencyaura radius <5-100>` | Sets the pickup radius in cells |
| `/currencyaura delay on` / `off` | Pickup delay on or off |
| `/currencyaura delay <seconds>` | Sets the delay (0.5 to 15 seconds) and turns it on |
| `/currencyaura cards on` / `off` | Divination cards on or off |
| `/currencyaura scarabs on` / `off` | Scarabs on or off |
| `/currencyaura fragments on` / `off` | The other fragments and keys on or off |
| `/currencyaura skip <item>` | Never picks up this item (exact name, e.g. `Scroll Fragment`) |
| `/currencyaura unskip <item>` | Removes it from the never-pick-up list |

The commands save the settings.

## Settings

Editable in Waypoint's Mods panel, or in `data/mods/currencyaura.json`:

| Setting | Default | What it does |
|---|---|---|
| Auto-loot on (`enabled`) | on | Picks up currency near you |
| Pickup radius (`radius`) | 25 cells | 5 to 100; gold's own auto-loot reaches 15 |
| Let me see drops first (`delay`) | on | Waits before picking an item up, so you see it drop first |
| Pickup delay (`delaySeconds`) | 2 s | 0.5 to 15 seconds after the drop; shown while the delay is on |
| Divination cards (`cards`) | on | Also picks up divination cards |
| Scarabs (`scarabs`) | on | Also picks up scarabs |
| Fragments and keys (`fragments`) | on | Also picks up the other fragments, Breachstones, emblems, invitations, keys, Allflame Embers and Echoes |
| Never pick up (`skip`) | empty | Exact item names or metadata ids left on the ground |

## LocalExile versions

The LocalExile release after 0.7.2-beta: version 1.2.0 uses the party loot allocation (`InstanceGround.AllocatedToOther`)
merged into LocalExile after 0.7.2-beta. Version 1.0.2 works with 0.6.0-beta to 0.7.1-beta.
