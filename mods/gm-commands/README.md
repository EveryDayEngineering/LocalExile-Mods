# GM Commands

The development and testing chat commands that used to be LocalExile's `Commands` module: teleport, items, monsters,
character progress, test hits, protocol probes and the campaign driver's `/state`. GGG's servers have none of them, so
LocalExile keeps only `/oos` and `/passives`, and `/reload` and `/lastpackets` are the Gateway's own. In game,
`/commands` (`/com <name>` for one) lists every command with its usage.

The mod uses the server and the Game module directly, as a module does, and lists `Game` in `depends`: it reloads
whenever the Game module does.

| Group | Commands |
|---|---|
| Movement | `/tp`, `/goto`, `/tour` (with `live.ps1 -Walkmaps`), `/pos` |
| Monsters and NPCs | `/spawn_mob`, `/mobs`, `/despawn`, `/kill`, `/mob_mods`, `/mob_tp`, `/mob_move`, `/mob_walk`, `/entity`, `/anim`, `/ai`, `/statue`, `/npc`, `/npcs`, `/npc_place`, `/npc_face` |
| Items | `/item`, `/item_give` (Waypoint's item crafter), `/item_tab`, `/gem`, `/gem_xp`, `/adorned`, `/unique_jewel`, `/radius_jewel`, `/impossible_escape`, `/timeless`, `/voices`, `/cluster_jewel`, `/corrupt`, `/item_mod`, `/item_max`, `/item_mods`, `/roll`, `/base_defence`, `/item_state`, `/rarity`, `/sockets` |
| Character | `/set_level`, `/add_xp`, `/gold`, `/add_passive_points`, `/add_refund_points`, `/add_passive`, `/reset_passives`, `/ascendancy`, `/descendancy`, `/ascendancy_points`, `/reset_ascendancy`, `/atlas_points`, `/waypoints`, `/quest_flag`, `/league_flag`, `/trials`, `/quest_preset` |
| Stats | `/stat`, `/set_stat`, `/set_speed`, `/set_aoe`, `/god`, `/charges`, `/auras`, `/resistances`, `/crit`, `/block`, `/accuracy`, `/defences`, `/suppression` |
| Test hits | `/hit`, `/spellhit`, `/blockhit`, `/blind`, `/heal`, `/death_screen`, `/block_luck`, `/suppression_luck` |
| Areas and objects | `/stash_place`, `/guild_stash_place`, `/stash_add`, `/stash`, `/wp_place`, `/wp_state`, `/transition`, `/map_portal`, `/portal_rotation`, `/cosmetic`, `/hideout_keys`, `/atlas`, `/atlas_tree`, `/lab_layout` |
| Trials of Ascendancy tuning | `/trial_spike_hit`, `/trial_spike_step`, `/trial_spike_anim`, `/trial_roomba_damage`, `/trial_saw_damage`, `/trial_dart_poison`, `/trial_lava` |
| Protocol | `/raw`, `/ui` |
| Campaign driver | `/state`, `/kill`, `/quest_preset` (LocalExile's `scripts/dev/campaign/`) |

**Bosses.** Use `/kill boss` while the boss is targetable to skip upcoming life thresholds and trigger normal
death rewards. If an intermission has already started, wait until you return to the arena and try again.

**Entity drills.** `/entity [id] <verb>` runs one thing on any monster. `skills` names the actor's own skills by the
GrantedEffects Id the client shows, `skill <name>` plays one of them as its clip only (the server owes no hit),
`skill 0x1a2b` sends the raw 0x1ab clip, `kill` kills it through the normal death path (experience, drops and quest
progress, a boss's stage skipped), `life <pct>` moves its life, `anim <index> [speed]` plays an animation and `list`
shows what is near, nearest first. Without an id the nearest living monster is used, and the reply names it; the id
(hex) may lead or trail the verb. `/ai off` first keeps a scripted fight from playing on its own.

**Unsupported types.** `/npc <name or row> [degrees]` lists only components the server cannot write and reports missing
NPC or state machine data separately. Use a finite angle for `/npc`, `/npc_place` and `/npc_face`.

In 1.8.2, `/item` and `/gem` explain why a type cannot be created and leave the inventory unchanged.
Energy Blade needs an original item, so these commands also reject standalone blades on LocalExile v0.7.3-beta and earlier.

**Top rolls.** `/item <name> max` gives the item as well rolled as it can be (`/item Mageblood max`,
`/item Vaal Regalia rare max`), and `/item_max` does the same to the item on the cursor. Every implicit and explicit
value is at the top of its range (a unique's own range where it has one), and armour gets the top base defence roll. On a
magic or rare item each affix also becomes its best tier for the item level; which affixes it has is still rolled. `/item`
makes an item at the character's level: for the best tiers on a low character, hold it, `/roll rare 86`, then `/item_max`.
A value that picks something stays (a Timeless Jewel's seed, the support gem of a Forbidden Shako). The best value is
the highest number, or the lowest where less is better: damage taken, costs, flask charges used, requirements, ailments
and curses on the character. That is told by the stat's name; for another value, `/item_mod set <mod> <values>`.

**Cluster jewels.** `/cluster_jewel <small|medium|large> [passives] [sockets] [theme] [mod ...]` makes one through
the server's own maker, so it is the jewel the game makes: `/cluster_jewel large 8 2 fire_damage
AfflictionNotablePrismaticHeart__`. The theme is what the small passives grant, by its name with underscores
(`fire_damage`, `flask_duration`, `life`); a wrong word lists the size's themes. Without one the jewel gets one of its
size's, as `/item Large Cluster Jewel` does; `none` makes a jewel without a theme, whose small passives the client draws
as "Nothingness". Each `mod` is the Mods Id of an affix: a notable, or an "also grant" one.

**Stat commands.** `/set_stat <stat> <value>`, `/set_speed <percent>` and `/set_aoe <percent>` add their value to the
stat as a buff on the character in its area (no icon; the character panel shows the stat): every other source still
counts, and the buff is gone in the next area. `off` takes it away.

**God mode.** `/god` toggles the mode. `/god on` and `/god immune` boost stats and enable the server's damage immunity.
`/god stats` keeps just the boosts. `/god off` removes both. Skill costs still apply. On LocalExile through v0.7.3-beta,
some effects can still cause damage, including executes, map hit modifiers and Essence Drain. Builds containing
[LocalExile#2113](https://github.com/LocalExile/LocalExile/pull/2113) guard those paths.
The mode follows the character across area changes and relogs while the mod stays loaded. Disabling or reloading the
mod, including a reload of the Game module, ends the mode. When upgrading from 1.8.3 or earlier, restart Gateway once
to clear any god modes the older mod stored by name.

LocalExile's own dev scripts (the campaign driver, the level generator's tour loop, `client_control.py`) and Waypoint's
item crafter send these commands: install this mod for them.

`/item_tab` fills (slotted, Flask and Gem tabs) refresh unloaded inventories before publishing their changes, including tabs kept in the client cache. Existing items are preserved; quantities are added only once.

**Stash tabs.** `/stash_add <type> [count]` adds 1–10 tabs. The default limit is 40 visible tabs per stash
(`Game_STASH_TAB_CAP` overrides it). Use a StashType row number or one of the following names.

- `normal`, `premium`, `quad`, `currency`, `essence`, `fragment`, `divination`, `delve`, `blight`, `ultimatum`,
  `delirium`, `flask` and `gem` go into the personal stash. Re-enter the area or relog to see the tabs.
- `merchant` adds public tabs to the merchant shop. Reopen the shop to see them. Solo Self-Found has no shop.
- `map`, `unique` and `breach` restore a missing tab, one at a time. Map pages are created immediately.
  Restart LocalExile before using a new Unique or Breach tab so the server can load its hidden pages.
  Breach requires a server and stash with Wombgift pages from a previous tab. Releases through v0.7.3-beta
  have only a placeholder and cannot add a usable Breach tab.

Aliases include `trade`, `frag`, `fragments`, `div`, `divcard`, `cards`, `essences`, `flasks`, `gems`, `maps` and `uniques`.

**Missing arguments.** A command missing an argument it needs answers with its usage instead of running anyway. From
1.8.5 a bare `/goto` no longer sends the character into one of the atlas's nameless placeholder areas, which crashed
the client, and a bare `/hideout_keys` no longer clears the hideout keys.

Works with: 1.8.5 supports LocalExile v0.6.1-beta, v0.7.0-beta, v0.7.1-beta, v0.7.2-beta and v0.7.3-beta.
1.7.2 works with LocalExile v0.6.1-beta, v0.7.0-beta and v0.7.1-beta (a maximum roll keeps a Forbidden Flame's or Flesh's notable). 1.7.0 requires LocalExile v0.6.1-beta (`MonsterActions` for `/entity`, LocalExile/LocalExile#1354). 1.6.1 requires LocalExile v0.6.1-beta (`AscendancyFamilies`, LocalExile/LocalExile#1578). 1.6.0 requires LocalExile v0.6.0-beta (`Player`, `GameArea`, `AreaStatBuffs`, LocalExile/LocalExile#1040).
1.5.0, 1.4.1 and 1.4.0 need LocalExile v0.5.2-beta (from 1.4.1 `/god` and `/set_aoe` relight a
burning Righteous Fire through its `RelightRighteousFire`, LocalExile/LocalExile#1070; `/cluster_jewel` uses its
`ClusterJewels`, LocalExile/LocalExile#948). 1.3.0 needs LocalExile v0.5.1-beta (`/stash_add` uses LocalExile/LocalExile#891, and the server's monster calls
changed). 1.1.3 works with v0.4.3-beta and v0.5.0-beta, not v0.5.1-beta: there its `/spawn_mob` fails and ends the
connection. 1.1.2 works with v0.4.3-beta, the first with the client-table API it reads (LocalExile/LocalExile#862).
Mods reach what modules reach from v0.4.0-beta (LocalExile/LocalExile#815); not v0.3.0-beta or earlier.
