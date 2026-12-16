# GM Commands

The development and testing chat commands that used to be LocalExile's `Commands` module: teleport, items, monsters,
character progress, test hits, protocol probes and the campaign driver's `/state`. GGG's servers have none of them, so
LocalExile keeps only `/oos` and `/passives`, and `/reload` and `/lastpackets` are the Gateway's own. In game,
`/commands` (`/com <name>` for one) lists every command with its usage.

The mod uses the server and the Game module directly, as a module does, and lists `Game` in `depends`: it reloads
whenever the Game module does.

## Conventions

- **Held item** means the item on the cursor. **Inventory** means the 12 × 5 main inventory.
- Commands that change the held item replace it on the cursor and send the inventory change to the client.
- Monster, NPC and object ids are accepted as `0x`-prefixed hexadecimal (and, where the command says so, decimal).
- **Missing arguments:** a command missing an argument it needs answers with its usage instead of running anyway. From
  1.8.5 a bare `/goto` no longer sends the character into one of the atlas's nameless placeholder areas, which crashed
  the client, and a bare `/hideout_keys` no longer clears the hideout keys.
- **Unsupported types:** in 1.8.2, `/item` and `/gem` explain why a type cannot be created and leave the inventory
  unchanged. Energy Blade needs an original item, so these commands also reject standalone blades on LocalExile
  v0.7.3-beta and earlier.
- **Clean reload:** `/mod_reload gm-commands` and `/mod_disable gm-commands` restore the prior game state; disabling or
  reloading during a `/god` session turns the mode off.

## Command groups

| Group | Commands |
|---|---|
| Movement and areas | `/pos`, `/tp`, `/goto`, `/tour`, `/transition`, `/waypoints`, `/wp_place`, `/wp_state`, `/hideout_keys` |
| Items | `/item`, `/item_give`, `/item_tab`, `/gem`, `/gem_xp`, `/adorned`, `/unique_jewel`, `/radius_jewel`, `/impossible_escape`, `/timeless`, `/voices`, `/cluster_jewel`, `/corrupt`, `/item_mod`, `/item_max`, `/item_mods`, `/roll`, `/base_defence`, `/item_state`, `/rarity`, `/sockets` |
| Stash | `/stash`, `/stash_add`, `/stash_place`, `/guild_stash_place` |
| Character | `/set_level`, `/add_xp`, `/gold`, `/add_passive_points`, `/add_refund_points`, `/add_passive`, `/reset_passives`, `/ascendancy`, `/descendancy`, `/ascendancy_points`, `/reset_ascendancy`, `/atlas_points`, `/waypoints`, `/quest_flag`, `/league_flag`, `/trials`, `/quest_preset` |
| Stats | `/stat`, `/set_stat`, `/set_speed`, `/set_aoe`, `/god`, `/charges`, `/auras`, `/resistances`, `/crit`, `/block`, `/accuracy`, `/defences`, `/suppression`, `/heal`, `/blind` |
| Test hits | `/hit`, `/spellhit`, `/blockhit`, `/block_luck`, `/suppression_luck`, `/death_screen` |
| Monsters and NPCs | `/spawn_mob`, `/mobs`, `/despawn`, `/kill`, `/mob_mods`, `/mob_tp`, `/mob_move`, `/mob_walk`, `/entity`, `/anim`, `/ai`, `/statue`, `/npc`, `/npcs`, `/npc_place`, `/npc_face` |
| Objects and portals | `/stash`, `/stash_place`, `/guild_stash_place`, `/wp_place`, `/wp_state`, `/transition`, `/map_portal`, `/portal_rotation`, `/cosmetic`, `/ui` |
| Areas and atlas | `/goto`, `/tour`, `/atlas`, `/atlas_tree`, `/atlas_points`, `/waypoints`, `/hideout_keys` |
| Trials tuning | `/trials`, `/lab_layout`, `/trial_spike_hit`, `/trial_spike_step`, `/trial_spike_anim`, `/trial_roomba_damage`, `/trial_saw_damage`, `/trial_dart_poison`, `/trial_lava` |
| Campaign driver | `/state`, `/kill`, `/quest_preset` |
| Protocol probes | `/raw`, `/ui`, `/wp_state`, `/death_screen` |

`/stash`, `/wp_place`, `/wp_state`, `/transition` and several others are described under Objects and portals; the
table is an index, not a partition.

## Items

### Creating and finding items

- `/item <BaseItemTypes row, Id, name or unique> [count] [magic|rare] [max]` — put an item into the inventory.
  - A **unique** is found first by name; `/item Mageblood`, `/item Mageblood max`.
  - A **named unique map** is found next; `/item Carcass Map` (the map's unique name).
  - Otherwise the query is a **base type** by row, Id or display name; `/item Small Life Flask 2`,
    `/item Iron Ring rare`, `/item Vaal Regalia rare max`.
  - `[count]` creates up to 60 non-stackable items. Stackable types put up to `MaxStack × 60` onto existing stacks and
    free cells, then report how many did not fit.
  - `magic` and `rare` roll random affixes on the item at the character's level (clamped 1–100). `max` applies
    `/item_max`'s max-roll logic to whatever was created, including uniques.
  - `max` must be the **last** argument. `/item Iron Ring rare max` rolls a rare ring and maxes every roll. A named
    unique map currently ignores `count`, `magic|rare` and `max`.
  - Base types whose components the server cannot serialize, and transformed types such as Energy Blade, are rejected
    with the reason and the inventory is left unchanged.
- `/item_give <item as JSON>` — create an item (or a JSON array of items) in the format used by Waypoint's item crafter,
  including its explicit mods. Items are added in order until one fails or the inventory is full; the reply reports the
  first failure. Example: a single crafted rare item, or `[{"...":...},{"...":...}]`. See
  `Agents/docs/dev/item-crafter.md` in LocalExile for the schema.
- `/item_tab <stash tab name> <count>` — fill a personal stash tab.
  - The tab is found by exact name (case ignored), or by the only tab whose name starts with the given text.
  - Ordinary tabs add up to `<count>` of each available item type, at most 1000 (`ItemTabMax`) at a time; existing items
    are preserved and only missing slots are filled.
  - **Flask** tabs add one of each available flask/tincture base and unique; **Gem** tabs add one of every creatable
    gem variant (colours, actives, supports, Vaal and transfigured); **Unique** tabs add one of each available unique
    across the loaded unique pages.
  - Examples: `/item_tab Currency 1000`, `/item_tab Unique 1`, `/item_tab Gem 1`.

### Jewels and special item generators

- `/adorned [0-1000]` — The Adorned unique jewel, corrupted, into the inventory. Default 100%; the normal item range is
  0–100, values above 100 are allowed for testing. Example: `/adorned 150`.
- `/unique_jewel [<name> | list]` — a global unique jewel, max-rolled, into the inventory. No argument or `list` shows
  the catalogue names. Example: `/unique_jewel Might of the Meek`.
- `/radius_jewel [<name> | list]` — a radius unique jewel (including the six attribute-conversion jewels), max-rolled.
  No argument or `list` shows the catalogue. Example: `/radius_jewel Thread of Hope`.
- `/impossible_escape [<keystone> | list]` — Impossible Escape for the named keystone. No argument or `list` lists
  keystones. If the keystone is not allocated, the reply reminds you to allocate it first. Example:
  `/impossible_escape Chaos Inoculation`.
- `/timeless [<name> [seed] [conqueror] | list]` — a Legion timeless jewel.
  - No argument or `list` lists each jewel, its displayed seed range and conquerors.
  - `seed` is the **displayed** seed. Elegant Hubris uses displayed multiples of 20 (2000–160000); other jewels use
    their own displayed range.
  - `conqueror` is a conqueror name or its 1–3 index, optional when the jewel has conquerors. Example:
    `/timeless Glorious Vanity 3500` or `/timeless Elegant Hubris 120000 2`.
- `/voices [1|3|5|7]` — the unique Voices Large Cluster Jewel with that many empty passives. Defaults to 7. Only those
  four values exist; anything else is rejected. Example: `/voices 5`.
- `/cluster_jewel <small|medium|large> [passives] [sockets] [theme] [mod ...]` — a non-unique cluster jewel through the
  server's own maker.
  - Defaults are 3/4/8 passives and 0/1/2 sockets for small/medium/large. The numeric arguments are optional, but must
    come before theme/mod words if given.
  - `theme` is the small-passive theme with underscores (e.g. `fire_damage`, `flask_duration`), its tag with or
    without `affliction_`, or `none` for a jewel without a theme. Without one, the jewel gets a random theme offered
    by its size.
  - Each `mod` is a Mods Id (e.g. a notable's). Example:
    `/cluster_jewel large 8 2 fire_damage AfflictionNotablePrismaticHeart__`.
  - A wrong theme or mod lists the available themes/why it failed.
- `/corrupt` — mark the held item corrupted (for example to make a corrupted magic jewel).

### Held-item editing

All of these target the item on the cursor; hold an item first.

- `/item_mods` — show the held item's name, base type, item level, rarity, identified state and every implicit/
  explicit/enchant/scourge/hidden mod with its values.
- `/item_mod [implicit|explicit|enchant|scourge|hidden] <Mods row, Id or part of it> [values…]` — add a mod to the held
  item. Section defaults to the mod's default section. Missing values are rolled. Section aliases: `imp`, `exp`, `ench`,
  `s10`, `s11`.
- `/item_mod set [section] <mod> [values…]` — replace an existing mod of the same kind/hash on the held item with the
  given values (or rolled missing values). It does not add a mod that is not already there.
- `/item_mod remove [section] <mod>` — remove that mod from the held item.
- `/item_mod clear [section]` — remove all mods, or only the named section. Examples:
  `/item_mod explicit LifeRegeneration1 100`, `/item_mod set explicit LifeRegeneration1 200`,
  `/item_mod remove explicit LifeRegeneration1`, `/item_mod clear implicit`.
- `/roll <magic|rare> [item level]` — reroll the held item's affixes and name. If an item level is given, set it first
  (useful for rolling best tiers on a low-level character). Example: `/roll rare 86`.
- `/item_max` — make the held item as well rolled as it can be. Every implicit and explicit value moves to the top of
  its range; a unique uses its own range where it has one. On a magic or rare item each affix becomes its best tier for
  the item's level, while the set of affixes stays. Armour gets the top base defence roll. Values that **pick**
  something rather than roll a magnitude (Timeless Jewel seed/conqueror, Forbidden Flame/Flesh notable, Forbidden Shako
  support, Thread of Hope ring, veiled mod seed) stay unchanged, as do enchantments and hidden mods. Stats where less is
  better (damage taken, costs, requirements, curses/ailments on self) take the bottom of their range. Examples:
  hold a rare, `/roll rare 86`, then `/item_max`; or `/item Mageblood max`.
- `/item_state [state …]` — show or toggle item states on the held item. States: `corrupted`, `mirrored`, `split`,
  `synthesised`, `shaper`, `elder`, `crusader`, `redeemer`, `hunter`, `warlord`, and `clear`. Multiple states can be
  given in one command. Without arguments it shows the current state.
- `/rarity <normal|magic|rare|unique> [unid]` — set the held item's rarity; any extra argument beginning with `unid`
  marks it unidentified. Example: `/rarity rare unid`.
- `/base_defence [0 to 31]` — show or set the held armour's shared defence base roll. Rejects non-armour items.
- `/sockets [colours]` — show or set sockets on the held item. Letters are `R`, `G`, `B`, `W`; spaces separate link
  groups, so linked sockets are written within one word. Examples: `/sockets RRGBBB` (one 6-link), `/sockets RRG B`
  (a 3-link and a single), `/sockets` (show). `Game_SOCKET_CAPACITY=1..6` lets any socketable base take that many
  sockets, e.g. a 6-link wand.
- `/gem <name> [level] [quality]` — create a gem in the inventory. The name may include the variant (e.g.
  `Ice Nova of Frostbolts`, `Vaal Fireball`). Trailing numbers are level then quality, both optional (defaults level 1,
  quality 0). Level is limited to the gem's maximum, quality to 0–20. Examples: `/gem Fireball 20 20`,
  `/gem Ice Nova of Frostbolts`, `/gem Vaal Fireball 5`.
- `/gem_xp <amount|near>` — set the experience of every gem in the main inventory and in item sockets. `near` sets each
  gem one experience below its next-level threshold (or leaves it if already at its level cap). Example:
  `/gem_xp near`, `/gem_xp 1000000`.

### Stash

- `/stash_add <type> [count]` — add 1–10 stash tabs of a type. Default visible limit is 40 tabs per stash
  (`Game_STASH_TAB_CAP` overrides it).
  - Personal types: `normal`, `premium`, `quad`, `currency`, `essence`, `fragment`, `divination`, `delve`, `blight`,
    `ultimatum`, `delirium`, `flask`, `gem`. Re-enter the area or relog to see them.
  - `merchant` adds public tabs to the merchant shop (uses the trade stash; not in Solo Self-Found). Reopen the shop.
  - `map`, `unique`, `breach` restore one missing root tab at a time. Map pages appear immediately; restart LocalExile
    after adding a new Unique or Breach tab so its hidden pages can load. Breach requires a usable Breach tab from a
    previous run (releases through v0.7.3-beta have no usable Breach tab).
  - Aliases: `trade`, `frag`, `fragments`, `div`, `divcard`, `cards`, `essences`, `flasks`, `gems`, `maps`, `uniques`.
  - Examples: `/stash_add currency 2`, `/stash_add divination 1`, `/stash_add unique`.
- `/stash` — open the stash panel where the character stands (S→C `0x7b` kind 1 on the area's stash object).
  `Game_STASH_PROBE=0` turns this off.
- `/stash_place <x> <y> <degrees>` — move and turn the area's stash until you leave the area; it opens from its new
  cell.
- `/guild_stash_place <x> <y> <degrees>` — same for the guild stash.

## Character and progression

- `/set_level <1 to 100>` — set the character's level; experience and stats are saved and sent immediately. On a
  hardcore character whose death is being recorded, progress changes are blocked by the server.
- `/add_xp <amount>` — gain experience as from a kill: levels up and saves.
- `/gold <amount>` — add gold to the account's personal stash; a negative amount takes gold. Saved. Example:
  `/gold 100000`, `/gold -500`.
- `/add_passive_points <n>` — add `n` extra passive skill points, saved. `/add_refund_points <n>` — add `n` refund
  points, saved.
- `/add_passive <PassiveSkillGraphId> [...]` — allocate a connected set of ordinary passive nodes. Examples:
  `/add_passive 12345 12346`; `/reset_passives` refunds every allocated passive.
- `/ascendancy [normal|phrecia] [name]` — list the available main ascendancies, or choose one by name (optionally with
  its family). Choosing reloads the area to show the tree. Example: `/ascendancy`, `/ascendancy normal Necromancer`,
  `/ascendancy phrecia ...`.
- `/ascendancy_points <normal|cruel|merciless|eternal|all>` — grant each Labyrinth tier's two ascendancy points once.
  `all` grants every tier still unclaimed.
- `/reset_ascendancy` — refund all allocated ascendancy nodes; five refund points per node/effect, choice shells are free.
- `/descendancy [name|none|open [row|name]|refund <node|all>]` — inspect or change the second ascendancy layer
  (Affliction Wildwood specialisations and the 3.29 Bloodline classes). No argument lists the rows; `name` selects a
  row and reloads the area; `none` clears it; `open [row|name]` opens the client's Descendancy selector;
  `refund <node|all>` refunds allocated descendancy nodes. Examples: `/descendancy`, `/descendancy 6`,
  `/descendancy open Warden`, `/descendancy refund all`.
- `/waypoints [all | reset]` — list activated waypoints. `all` activates every waypoint and marks every pinned area
  visited (so all pins and lines show); `reset` keeps only the towns' waypoints and clears visited areas except the
  current one. Waypoints are saved.
- `/quest_flag [<QuestFlags Id> [off]]` — list quest flags, or set/clear one by its QuestFlags Id. Example:
  `/quest_flag a1q1-KilledHillock`, `/quest_flag a1q1-KilledHillock off`.
- `/league_flag [<id> [off]]` — list league quest flags (sent as a chat line) or set/clear one by the client's numeric
  id, saved for the league. Example: `/league_flag 350`, `/league_flag 350 off`.
- `/trials [on|off] [1|2|3|4]` — set/clear the Trials of Ascendancy quest flags and league quest flags for one
  Labyrinth tier (1 Normal's six, 2 Cruel's three, 3 Merciless's three, 4 Eternal's six) or all tiers, then open the
  Trial Plaque window with the trials done. Turning off Normal/all also closes the Sarn statue access flags.
  Without `on`/`off` it only reports counts and opens the plaque.
- `/quest_preset <CharacterStartQuestState Id>` — add that preset's quest flags and the earlier acts' flags, unlock the
  corresponding campaign waypoints, and place any quest items the preset's character would hold into the main inventory.
  Example: `/quest_preset Act1Complete`, `/quest_preset Act3Complete`.
- `/hideout_keys <a> <b>` — send the Player component's two Hideouts.dat keys. Each key is a hideout area id or a
  `HASH16` hex value. Both keys are required; a bad key is rejected rather than sent as zero.
- `/atlas [layout]` — show or choose the fallback atlas layout generic maps open. The layout can be matched by name or
  id; the choice is saved per character. Example: `/atlas`, `/atlas T11`.
- `/atlas_tree` — open the Atlas passive tree (S→C `0x7b` kind `0x11`).
- `/atlas_points [<n>]` — show the Atlas passive point budget and preset allocations, or set the budget (0–65535),
  saved. Example: `/atlas_points 100`.

## Stats, defence and healing

- `/stat <stat name or client key>` — print the current character stat value.
- `/set_stat <stat name or client key> <value|off>` — add a stat value as an area-scoped buff on the character; `off`
  removes it. It stacks with other sources and disappears on the next area. Example: `/set_stat life 1000`,
  `/set_stat life off`.
- `/set_speed <percent> | off` — set movement speed as a percentage of normal (100 = normal), implemented as
  `movement_velocity_+%` while in this area. Accepts 10–1000. Example: `/set_speed 150`.
- `/set_aoe <percent> | off` — add increased area of effect (`base_skill_area_of_effect_+%`) while in this area.
- `/god [on | stats | immune | off]` — toggle or set God mode.
  - No argument toggles; `on`/`immune` enable damage immunity plus boosts; `stats` enables the boosts alone while still
    taking damage; `off` restores the prior state.
  - Boosts: 1000% increased attack and cast speed, 100% life and 10,000 mana regenerated per second, 200% increased
    area of effect, +10,000 life, +1000 attributes.
  - The mode follows the character across area changes and relogs while the mod stays loaded. Disabling/reloading the
    mod ends it. On LocalExile through v0.7.3-beta some effects can still cause damage (executes, map hit modifiers,
    Essence Drain); builds containing LocalExile#2113 guard those paths. When upgrading from 1.8.3 or earlier, restart
    Gateway once to clear god modes stored by name by older mods.
- `/heal` — refill life, mana and Energy Shield. From 0 life it also revives via the client's revive path.
- `/resistances` — print uncapped and capped fire/cold/lightning/chaos resistance, the Kitava penalty and max
  resistance.
- `/accuracy [monster level]` — print accuracy rating, hit chance against a normal and an evasive monster of that level
  (default: your level), plus relevant accuracy masteries.
- `/defences [monster level]` — print armour physical reduction against a level-appropriate monster hit, evasion and
  chance to evade (default: your level).
- `/crit` — print attack crit chance/multiplier and spell crit reference values.
- `/block` — print attack and spell block chance, cap, uncapped and effective values, and lucky/unlucky states.
- `/suppression` — print Spell Suppression chance, effective chance and damage reduction.
- `/auras [off <name|effectId|all>]` — list active auras, mana/life reservations, unreserved pools and efficiency/effect
  values; `off` disables one aura, stance or all of them by name, effect id or `all`. Example: `/auras off Determination`,
  `/auras off all`.
- `/charges [endurance|frenzy|power <count>] | /charges add <type> [count] | /charges clear` — show current charges,
  maximum, minimum, duration and remaining time; or set/gain/clear charges. `add` refreshes as a skill would and can
  reach the maximum chance; setting does not roll refreshes. Example: `/charges`, `/charges frenzy 5`,
  `/charges add power 3`, `/charges clear`.
- `/blind [seconds]` — inflict incoming Blind through the normal immunity path for `seconds` (default 4, range
  (0, 60]). Reports whether it was accepted or refused because the character is immune/unavailable.

## Test hits

- `/hit <fire|cold|lightning|chaos|physical> <damage> [ranged] [freeze]` — send a synthetic enemy contact hit through
  resistances or armour. `ranged` marks it as a ranged hit; `freeze` also inflicts a Freeze. Reports before/after
  damage, mitigation and remaining life; a lethal hit triggers the normal death screen. Example:
  `/hit physical 1000 ranged`, `/hit cold 500 freeze`.
- `/spellhit <fire|cold|lightning|chaos|physical> <damage>` — synthetic spell hit through resistance and Spell
  Suppression; reports whether suppression rolled and the remaining life. Example: `/spellhit fire 2000`.
- `/blockhit <attack|spell> <fire|cold|lightning|chaos|physical> <damage>` — hit through block and resistance (no
  suppression). Reports whether it was blocked, block chance and remaining life. Example: `/blockhit attack physical 500`.
- `/block_luck <attack|spell|both|off>` — force lucky block for the given hit types or turn it off.
- `/suppression_luck <lucky|unlucky|off>` — force lucky/unlucky Spell Suppression rolls or return to normal.
- `/death_screen [hex flags]` — show the death screen with the given hex flags; without arguments uses the current
  league's flags; `2` hides it. Example: `/death_screen 2`.

## Movement, areas and teleports

- `/pos` — print your current cell and area id.
- `/tp <x> <y> | <+dx> <+dy> | <id> | <name> [n] | list [filter]` — teleport within the current area.
  - Coordinates are absolute cells; a coordinate starting with `+` or `-` is relative to the player on that axis. If
    the target cell is not walkable, it lands on the nearest walkable cell.
  - A single number/hex `id` matches a monster, NPC, transition or other listed target by id.
  - `<name> [n]` matches exact names first, then substrings, case-insensitively; `n` picks the n-th match (1-based).
    Named targets land next to the target so objects can be used from there.
  - Targets include monsters, NPCs (by name and type id), visible area transitions, the waypoint, the arrival point,
    interactive quest/stash objects by type, ground items by item name, and objects from the area's walk-map capture
    (`data/walkability/<area>_seed<seed>.objects.json`, e.g. `RhoaChest`).
  - `/tp list [filter]` lists every target with its index among duplicates, id (if any) and cell.
  - Teleporting while dead is refused. Example: `/tp 100 200`, `/tp +5 -3`, `/tp RhoaChest 2`,
    `/tp list Rhoa`.
- `/goto <area id or name> [seed]` — change area as if through an area transition. A trailing nonzero number creates a
  new instance with that seed (towns keep seed 1). Bare `/goto` is rejected. Example: `/goto 1_1_3`,
  `/goto 1_1_5 1384217569`.
- `/tour [<list file> | stop | status]` — capture-tour driver used with `live.ps1 -Walkmaps`. A list file has one
  `<area id> <seed>` per line; `/tour <file>` visits each in a new instance and records it (asynchronously), `/tour
  stop` stops, `/tour status` reports. `levelgen tourlist` writes a list file. The recorder must be enabled or the
  command explains that `live.ps1 -Walkmaps` is required.
- `/transition [pos <here | x y | +dx +dy> | rot <degrees> | z <z | none> | model <path | none> | index <n>]` — inspect
  or change the first area transition in the area; the transition is removed and re-created when changed. No argument
  shows its position, rotation, height, model, index and your position. `pos here` moves it to the player; `model`
  accepts a path or `none`; `z none` restores terrain height. Examples: `/transition pos here`,
  `/transition pos +5 0`, `/transition rot 90`.
- `/wp_place [x y degrees]` — show or move/turn the area's waypoint. Without arguments shows its cell and rotation.
- `/wp_state active <n> | bits all|none|area|<bit> | model <.ao>` — probe the area's waypoint:
  - `active <n>` recreates the waypoint with StateMachine `active = n`; `model <.ao>` recreates it with another model.
  - `bits all|none|area|<bit>` sends S→C `0x4c` with that set of waypoint bits, to find what activates the waypoint.
  - Example: `/wp_state active 1`, `/wp_state bits area`, `/wp_state bits all`.
- `/map_portal [type 1-4] [created 0|1] [open after ms, -1 never] [model 0-2]` — create one MultiplexPortal next to
  you, listed in the map device's `0x8f` response. Defaults: map-device type, created 1, never auto-opens. A fourth
  argument sets the persistent portal visual model style. Example: `/map_portal 1 1 1000 2`.
- `/portal_rotation <degrees>` — set the rotation of map portals around the vertical axis and rebuild standing portals.
- `/cosmetic [portal [name, number or part of a name] | list [filter] | off]` — manage the portal cosmetic variation.
  - `/cosmetic list [filter]` lists matching portal effects; `/cosmetic` without an argument shows the first page.
  - `/cosmetic portal <number|name|fragment>` applies the uniquely matching effect to open portals or the next portal;
    if several match, it lists them instead of guessing.
  - `/cosmetic off` clears the cosmetic and restores base portal visuals.
  - The choice is saved per character and survives relog. Examples: `/cosmetic list fire`, `/cosmetic portal 12`,
    `/cosmetic portal celestial`.
- `/ui <kind hex> [a] [b] [c] [d]` — send S→C `0x7b` (open UI) with the given kind byte and up to four u32 arguments
  (decimal, or `0x` hex). Example: `/ui 0x11`.
- `/raw <hex>` — send one arbitrary S→C message from hex bytes, including the two-byte message id. Example:
  `/raw 001700`.

## Monsters and NPCs

### Spawning and controlling monsters

- `/spawn_mob <MonsterVarieties row, Id or name>[@level] [friendly] [normal|magic|rare|unique] [name]` — spawn a monster
  next to the player.
  - `@level` (1–100) sets its level; a bare trailing level number (1–100) is also accepted when no rarity keyword is
    present.
  - `friendly` puts it on the player's team (can appear anywhere in the arguments).
  - A rarity keyword may be followed by a custom name (remaining words). Only the four rarity names are recognized.
  - Unsupported monster components are rejected with the list of missing components.
  - Examples: `/spawn_mob Rhoa`, `/spawn_mob Hillock@80 unique Hillock`, `/spawn_mob Zombie friendly rare Bob`.
- `/statue <MonsterVarieties row, Id or name> [variation]` — place a stone statue of that monster at the player's
  position. Default variation 5; 6 is the dead pose, 7 another stance. In a hideout, the statue is saved with the
  character so it persists. Example: `/statue Kitava 5`.
- `/mobs` — list spawned monsters with id, label, position and state (`buried`, `lurking`, `chasing` when relevant).
- `/despawn [all | <id>]` — remove one monster by id (hex or decimal), all monsters, or with no argument the last
  spawned monster.
- `/mob_tp [id]` — teleport a monster next to you (default: last spawned; id is `0x` hex).
- `/mob_move [id] [speed]` — send a `0x1ba` walk move toward the player; default last spawned monster, speed 20.
- `/mob_walk [id] [skill hex]` — send a `0x1ab` action toward the player using the given skill id (default player Move
  `0x2909`). Mostly a client action echo.
- `/anim <index> [speed]` — play a `0x1b2` animation on the nearest living monster. The client ignores out-of-range
  animation indexes. Example: `/anim 2 1.5`.
- `/mob_mods [id] [mod …|pool]` — show a monster's rarity, name and affixes; with mod names, recreate it (same variety,
  level, rarity and position) with those monster mods. Mods match by Id, `MonsterMod<Id>` or display name with
  underscores as spaces. `pool` lists the roll pool for that monster's variety and level. Only magic/rare monsters take
  affixes. Examples: `/mob_mods`, `/mob_mods Quick of_Flames`, `/mob_mods pool`.
- `/entity [id] <skills | skill <name or 0x skill id> | kill | life <pct> | anim <index> [speed] | list>` — run one
  action on any monster. The id is `0x` hex and may lead or trail the verb; without one the nearest living monster is
  used and named in the reply.
  - `skills` lists the monster's actor skills by GrantedEffects Id/name; `skill <name>` triggers one of its own skills;
    `skill 0x1a2b` sends the raw `0x1ab` clip only (server owes no hit).
  - `kill` runs the same normal death path as `/kill` (experience, drops, quest progress, boss stages skipped).
  - `life <1-100>` sets its life percentage; `anim <index> [speed]` plays an animation; `list` shows nearby living
    monsters with ids, labels, cells and life percentage.
  - Examples: `/entity skills`, `/entity 0x1234 life 50`, `/entity skill RhoaCharge`, `/entity anim 2 0x1234`.
- `/kill <id> | <name> [n] | boss | near [radius] | all` — kill monsters here through the normal death path
  (experience, drops, quest flags/items; a boss's scripted death stages are skipped). Targets living hostile monsters;
  `near` defaults to radius 40 cells; `boss` matches unique monsters, boss-health-bar monsters or staged bosses;
  `name [n]` matches label, variety Id or name. Examples: `/kill boss`, `/kill near 20`, `/kill Rhoa 2`,
  `/kill all`.
- `/ai [on|off]` — show or switch monster AI on/off. When off monsters do not chase; emerge monsters still rise.
- `/statue` already described above.

### NPCs

- `/npc <NPCs row, Id or name> [rotation°]` — spawn an NPC next to the player, optionally facing a rotation in
  degrees. Only NPCs the server can serialize are accepted; unsupported ones list why (missing NPC component, unwritable
  component, missing state machine data).
- `/npcs` — list spawned NPCs here with object id, name and cell.
- `/npc_place <name> <x> <y> <degrees>` — move and turn a spawned NPC to the given cell and rotation.
- `/npc_face <name> <degrees>` — turn a spawned NPC to the given facing. Names match case-insensitively by substring.

## Objects, portals and UI

The object-moving commands require the object to exist in the current area:

- `/stash_place`, `/guild_stash_place`, `/wp_place`, `/wp_state`, `/transition`, `/map_portal`, `/portal_rotation`,
  `/cosmetic`, `/ui`, `/raw` are documented in their respective sections above.

Additional notes:

- `/stash` is documented under Stash.
- `/wp_state` can recreate the waypoint with a chosen `active` value or model, or probe the `0x4c` waypoint bitset.
- `/transition` modifies only the first area transition (`AreaTransitions[0]`).

## Trials of Ascendancy tuning

The trial commands all show the current value with no arguments and set it when valid arguments are given. Their
settings apply to the next relevant trial event/cycle.

- `/trials [on|off] [1|2|3|4]` — set/clear trial completion flags and open the Trial Plaque (see Character above).
- `/lab_layout [1|2|3|4] [yyyy-mm-dd]` — print a Labyrinth tier's layout for today or the given day: each room's area,
  section, connections and secrets. Use the listed area with `/goto` to play today's room with its node. Defaults to
  tier 1 and today.
- `/trial_spike_hit [<from ms> <to ms>]` — time window after firing during which spike traps hit (default shows
  current; range `0 <= from < to <= 3000` ms). Example: `/trial_spike_hit 1000 1250`.
- `/trial_spike_step [<ms>]` — time between two spike traps in a ring's wave, 50–3000 ms. Example:
  `/trial_spike_step 250`.
- `/trial_spike_anim [<ms>]` — Emerge animation (`0x1d1`) stretch duration, 100–6000 ms. Example:
  `/trial_spike_anim 2000`.
- `/trial_roomba_damage [<life %> <energy shield %> [<radius>]]` — roomba damage per second as percentages of max
  life/ES (0–1000) and detection radius (0–50, >0). Example: `/trial_roomba_damage 40 25 10`.
- `/trial_saw_damage [<life %> <energy shield %> [<radius>]]` — sawblade damage per second and radius. Example:
  `/trial_saw_damage 40 50 5`.
- `/trial_dart_poison [<percent>]` — poison per stack as a percentage of the dart hit's life share (0–100), applied
  from the next hit. Example: `/trial_dart_poison 10`.
- `/trial_lava [<life %> <energy shield %> [<peak s> [<cold s>]]]` — hot-plate damage per second before fire resistance,
  peak burn time (>0–60 s) and cold rest time (0–60 s), applied from the next cycle. Example:
  `/trial_lava 40 50 5 6`.

## Campaign driver and state

These commands support LocalExile's campaign automation (`scripts/dev/campaign/`).

- `/state [brief | all]` — send one `STATE {json}` reply (long replies split into `STATE+` lines) describing the area,
  character, life, position, quest flags, waypoints, resistances, passives, stash, talk/reward state, and the area's
  monsters, NPCs, interactable objects, ground items, exits and inventory/equipped items. `brief` omits the area's
  objects/monsters/etc.; `all` lists every monster instead of nearby living monsters plus bosses (default radius 120
  cells, at most 60 monsters). The schema is in LocalExile's `Agents/docs/dev/campaign-automation.md`.
- `/kill` — documented under Monsters; the campaign driver uses `/kill boss` or `/kill <name>`.
- `/quest_preset <CharacterStartQuestState Id>` — documented under Character.

## Compatibility and environment

- `Game_SOCKET_CAPACITY=1..6` — lets any socketable base take that many sockets (e.g. a 6-link wand).
- `Game_STASH_TAB_CAP` — overrides the default 40 visible-tab stash limit.
- `Game_STASH_PROBE=0` — disables the `/stash` probe command.
- `/god` unload/restart notes are in the God mode section.
- LocalExile's own dev scripts (the campaign driver, the level generator's tour loop, `client_control.py`) and
  Waypoint's item crafter send these commands: install this mod for them.

Works with: 1.8.8 supports LocalExile v0.6.1-beta, v0.7.0-beta, v0.7.1-beta, v0.7.2-beta, v0.7.3-beta and v0.8.0-beta.
1.7.2 works with LocalExile v0.6.1-beta, v0.7.0-beta and v0.7.1-beta (a maximum roll keeps a Forbidden Flame's or
Flesh's notable). 1.7.0 requires LocalExile v0.6.1-beta (`MonsterActions` for `/entity`, LocalExile/LocalExile#1354).
1.6.1 requires LocalExile v0.6.1-beta (`AscendancyFamilies`, LocalExile/LocalExile#1578).
1.6.0 requires LocalExile v0.6.1-beta (`Player`, `GameArea`, `AreaStatBuffs`, LocalExile/LocalExile#1040).
1.5.0, 1.4.1 and 1.4.0 need LocalExile v0.5.2-beta (from 1.4.1 `/god` and `/set_aoe` relight a burning Righteous Fire
through its `RelightRighteousFire`, LocalExile/LocalExile#1070; `/cluster_jewel` uses its `ClusterJewels`,
LocalExile/LocalExile#948). 1.3.0 needs LocalExile v0.5.1-beta (`/stash_add` uses LocalExile/LocalExile#891, and the
server's monster calls changed). 1.1.3 works with v0.4.3-beta and v0.5.0-beta, not v0.5.1-beta: there its `/spawn_mob`
fails and ends the connection. 1.1.2 works with v0.4.3-beta, the first with the client-table API it reads
(LocalExile/LocalExile#862). Mods reach what modules reach from v0.4.0-beta (LocalExile/LocalExile#815); not
v0.3.0-beta or earlier.
