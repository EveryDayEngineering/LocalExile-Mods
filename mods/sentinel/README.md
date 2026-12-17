# Sentinel

Brings back the **Sentinel** league as it stood after the 3.18.0e hotfix, as its own league, `Sentinel`, with the
Sentinels below. Its characters go to Standard when it ends. The client still has the league's items, models, HUD,
Controller panel and tables, so everything but the assembly window works on a vanilla client. The modifier weights and
levels, the base drop levels and the modifier texts match the 3.18.0 client's own tables.

## Features

- **Sentinel League**: adds the `Sentinel` league next to the standard leagues, with the Standard league's rules plus
  the Sentinels. Standard and the other leagues are not affected.
- **Drops**: monsters drop Stalker, Pandemonium and Apex Sentinels in maps, the campaign's combat areas and Vaal side
  areas, but not in unique maps (3.18.0e). Bases follow the 3.18.0 drop levels, weighted toward the monster's level, as
  other item bases are. Magic and rare Sentinels drop unidentified, with 3.18.0 modifier weights and levels: magic
  ones have one or two modifiers, rare ones four to six. Normal Sentinels drop identified, with only their base's
  implicit modifiers. Item quantity applies.
- **Sentinel slots**: the three Sentinel slots of the inventory take only identified Sentinels, each type in its own
  slot. Once a Sentinel has deployed in an area, the slots stay locked there.
- **Deploying**: the Sentinel HUD deploys each equipped Sentinel once per area. A deployed Sentinel spends a charge,
  follows you and empowers enemies within its beam range. It stops when it reaches its enemy limit, when its duration
  ends, or when you dismiss it. In Act areas it deploys at any character level (3.18.0d). The drone plays the
  client's own animations: its core pops open as it deploys, and it casts its beam skill at each enemy it empowers.
  - Stalker: one enemy at a time.
  - Pandemonium: every enemy in reach at once, then it is spent.
  - Apex: only rare and unique enemies, one more of them than at launch (3.18.0e).
  - The Sentinel's modifiers add duration, enemy limit, Empowerment, item quantity and rarity, and reward chances.
  - Chaining Sentinels hop from an empowered enemy to the next one, and chaining range modifiers lengthen the hop.
  - Deploying can grant the character a shrine buff, Adrenaline, Tailwind, Unholy Might or charges for the modifier's
    duration, and a Sentinel with aura modifiers grants its level 20 auras while it stays deployed. A refresh
    modifier can give the Sentinel another deployment in the area.
  - An upgrade modifier can turn a Normal enemy Rare when the Sentinel empowers it. Only the area's own monsters
    are upgraded, not summoned or encounter monsters.
  - Sentinels cannot empower bosses that leave without dropping items: Piety in The Crematorium (3.18.0b), and
    Malachai, The Nightmare, and Catarina, Master of Undeath, in their first phase (3.18.0e).
- **Empowerment**: a beam in the Sentinel's color strikes the enemy, which recovers to full life, grows larger and
  glows in that color. It gives more item quantity, rarity and experience, deals more damage and is tougher. The
  rewards it won show as symbols above it until it dies.
- **Sentinel Controller**: the first Sentinel Cache a character opens holds the Controller. Using it opens its power
  tree (the `'` key). Empowered enemies give Sentinel Power when they die, twice as much from Apex Sentinels, and the
  filaments power the slots and the tree's bonuses. Every node acts, including the ones that upgrade found Normal
  Sentinels to Magic and duplicate found Sentinels and Power Cores, Apex Sentinels sapping the enemies they empower,
  Stalker Sentinels duplicating them, Pandemonium Sentinels refilling flasks and a Vaal skill's souls or bringing
  packs of monsters on deployment, and rewards favouring less common kinds.
- **Sentinel Caches**: league chests in the campaign's combat areas and maps, at the client's league chance. They hold
  Sentinels.
- **Unmodifiable**: Magic, rare and unique Sentinels drop unidentified, and currency other than identification does
  not work on them.
- **Unique Sentinels**: the 17 unique Sentinels drop only as Sentinel rewards, unidentified. The Cosmic Apex ones
  empower only their own map boss and are destroyed when they do. The Benefactor grants all five of its auras (to you,
  not yet to allies near you), and the enemies The Infested empowers release Blood Worms when they die. The Ancient
  Angler's fish and water have no effect, as the server has no fishing.
- **Power Cores and Recombinators**: drop as Sentinel rewards. Right-clicking one opens the assembly window, where you
  choose two Sentinels of one type (Power Cores) or two items of one class (Recombinators). The result keeps modifiers
  from both under the 3.18.0 rules. A Power Core can make a special base, raise a modifier's tier or add a modifier,
  and the Transforming, Amplifying and Augmenting cores make their outcome likelier. A Recombinator takes corrupted
  and mirrored items, offers every explicit modifier of both inputs (influenced, drop-only and recombinator-only ones
  too), gives the inputs' average item level, can move a modifier a tier, and can add a recombinator-only modifier of
  the item's class into an open affix.
- **Rewards**: each reward modifier is a chance for an empowered enemy to drop one extra item of that kind: currency,
  a unique, a gem, a map, a divination card, a scarab, a Rare armour piece or weapon, or another Sentinel. Reward
  kinds this server has no generator for yet (essences, fossils, league currencies and others) drop currency.

## Settings

Configured via `settings.json`:

- `dropRate` (default `1`, range `0–20`): multiplier on how often Sentinels drop. Zero turns drops off.
- `unlockAllSlots` (default on): gives every character the Sentinel Controller and powers all three slots. With it
  off, a character gets the Controller by picking it up from the first Sentinel Cache. A character that opened that
  cache with version 0.2.1 or earlier but left the Controller on the ground needs this setting on.
- `empowermentScale` (default `1`, range `0–5`): multiplier on what Empowerment does to an enemy.
- `rewardChanceScale` (default `1`, range `0–10`): multiplier on the reward modifiers' chances.

## Mod estimates

GGG never published these values. Every number below is ours and may change.

- **Drop rate**: about one Sentinel per 600 normal monsters before item quantity. Magic monsters drop one 3 times as
  often, rare monsters 12 times and unique monsters 25 times. Item quantity counts up to 20 times. A dropped Sentinel
  is normal at 55%, magic at 33% and rare at 12%.
- **Empowerment**: per point, the enemy gets 1% monster toughness, 0.5% damage, 1% item rarity, 0.5% item quantity and
  1% experience.
- **League rewards**: a Sentinel reward is a unique Sentinel at 3%, and a Power Core or Recombinator at 35%. Among
  those, a plain Power Core weighs 60, each specialised core 10 and each Recombinator 3.
- **Power Cores**: a special base, a tier upgrade and an added modifier at 5% each. The Transforming core raises the
  special base to 40%, the Amplifying core the tier upgrade and the Augmenting core the added modifier. The Sentinel's
  item level is the inputs' average plus two, at most the higher input's.
- **Recombinators**: a modifier moves a tier at 10%, and a recombinator-only modifier is added at 2% (the wiki's
  estimate) when its side has room.
- **Chaining**: a chain hops 35 grid cells before chaining range modifiers.
- **Apex level rewards** (3.18.0e): Apex Sentinels give rare and unique enemies 0.4% more rewards per monster level.
- **Beams**: a beam shows for 0.5 seconds from a Stalker, 0.8 from a Pandemonium and 1.2 from an Apex Sentinel.
- **Drones**: a Stalker beams every 0.3 seconds, a Pandemonium bursts after 0.8 seconds and an Apex beams every 1.2
  seconds (their beam skills' cast times). A drone keeps 9 grid cells behind you and 5 to the side.
- **Controller nodes**: the Stalker's duplicate is another of the enemy's kind beside it, empowered too; an enemy it
  upgrades to Rare can be duplicated as well. The Pandemonium's packs are two of four to six Normal monsters of the
  kinds in the area's packs (also once the area is cleared), 25 grid cells away, before its burst; a cleared area the
  server draws no packs for gets none. Less common
  rewards: each reward chance below the Sentinel's highest moves to the geometric mean of the two, keeping their total.
- **The Infested**: its worms (the client's Blood Worms, at most five, no items or experience) come out where each
  enemy it empowered dies. The worms of at most two deaths come each tick, and at most twelve deaths wait.
- **Turning the mod off**: the monsters the Sentinels brought (packs, worms and copies) leave the area, and the
  enemies they empowered lose their Empowerment and the Apex's Sap.
- **Reward symbols**: 60% of the client's size and raised above the enemy, matched to 3.18 league footage.

## Client half

The client half is optional and needs LocalExile-ClientExtender (LECE) 1.7.0 or later. It adds:

- **The assembly window** (`sentinel.Client.dll`): the 3.29 client has no Sentinel assembly window of its own.
  Without it, right-clicking a Power Core or a Recombinator lists the candidates in chat, and
  `/assemble <first> <second>` combines two of them.
- **The 14 Sentinel modifiers the 3.29 client no longer has** (`patches/sentinel.datpatch.json`), with their 3.18.0
  values: Hostile, Insistent and Combative (aggro radius), Ample to Capacious (+1 to +10 charges), of Reprieve, of
  Solace and of Serenity (reduced Empowerment), and of Mystery (Sentinel reward chance). The server rolls them only
  when its own client has the patch merged; then every player needs the client half. A Sentinel keeps these
  modifiers apart from its others, so it still loads without the mod or the patch and only lacks them until both
  return.

## Other leagues

The mod runs only in leagues that list it. To add Sentinels to another league, add the mod in
`data/league-modules.json` and restart the servers, for example:

```json
{ "Standard": { "add": ["sentinel"] } }
```

## Compatibility

Requires a LocalExile build whose item serializer sends the SentinelDrone item component
([LocalExile#2347](https://github.com/LocalExile/LocalExile/pull/2347)) and whose charge grants can name their own
duration ([LocalExile#2417](https://github.com/LocalExile/LocalExile/pull/2417)).

Because this mod adds the `Sentinel` league, installing, enabling, or disabling it requires restarting the LocalExile
servers.
