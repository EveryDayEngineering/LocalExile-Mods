# Sentinel

Brings back the **Sentinel** league as it stood after the 3.18.0e hotfix, as its own league, `Sentinel`, with the
Sentinels below. Its characters go to Standard when it ends. The client still has the league's items, models, HUD and
tables, so the mod is server-only and needs no client patch. The modifier weights and levels and the base drop levels
match the 3.18.0 client's own tables.

## Features

- **Sentinel League**: adds the `Sentinel` league next to the standard leagues, with the Standard league's rules plus
  the Sentinels. Standard and the other leagues are not affected.
- **Drops**: monsters drop Stalker, Pandemonium and Apex Sentinels in maps, the campaign's combat areas and Vaal side
  areas, but not in unique maps (3.18.0e). Bases follow the 3.18.0 drop levels, weighted toward the monster's level, as
  other item bases are. Magic and rare Sentinels drop unidentified, with 3.18.0 modifier weights and levels: magic
  ones have one or two modifiers, rare ones four to six. Normal Sentinels drop identified, with only their base's
  implicit modifiers. Item quantity applies.
- **Sentinel slots**: the three Sentinel slots of the inventory take only Sentinels, each type in its own slot.
- **Deploying**: the Sentinel HUD deploys each equipped Sentinel once per area. A deployed Sentinel spends a charge,
  follows you and empowers enemies within its beam range. It stops when it reaches its enemy limit, when its duration
  ends, or when you dismiss it.
  - Stalker: one enemy at a time.
  - Pandemonium: every enemy in reach at once, then it is spent.
  - Apex: only rare and unique enemies, one more of them than at launch (3.18.0e).
  - The Sentinel's modifiers add duration, enemy limit, Empowerment, item quantity and rarity, and reward chances.
  - Sentinels cannot empower bosses that leave without dropping items: Piety in The Crematorium (3.18.0b), and
    Malachai, The Nightmare, and Catarina, Master of Undeath, in their first phase (3.18.0e).
- **Empowerment**: an empowered enemy recovers to full life and glows in its Sentinel's color. It gives more item
  quantity, rarity and experience, deals more damage and is tougher.
- **Rewards**: each reward modifier is a chance for an empowered enemy to drop one extra item of that kind: currency,
  a unique, a gem, a map, a divination card, a scarab, an armour piece or another Sentinel. Reward kinds this server
  has no generator for yet (essences, fossils, league currencies and others) drop currency.

## Settings

Configured via `settings.json`:

- `dropRate` (default `1`, range `0–20`): multiplier on how often Sentinels drop. Zero turns drops off.
- `unlockAllSlots` (default on): gives every character the Sentinel Controller and powers all three slots.
- `empowermentScale` (default `1`, range `0–5`): multiplier on what Empowerment does to an enemy.
- `rewardChanceScale` (default `1`, range `0–10`): multiplier on the reward modifiers' chances.

## Mod estimates

GGG never published these values. Every number below is ours and may change.

- **Drop rate**: about one Sentinel per 600 normal monsters before item quantity. Magic monsters drop one 3 times as
  often, rare monsters 12 times and unique monsters 25 times. Item quantity counts up to 20 times. A dropped Sentinel
  is normal at 55%, magic at 33% and rare at 12%.
- **Empowerment**: per point, the enemy gets 1% monster toughness, 0.5% damage, 1% item rarity, 0.5% item quantity and
  1% experience.

## Not built yet

- The Sentinel Controller's power tree. The slots are all powered instead.
- Power Cores and Sentinel assembly.
- Unique Sentinels.
- Reward icons over empowered enemies, and the beam's visual.
- The 14 Sentinel modifiers that the current client no longer has.
- The extra rewards Apex Sentinels add to rare and unique enemies by their level (3.18.0e): GGG never published how
  much.

## Other leagues

The mod runs only in leagues that list it. To add Sentinels to another league, add the mod in
`data/league-modules.json` and restart the servers, for example:

```json
{ "Standard": { "add": ["sentinel"] } }
```

## Compatibility

Requires a LocalExile build whose item serializer sends the SentinelDrone item component
([LocalExile#2347](https://github.com/LocalExile/LocalExile/pull/2347)). Without it the client cannot be sent Sentinel
items.

Because this mod adds the `Sentinel` league, installing, enabling, or disabling it requires restarting the LocalExile
servers.
