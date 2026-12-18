# Endless Strand

A custom league for LocalExile: no campaign, one map (the Strand) from level 1 to 100. Every boss takes you one Depth
deeper; deeper Strands hit harder and drop more. Picks (a boon for you, a curse for the monsters) stack until you die,
every 5th pick is a Pact that brings a league mechanic (Breach, Ritual, Delirium...) into every Strand, the Strand Forge
trades currency for one-Strand boosts, Endless runs chain zone after zone for a bank you lose on death, and Prestige
starts you over at level 1 for a tree of permanent bonuses.

Since 0.2: divination cards drop in every Strand and the Forge can Focus one map's card pool; Greed cards (more loot for
two curses); Prestige and Forge windows; a favorite map after your first Prestige; an Endless window with one free claim
of each unlocked Endless unique; a cleared card (Next Strand / Hideout) with an exit portal fallback without LECE; Escape closes the windows.

Since 0.3: the Forge's Crafting tab steers the Strand's non-unique gear drops (see Crafting below).

It brings its own league, **Endless Strand** (own characters and stash). Make a new character there.

## Needs
- LocalExile **0.9.1-beta** with the `InstancePacks` hook and the league rules `GemVendorsFollowLevel`, `QuestRewardsAtAnyNpc`,
  `AscendancyChoiceInHideout` (LocalExile pull request #2181), and the Smuggler's Cache fix (#2182).
- LocalExile-ClientExtender (LECE) **1.6.0 or newer** for the windows (HUD, picks, Forge, Prestige, Endless, help).
  Waypoint builds the client part with the mod. Without it the league still runs but you won't see them.

## Install
1. Install Endless Strand from Waypoint's Browse panel.
2. Restart all servers after installing, enabling or disabling the mod. The servers read league definitions at startup.
3. Create a character in the Endless Strand league. A help window opens once per client plugin load; it stays on the `?` square.

## Commands
`/strand` (status), `/strand next`, `/strand reroll`, `/strand endless`, `/strand endless stop`, `/forge`, `/pact`,
`/rogue`, `/strand lang en|zh|ru`, `/forgecraft` (developer: `force`, `max`, `reset`). Developer commands are disabled. Developer builds also require a loopback connection for these commands.

## Language
The `language` setting (Waypoint) picks English, Simplified Chinese or Russian for the client plugin's windows, HUD and
messages; `/strand lang en|zh|ru` switches it until the next reload. Chinese uses the game's own DFPYuan GB font,
Russian its FrizQuadrata (Fontin has neither). Game names the mod shows (currency, divination cards, maps, uniques,
bosses) use the client's own Russian and Traditional Chinese wording (Chinese converted to Simplified). Item tooltips,
character names and chat replies without the client plugin stay in English.

## Focus and rewards
A Focus costs 40 Fuel and adds 50% increased card chance for five normal Strands. Rerolling the three offers costs
5 Fuel. A death costs one remaining Strand. Repeat spends 40 more Fuel from your stash when the next cycle starts.
Endless zones use their own card pools and leave Focus unchanged. Retirement clears Focus and keeps claimed rewards.
Each unlocked unique can be claimed once per character. If your inventory is full, check your Endless Rewards tabs.

## Crafting
The Forge's Crafting tab shapes the non-unique gear that drops in normal Strands and Endless zones (not pinnacles): the
same drops, never more of them. Ranks are bought once with currency from your stash and are kept through Prestige and
retirement. Picking a target costs Chaos Orbs (5 for the slot, 3 for a tag or an influence); clearing one is free.

| Node | Per rank | Max |
|---|---|---|
| Equip Slot Focus | 2% chance a gear drop becomes your picked slot (same item level and rarity) | 10% |
| Tag Focus | 10% chance a magic or rare drop has a mod of your tags (life, defences, spell, attack, critical, ...); ranks 1, 3 and 5 open tag slots | 60% |
| Affix Tiers | 6% chance a drop's mods come from the top half of their tiers | 30% |
| Affix Count | 5% chance a rare rolls one more mod (up to six) | 25% |
| Influenced Bases | 0.5% chance gear from item level 68 drops with your picked influence (or a random one); an influenced rare always has an influence mod | 2.5% |

Mods are rolled by LocalExile's own item rules. The node icons draw the item art and influence symbols from your
game client.

## Saves
Progress lives in `data/mods/endlessstrand/endlessstrand*.txt`. Records are keyed by character name and ID.
Older name-only records are kept but no longer applied automatically, so a reused name cannot inherit someone else’s progress.
Renaming a character starts a new progress record. Back up and restore the mod folder under `data/mods/` together
with the character database. The database references the committed Focus and reward files for each character.

Remove passive jewels before retiring. Prestige moves equipped gear to a Prestige tab. The Forge spends from private
personal stash tabs in your hideout. Empty Prestige, Endless Haul and Endless Rewards tabs remain yours to manage.

## Bugs and feedback
Post in the Endless Strand forum thread with `logs/live-gateway.log`, your Depth, level and what you were doing.
