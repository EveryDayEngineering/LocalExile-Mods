# Forbidden Crafting

Crafting currencies for LocalExile 0.9.1-beta, built on Exciting Items' effects, Siphon Orb's transfer and the
Necropolis league's haunted modifiers, the Settlers league's runesmithing enchantments and the Scourge league's modifiers:

- **Forbidden Orb of Siphoning** (Siphon Orb by mrnamwen, as Forbidden Crafting's own orb, beside siphon-orb) moves an
  explicit prefix or suffix from one magic or rare item to another through a **Charged Forbidden Orb of Siphoning**.
- **Orb of Empowerment** empowers a random explicit modifier of a magic, rare or unique item.
- **Orb of Awakening** adds a unique item's modifier as an extra implicit.
- **Orb of Implicit Siphoning** moves an extra implicit to another item through a **Charged Orb of Implicit Siphoning**.
- **Necropolis Orb** adds a random haunted modifier, like an Exalted Orb.
- **Rune Orb** enchants a weapon with a random runesmithing enchantment.
- **Labyrinth Orb** enchants a helmet, gloves, boots or belt with a random Labyrinth enchantment (Izaro's Divine Font).
- **Scourge Orb** adds a random beneficial Scourge modifier to an item, in its own Scourge layer.
- **Orb of Unique Siphoning** takes an explicit modifier out of a unique item into a **Charged Orb of Unique Siphoning**,
  which adds it to a magic or rare item.

Siphoning requires items in your backpack or an open private personal stash tab. Items offered in trade are locked.

## Forbidden Orb of Siphoning

Siphon Orb's transfer (`siphon-orb`, by mrnamwen) as Forbidden Crafting's own orbs. They are separate items, so
Forbidden Crafting installs beside siphon-orb: each mod's orbs work on their own, and a Charged Orb works only with
its own mod.

1. **Forbidden Orb of Siphoning** on an identified, uncorrupted, unmirrored magic or rare item: choose one of its
   explicit prefixes or suffixes (fractured ones are locked). It leaves the item into a **Charged Forbidden Orb of
   Siphoning**.
2. **Charged Forbidden Orb of Siphoning** on another magic or rare item: choose the explicit it replaces. Locked rows
   say why: fractured, a modifier of the same group already there, the same modifier already there, or the
   prefix/suffix caps (magic 1/1, rare 3/3, jewels 2/2; a prefix may replace a suffix while the caps allow it,
   `siphonCrossSlot`).
3. The modifier keeps its exact values, so an empowered one stays empowered (`siphonExactValues`).

Modifiers the Orb of Unique Siphoning implanted are left to that orb: the Forbidden Orb of Siphoning neither takes nor
replaces them. A choice is carried out only if the modifier is still on the item as it was. The window is the shared
Forbidden Crafting picker; the chat fallback is `/fc pick N` and `/fc cancel`. Drops follow Siphon Orb: a weight in
the currency pool (25), from area level 45, with its sources and monster rarities. With siphon-orb installed too, both
mods' orbs drop: lower `siphonDropWeight` (or turn `siphonDrops` off) to keep the total as before.
`docs/SIPHON_ORIGIN.md` says what came from the original and what was changed.

## Orb of Empowerment (0.2.0)

Right click the orb, then left click a magic, rare or unique item (not worn): one random explicit modifier gets every
value times 1 + a percent from `empowermentPercent`, as Exciting Items' empowered modifier (its rounding, and its rule
that a value which picks something, a fixed switch or a downside is never scaled). The new values are the modifier's
own: they stay through relogs and restarts and move with the modifier through Siphon Orb.
Since 0.5.8 a fixed +1 that counts something is scaled too, where Exciting Items leaves it: gem levels, additional
projectiles, chains, pierces, curses, totems, traps, mines and minions allowed, and maximum charges (a negative one,
such as -1 maximum Endurance Charges, stays out as a downside).
Since 0.5.9 a granted skill's or support's shown level ("Grants Level 10 Enduring Cry Skill", "Socketed Gems are
Supported by Level X") is never chosen: the game takes the level from the skill's data, so it would change nothing.

- An item takes at most `empowermentMaxPerItem` empowered modifiers. A modifier counts as empowered when this orb did
  it (kept in the item's data) or when a value is past what the modifier can roll (Exciting Items' drops).
- No modifier is ever empowered twice. With `empowermentReroll` on, an item at the limit has one of this orb's
  modifiers rerolled from its values before, never stacking.
- With both `empowermentReroll` and `empowermentReselect` on, the orb restores one previous empowerment and
  rolls a fresh percentage on a random eligible modifier. The same modifier and even the same result can recur.
  At a limit of one, a bow with empowered critical chance can regain its original critical chance and gain
  empowered fire damage instead. Other modifiers keep their values. Each successful use costs one orb.
- A refusal costs nothing. The chat explains why, for example when no matching original roll is available.

## Orb of Awakening (0.3.0)

Right click the orb, then left click a magic, rare or unique piece of gear or jewel: it gets one unique item's
modifier as an extra implicit. The pool is Exciting Items' (every unique's modifiers, built from the game's data), with
its placement modes (`awakeningMode`: wild, thematic, sanity) and its weights (a modifier of a rarer unique comes up
less often, by the live drop weights, NoMoreT0's included). A mechanical modifier works where LocalExile counts it
from the modifier rather than the item: Mageblood's does on this release.

- Explicits, the base's and the unique's own implicits, enchants and Crucible are never touched.
- An item takes at most `awakeningMaxImplicits` extra implicits (Exciting Items' count too). At the limit the orb
  replaces one of them, or refuses (`awakeningAtLimit`).
- Like Exciting Items, a modifier only kinds of item the orb does not take have (a flask's) may land on any gear, where
  it may do nothing.
- Nothing is spent when the item cannot take it; the chat says why.

## Orb of Implicit Siphoning (0.4.0; picker window 0.5.0; icons 0.5.15)

1. Right click the orb, then left click an item (inventory or stash, not worn). The chat lists its extra implicits
   (those Exciting Items or an Orb of Awakening added, or one moved here); `/fc pick <number>` siphons one, with its
   values exactly, into a **Charged Orb of Implicit Siphoning** in the inventory. `/fc cancel` stops; nothing is spent.
2. Right click the Charged Orb, then left click another item: the modifier becomes an extra implicit there. An item at
   its limit (`implicitSiphoningMaxImplicits`) asks which extra implicit to replace (`/fc pick`).

- No slot restriction: Mageblood's implicit goes on a rare Stygian Vise, a Headhunter or a ring. A modifier bound to a
  kind of item gets a warning on another (it may do nothing there), never a refusal.
- The orb, the item and the Charged Orb change in one save transaction. A pick finds the orb and the item again and
  checks the chosen implicit is still there as it was; anything moved or changed means nothing is spent.
- A waiting choice ends on leaving the area or the game. A Charged Orb keeps its modifier through relogs and restarts.
- With the client half installed, the choice opens a picker window (Siphon Orb 1.1.1's, for implicits); the chat's
  numbered list and `/fc pick` stay the fallback. The window closes on leaving an area and is forgotten on a disconnect.
- `implicitSiphoningCoreImplicits` (off): easy mode, the orb also takes an item's own implicits. A target's own
  implicits are never replaced.

A script mod with a client half (a `.datpatch.json`, item files, icons and `forbiddencrafting.Client.dll`, the picker
window, built from `Client/` against LECE's client SDK): install it with Waypoint
(**Mods → Install from folder…**) with **LECE 1.8.0 or newer in the 1.x series** so the client gets the new items and
completes the pre-area merged-content handshake, then restart the game. Its datpatch is merged after
Siphon Orb's, so Siphon Orb's appended rows keep their places. If a charged orb caused a Buffer Underflow on area entry
after updating the server mod, restart the Gateway once so previously loaded stash items pick up the restored modifier
components.

## Necropolis Orb (0.5.2; icon 0.5.3)

Right click the orb, then left click a magic or rare helmet, body armour, gloves or boots with a free prefix or suffix
(a magic item holds one of each, a rare the server's own limit): it gets one more explicit modifier, one of the
Necropolis league's 51 haunted modifiers. The pool is read from the game's data (item modifiers with a spawn weight on a
`necropolis_*` tag), with their own values, levels (not above the item level), families (never twice) and weights for
each of the four kinds of item. Nothing else on the item changes.

The modifiers the server does not run yet are left out by `necropolisExcluded` (all resistances, gem socket colour,
the three "resistance cannot be penetrated", Arcane Surge on spending mana, accuracy per Dexterity) and so, until they
are checked, are avoid ignite and avoid shock. The modifier is an ordinary explicit, so Orb of Empowerment and Siphon
Orb take it like any other.

## Rune Orb (0.5.4; icon 0.5.5)

Right click the orb, then left click a magic, rare or unique weapon: it gets one of the Settlers league's runesmithing
enchantments (the game's `Village*` item modifiers) as an enchant, every one alike, with its own values. A second use
replaces the enchant this orb gave; other enchants, the explicits, implicits, sockets and the Crucible tree stay.
`runeMode` Classic keeps the league's rule that the two-handed variants and their one-handed counterparts go on their
own kind of weapon; NoLimit puts any of them on any weapon. `runeExcluded` leaves out the enchantments the server does
not run yet and the unverified ones (48 by default; 114 remain).

## Labyrinth Orb (0.6.0)

Right click the orb, then left click an identified, uncorrupted, unmirrored helmet, gloves, boots or belt: it gets one
of the Lord's Labyrinth's enchantments (the game's GenerationType 10 item modifiers with a helmet, gloves, boots or belt
spawn tag, the Divine Font's pool), for its kind and item level, by their own spawn weights. A second use replaces the
enchantment this orb gave; other enchants, explicits, implicits, sockets and the Crucible tree stay. Helmets use their
skill enchantments (item level 66 and 75), gloves their on-hit/on-kill Word–Commandment enchantments (32–75), boots
their enchantments (53–75), and belts the 15 Eternal Labyrinth enchantments (item level 83).
`labyrinthExcluded` leaves out enchantments (Mods Ids) by name.

## Scourge Orb (0.5.6; icon 0.5.7)

Right click the orb, then left click a magic, rare or unique item: it gets one of the Scourge league's beneficial
modifiers (the game's `HellscapeUpside*` item modifiers) in the item's own Scourge list, which the client shows as
orange lines among the explicits. Its values are the league's own. The item is not corrupted, and its explicits,
implicits, enchants, sockets and Crucible tree stay. The league's tiers follow the item level: tier 1 from 1, tier 2
from 45, tiers 3 and 4 from 68.

- `scourgeMode` Classic rolls the league's modifiers for the item's kind by the league's weights. NoLimit rolls any of
  them, by its own weight, on any equipment where it does something: a modifier with a local stat stays on the kind of
  item it was made for (weapon, armour, shield …).
- `scourgeMaxMods` (1-3) Scourge modifiers on one item; at the limit `scourgeAtLimit` rerolls one of them (or refuses).
  No two of them share a modifier family.
- `scourgeExcluded` leaves out the modifiers the server does not run yet and the unverified ones (90 by default; 826 remain).
- With `empowermentScourge` the Orb of Empowerment may choose a Scourge modifier too.

## Orb of Unique Siphoning (0.5.10; auras and partly working modifiers left out 0.5.11, item auras and icons 0.5.12; picker window on a unique item 0.5.20; item names in it 0.5.21)

Right click the orb, then left click an identified unique item (not corrupted or mirrored): choose one of its explicit
modifiers in the picker window (or in chat). The modifier leaves the unique and goes, whole (every stat of it, its
values as they are, an empowered one too), into a Charged Orb of Unique Siphoning. Right click the Charged Orb, then
left click a magic or rare item: the modifier becomes one of its explicits, after the ones it has.

- A unique's modifier is neither a prefix nor a suffix: it takes no affix place, so a rare keeps its 3 + 3 affixes.
  `uniqueSiphoningMaxMods` (1-3) unique modifiers fit on one item; at the limit `uniqueSiphoningAtLimit` lets you
  choose the one it replaces (or refuses). Two modifiers of one modifier group never meet on an item.
- `uniqueSiphoningMode` Classic: a modifier goes only on the kind of item it comes from: a weapon's on any weapon, a
  belt's on belts and so on. NoLimit: on any equipment, except a modifier that works only on its own item (a local
  stat, gems in its sockets, a slot like The Squire's off-hand), which keeps to its kind.
- `uniqueSiphoningItems` the kinds of item that can take one.
- `uniqueSiphoningExcluded` leaves out the modifiers the server does not run and the technical ones (sockets, indexes,
  passive trees), the nearby auras and the partly working ones: 416 by default (0.5.12: the items' own auras too). Unique jewels, flasks and other items that are not equipment cannot be siphoned.
- A moved modifier is an explicit like any other: Orb of Empowerment can empower it, and Siphon Orb can move it on
  between magic and rare items.

## Commands

- `/fc pick <number>`, `/fc cancel`: answer an Orb of Implicit or Unique Siphoning's choice.
- `/fc give <empowerment|awakening|siphoning|necropolis|rune|labyrinth|scourge|unique|siphon|all> [count]`: test currency in the inventory (`siphon`: Forbidden Orb of Siphoning, `siphoning`: Orb of Implicit Siphoning); only on a loopback connection while `allowGiveCommand` is on.

## Settings

| Setting | Default | Meaning |
|---|---|---|
| `enableEmpowerment`, `enableAwakening`, `enableImplicitSiphoning` | `true` | each currency drops and works |
| `empowermentDropChance` | `0.0004` | chance per kill (times its item quantity), chest or strongbox: about 1 in 2,500 kills, 1 in 250 at ten times the item quantity |
| `awakeningDropChance`, `implicitSiphoningDropChance`, `labyrinthDropChance` | `0.0004` | as above |
| `enableLabyrinth` | `true` | Labyrinth Orb drops and works |
| `labyrinthExcluded` | none | Labyrinth enchantments (Mods Ids) never added |
| `*MinAreaLevel` | `1` | the lowest area level it drops in |
| `empowermentPercent` | `200`-`1000` | how much stronger, picked in this range per use |
| `empowermentMaxPerItem` | `1` | empowered modifiers an item can have |
| `empowermentReroll` | `false` | at the limit, reroll one of the orb's modifiers instead of refusing |
| `empowermentReselect` | `false` | with rerolls enabled, pick the modifier again as well as the percentage |
| `empowermentRarities` | magic, rare, unique | the items it works on |
| `empowermentScourge` | `true` | the orb may also empower a Scourge modifier |
| `awakeningMode` | `wild` | which unique modifiers fit an item (Exciting Items' modes) |
| `awakeningRarityWeights` | `true` | rarer uniques' modifiers come up less often |
| `awakeningMaxImplicits` | `1` | extra implicits an item can have (1-3) |
| `awakeningAtLimit` | `replace` | at the limit: replace one, or refuse |
| `awakeningRarities`, `awakeningItems` | all; gear and jewels | the items it works on |
| `implicitSiphoningMaxImplicits` | `1` | extra implicits an item can have before the Charged Orb replaces one (1-3) |
| `implicitSiphoningCoreImplicits` | `false` | easy mode: siphon an item's own implicits too |
| `enableUniqueSiphoning` | `true` | Orb of Unique Siphoning drops and works |
| `uniqueSiphoningDropChance`, `uniqueSiphoningMinAreaLevel` | `0.0004`, `1` | as the other orbs |
| `uniqueSiphoningMode` | `classic` | Classic: on the modifier's own kind of item; NoLimit: anywhere, bound modifiers on their kind |
| `uniqueSiphoningMaxMods`, `uniqueSiphoningAtLimit` | `1`, `replace` | unique modifiers on one item (1-3); at the limit choose one to replace, or refuse |
| `uniqueSiphoningItems` | all equipment | the kinds of item that can take one |
| `uniqueSiphoningExcluded` | 416 modifiers | never taken or implanted |
| `enableSiphon` | `true` | Forbidden Orb of Siphoning drops and works |
| `siphonDrops` | `true` | Forbidden Orbs of Siphoning drop |
| `siphonDropWeight` | `25` | weight in the currency drop pool |
| `siphonMinAreaLevel` / `siphonMaxAreaLevel` | `45` / `0` | area levels it drops in (0: no maximum) |
| `siphonSources` | all five | monster kills, containers, strongboxes, boss bonus, map currency |
| `siphonMonsterRarity` | all five | normal, magic, rare, unique, boss |
| `siphonCrossSlot` | `true` | a stored prefix may replace a suffix (and back) within the caps |
| `siphonExactValues` | `true` | exact values; off, rolled again in the modifier's range |
| `allowGiveCommand` | `false` | `/fc give` works (a test tool; gm-commands gives items too) |

Icons (see `docs/PROVENANCE.md`): since 0.5.15 every orb, Orbs of Siphoning and of Implicit Siphoning included, has its
own icon, and since 0.5.17 the mod has its own image in Waypoint (`icon.png`), each generated with ChatGPT on Gerden's account and free to use; the mod holds no art of the game or of another mod.

## Localization

- **Picker UI**: automatically switches to Chinese when the client uses a Chinese locale or a community Chinese patch (detected from `BaseItemTypes` via LECE); English clients remain unchanged.
- **Picker modifier text (optional)**: by default, modifier lines in the siphoning picker use the server's English `stat_descriptions`. If your client uses a translation patch that replaces the default block of `Metadata/StatDescriptions/stat_descriptions.txt`, extract that file from `Client/Content.ggpk` (for example with VisualGGPK3) and place it at `Client/Metadata/StatDescriptions/stat_descriptions.txt`. Restart the server and the picker will automatically load and cache the localized modifier lines.

## License

Apache License 2.0 (`LICENSE`). Built on two official LocalExile mods, both Apache-2.0: Orb of Siphoning by mrnamwen
(the Orb of Siphoning, the picker window, the siphoning sessions) and Exciting Items by marshmellion (the Orbs of
Empowerment and Awakening). Where every file and icon comes from: `docs/PROVENANCE.md`; see also `NOTICE`,
`THIRD_PARTY_NOTICES.md` and `docs/SIPHON_ORIGIN.md`. The icons generated for Forbidden Crafting are free to use.
