# Important Notice
LocalExile is not an official Grinding Gear Games product, and it is not affiliated with or endorsed by Path of Exile or
Grinding Gear Games. LocalExile does not in any case sponsor nor support illegal public servers. If you use this project
to run an illegal public server and not for testing and learning it is your own personal choice.

This project is for fun and education only. It is intended for local gameplay with no internet, much like MMO solutions
(TrinityCore, AzerothCore, MaNGOS).

[Join Discord](https://discord.gg/pd2Fd5M6Hd)

# LocalExile-Mods
Official mods for [LocalExile](https://github.com/LocalExile/LocalExile), the local server for the Path of Exile
**3.29.3b** client. Every mod here is maintained with the project, and contributors and new contributors are welcome to
add their own or improve one by pull request.

A mod is a folder with a `mod.json` and either C# scripts (`.cs` files), which the LocalExile Gateway compiles when it
loads them, or a C# project, whose built `.dll` is published in the mod's releases. Most mods run in every league; one
that is a league's own content runs only in the leagues that list it, and may bring that league with it.

## To install a mod
Use **Waypoint**, LocalExile's launcher. Its Browse panel lists this repository's mods and installs one with a click:
from its release, or from its source when it has none. Its Mods panel turns them on and off and edits their settings.
Mods are not only here: anyone can keep mods in their own repository with the same layout and a `mods.json` index, publish
their own releases, and add it to Waypoint's Browse panel by its URL. Waypoint also installs a mod folder from your disk.

By hand, without Waypoint:
1. Put the mod's folder into the `Mods/Binaries/` folder of your LocalExile (the extracted release, or a checkout), so it
   becomes `Mods/Binaries/<id>/`. For a script mod that is `mods/<id>/` from this repository; for a project mod, the
   contents of its release zip.
2. Start the game as usual with `LocalExile.exe` (or `live.ps1` in a checkout). A Gateway that is already running loads the
   mod by itself within a second; a mod that brings a league or world data needs the servers restarted.
3. In game, `/mod` lists the mods and why any did not load; `/mod_enable <id>` and `/mod_disable <id>` turn one on or off.

Each mod's own `README.md` says what it does, its chat commands, its settings and the LocalExile versions it works with.

## Releases
Each mod is released on its own, from the tag `<id>-v<version>` (for example `gm-commands-v1.0.0`), with the asset
`<id>-<version>.zip`: the folder that goes into `Mods/Binaries/<id>/`. The release notes say which LocalExile versions it
works with. The maintainers publish the releases of the mods in this repository.

## Mods

<!-- mods-table:start -->
| Mod | What it does |
|---|---|
| [afflictionrelics](mods/afflictionrelics/) | Brings back Affliction's That Which Was Taken and Wildwood charms as natural drops (charm sockets come with the Wildwood Primalist). |
| [autoidentify](mods/autoidentify/) | Magic, rare and unique items drop already identified; pick which rarities in the settings. |
| [backpack](mods/backpack/) | An optional native 20-slot extra backpack for every character class. |
| [cosmeticdrops](mods/cosmeticdrops/) | Locks microtransactions and hideouts until you earn them from kills and strongboxes across bosses, league encounters, and map tilesets (with configurable copies per unlock and /cosmetics tracking). |
| [crucible](mods/crucible/) | Restore the Crucible league with weapon and shield passive trees, league drops, Geodes, Remnants, the Forge of the Titans combining bench and furnaces, and an optional LECE plugin for the native Forge interface (a league's mod) |
| [currencyaura](mods/currencyaura/) | Auto-loots currency, and optionally divination cards, scarabs and fragments, near you like gold, with an optional delay so you still see the drops land. |
| [currencyloot](mods/currencyloot/) | Adds configurable bonus rolls for specific currencies on monster kills. |
| [deathrecap](mods/deathrecap/) | A Path of Exile 2 style Death Summary for PoE1: after you die, see how much damage you took and how fast, each damage type taken and mitigated with paired DoTs, numbered scrollable attackers, active ailments and debuffs, and the killing blow. Alt+D toggles the panel (LECE); /recap prints it in chat. Lightweight and tested on a live client for performance checks. |
| [deposit](mods/deposit/) | /deposit at your stash empties currency, fragments, divination cards, essences, gems and flasks from your inventory into their special tabs in one go. Choose which tabs it fills and which items it keeps; gear always stays. |
| [dynamicweather](mods/dynamicweather/) | Adds configurable per-area chances for time-of-day lighting, global .env weather, and optional .ao particle weather layers with indoor/outdoor, biome, and hot/cold vibe coherence. |
| [endlessstrand](mods/endlessstrand/) | A league with no campaign: one map from level 1 to 100, picks that stack until you die, Pacts, a Forge, Endless runs and Prestige (a league's mod) |
| [equipmentfusion](mods/equipmentfusion/) | Adds non-weapon skin-transfer donor attributes and independently calculated defences automatically. |
| [excitingitems](mods/excitingitems/) | Rare chances on magic, rare and unique drops: a unique item's modifier as an extra implicit, an empowered modifier 10-100% above its roll, and one modifier more than the item could have, fractured with its side; they can all land on one item. |
| [expandedcurrencies](mods/expandedcurrencies/) | Adds a dynamic, mod-extensible Expanded Currencies stash panel for unspecialized vanilla currencies and custom mod orbs with quick-stash routing, optional LECE native UI, and /ec chat fallback. |
| [fastcampaign](mods/fastcampaign/) | A faster campaign: 5x kill experience, +50% movement speed, and /fast lists the commands that skip ahead. |
| [forbiddencrafting](mods/forbiddencrafting/) | Crafting currencies that move, empower and add modifiers, among them unique items' modifiers, Necropolis, runesmithing and Scourge modifiers, and a Forbidden Orb of Siphoning beside Siphon Orb. |
| [globalchat](mods/globalchat/) | Talk to other LocalExile players: global, trade and whisper chat go through the LocalExile global chat server. |
| [gm-commands](mods/gm-commands/) | The development and testing chat commands: teleport, items, monsters, experience, quest flags, test hits and protocol probes. |
| [harvestheartofthegrove](mods/harvestheartofthegrove/) | The 3.13 Heart of the Grove: on rare occasions a map's Sacred Grove holds Oshabi's encounter instead of crops (a league's mod) |
| [idols](mods/idols/) | Legacy of Phrecia's Idols: items with map modifiers that affect every map you open while they lie in the Idol inventory, with an optional LECE 32-cell Idol Board (a league's mod) |
| [itemquantity](mods/itemquantity/) | 10 times as many item drops from every kill. |
| [itemrarity](mods/itemrarity/) | 10 times the chance of magic, rare and unique equipment. |
| [liveeconomy](mods/liveeconomy/) | Faustus's Currency Exchange as a live market: the official Path of Exile leagues' prices, a spread, depth, and orders that fill with time. |
| [loottools](mods/loottools/) | Filter-aware Loot Magnet, AoE Pickup, atomic Ground Loot Merger, and quick Item Filter reload with optional LECE HUD/keybinds and /loottools chat commands. |
| [lootweights](mods/lootweights/) | Tune drop quantity, rarity, gold, maps, item kinds, map cards and scarabs, and single currencies, cards and scarabs. |
| [mapdrop](mods/mapdrop/) | Adds configurable bonus map drops in Atlas maps and optionally in the late campaign. |
| [mercenaries326](mods/mercenaries326/) | Brings 3.26 Mercenaries of Trarthus to every class: permanent mercenaries, all unique slots including body armour, optional all-zone spawning from Mud Flats, and Luminary bonuses that are on by default and can each be turned off. |
| [minionsrebuffed](mods/minionsrebuffed/) | Boosts minion stats and Raise Spectre levels, restores Minion Damage Support bonuses, grants on-kill effects for owned kills and adds /spectre for normally restricted corpses. |
| [namesmith](mods/namesmith/) | Gives rare drops and rare monsters rich thematic generated names (customizable in names.json) and lets you custom-name any item on your cursor with /rename. |
| [necropolis](mods/necropolis/) | Core Necropolis corpse-crafting in a 2D 64-plot Morgue & Coffin Locker UI with magnetic auto-collect and Undertaker Arimor. |
| [nessadevelopmenttabs](mods/nessadevelopmenttabs/) | Nessa sells Awakened Gems, Exceptional Gems, Maps, Originator Maps and Unique Maps in the leagues that list this mod (a league's mod) |
| [overlay](mods/overlay/) | Dear ImGui and ImPlot in-game overlay and shared Mod-Tab Hub powered by LECE 1.5.0+ (DX12 and Vulkan). Includes live Status, Player, Entities, Mod Tabs, Console, Help command forms, World/Travel, Character tools, interactive server walkable Minimap with right-click teleport, Sync drift and Timing charts, Packet counters, Capture Checklist with click-through HUD strip, Log, and Settings. Insert toggles; /overlay prints a chat summary without LECE. |
| [passiveloadouts](mods/passiveloadouts/) | Keep several named passive skill trees per character and switch between them from tabs on the passive tree (LECE) or with /tree, as the Atlas keeps its trees. |
| [petloot](mods/petloot/) | Worn pets collect selected currency with per-character filters and an immediate pause switch. |
| [phreciaascendancies](mods/phreciaascendancies/) | Legacy of Phrecia's alternate ascendancy classes and the Phrecia league, which also needs the idols mod (a league's mod) |
| [playerbots](mods/playerbots/) | Server-driven characters that play the campaign, visit the towns and can join a party, so a server feels lived in (a league's mod) |
| [prestige](mods/prestige/) | Retire your exile with Navali, earn a permanent bonus or gold, and begin another life with your waypoints and Book of Lives (a league's mod) |
| [qol](mods/qol/) | Quality-of-life actions with LECE in-game buttons and /qol chat commands: smart Deposit All (special tabs, affinities, named tabs, Chart Locker), stash-open leftmost/Shift-Currency tab defaults & auto-collapsed tab list, inventory/stash sort, Identify All (inventory, stash tab, and filter-shown ground loot via F4), Vendor Tab, 3-to-1 Map Upgrade, filter-aware Bring Loot (F5), Auto-Collect Gold, Auto-Remove Hidden Loot, Auto-Stash Currency/Fragments/Scarabs, scroll-free portal keybind, /qol recipes (unlock all Crafting Bench recipes), native pickup price popups (with Live Economy), Unique Copies overflow, and optional requirement toggles. |
| [siphon-orb](mods/siphon-orb/) | Adds Orb of Siphoning and Charged Orb of Siphoning custom currencies with a native Recombinator-style modifier picker UI (and /siphon chat fallback) to steal an explicit modifier from one Magic or Rare item and imbue it onto another. |
| [skip-campaign](mods/skip-campaign/) | Adds an opt-in Skip Campaign toggle to character creation (with LECE, formerly NativeMods) and /skipcampaign fallback so eligible characters start directly in Karui Shores with campaign quest flags, passive books, Kitava penalties, waypoints, refund points, and ascendancy trials applied. |
| [spectremanager](mods/spectremanager/) | Remembers every spectre you raise, corpse-item spectres included, and lets you summon corpses with /spectres or manage your spectres from a window (Alt+L, needs LECE). |
| [stashqol](mods/stashqol/) | Adds stash and inventory QoL actions (Deposit All, Vendor All, 12x5 Inventory Sort, Map 3-to-1 Upgrade, Blight Oil Cascade, Regex Item Roller, Ctrl+Shift+RMB Bulk Stack Use, PoB Passive Auto-Apply, and custom stash affinities) with optional LECE native UI and /stashqol chat fallback. |
| [statecontrol](mods/statecontrol/) | Chat commands under /scon for testing and practice: named character, account-set, and stash saves (/scon save_character, load_character, saveall_characters, loadall_characters, save_stash, load_stash, undo_stash, list, delete), set level (/scon level), unlock Pantheon (/scon pantheon), rename characters (/scon rename_character), manage stash tabs (/scon clear_stash, fill_stash, add_tab, remove_tab, organise_stash), and create level 100 characters of every ascendancy (/scon make_characters). |
| [survivors](mods/survivors/) | The Survivors league: survive the horde; skills cast themselves, and each run level offers an upgrade (a league's mod) |
| [thirdringslot](mods/thirdringslot/) | Gives every character the third ring slot, the stat The Unseen Hand ascendancy passive grants. |
| [toptieronly](mods/toptieronly/) | Forces currency-crafted and/or ground-dropped modifiers to roll the highest tier allowed by the item's Item Level, grants independent perfect numeric rolls for Currency, Ground Loot, Crafting Bench, Uniques, Implicits, and Sacred Orb / Ground Base Item Defence Percentile, and excludes Maps. |
| [vaalgemmax](mods/vaalgemmax/) | Applies customizable guaranteed outcomes (Max Level +1, 23% Quality, Vaal variant) when corrupting a Skill Gem with a Vaal Orb. |
| [waypoint-tools](mods/waypoint-tools/) | Lets Waypoint's tools reach the game without the client control bridge: the item crafter gives its items through it. |
| [zoom](mods/zoom/) | A wider view in normal play: the camera stands further back, and /zoom sets how far. |
<!-- mods-table:end -->

## Contributing
People and AI agents are both welcome. Start with [AGENTS.md](AGENTS.md): how a mod is laid out, the rules, and how to
open a pull request. How mods work (hooks, settings, reloading) is in LocalExile's
[mod guide](https://github.com/LocalExile/LocalExile/blob/main/Agents/docs/dev/modding.md).
