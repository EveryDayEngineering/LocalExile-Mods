# Important Notice
LocalExile is not an official Grinding Gear Games product, and it is not affiliated with or endorsed by Path of Exile or
Grinding Gear Games. LocalExile does not in any case sponsor nor support illegal public servers. If you use this project
to run an illegal public server and not for testing and learning it is your own personal choice.

This project is for fun and education only. It is intended for local gameplay with no internet, much like MMO solutions
(TrinityCore, AzerothCore, MaNGOS).

[Join Discord](https://discord.gg/pd2Fd5M6Hd)

# LocalExile-Mods
Official mods for [LocalExile](https://github.com/LocalExile/LocalExile), the local server for the Path of Exile
**3.29.3c** and **3.29.3d** clients. Every mod here is maintained with the project; pull requests that fix or improve
existing official mods are welcome.

**Building a new mod?** Host it in **your own public GitHub repository** and list it automatically in
[Waypoint](https://github.com/LocalExile/Waypoint) through LocalExile's mod discovery
([LocalExile/Archives](https://github.com/LocalExile/Archives)) — no pull request to this repository is needed.

A mod is a folder with a `mod.json` and either C# scripts (`.cs` files), which the LocalExile Gateway compiles when it
loads them, or a C# project, whose built `.dll` is published in the mod's releases (with an optional
[LocalExile Client Extender (LECE)](https://github.com/LocalExile/LocalExile-ClientExtender) client component). Most mods
run in every league; one that is a league's own content runs only in the leagues that list it, and may bring that league
with it.

## Publish your own mod

Keep new mods in your own public GitHub repository so you stay in full control of your code, releases, and updates.
LocalExile's mod discovery automatically indexes eligible repositories and lists them in Waypoint's **Browse** panel:

1. **Create a fresh public GitHub repository** (not a fork — discovery skips ordinary forks). Start from one of the
   starter downloads below for a single server mod, or follow the
   [Archives author guide](https://github.com/LocalExile/Archives/blob/main/catalogue/AUTHORS.md) for a custom single-mod
   (`mod.json`) or multi-mod collection (`mods.json`) layout. Discovery supports both server mods and dual-side
   [LECE](https://github.com/LocalExile/LocalExile-ClientExtender) mods (standalone client plugins and `RawAccess` stay
   outside community discovery).
2. **Build and test locally** against LocalExile (see the
   [mod guide](https://github.com/LocalExile/LocalExile/blob/main/Agents/docs/dev/modding.md)).
3. **Publish a stable GitHub release** tagged `<id>-v<version>` with `<id>-<version>.zip` attached (not a draft or
   prerelease). GitHub supplies the SHA-256 digest automatically; if needed, attach `<id>-<version>.zip.sha256`.
4. **Add the GitHub topic `localexile-mod`** under your repository's **About** settings.
   [LocalExile/Archives](https://github.com/LocalExile/Archives) scans tagged repositories automatically (about once an
   hour) and lists passing releases in Waypoint under **All mods** and **Community mods**. Remove the topic at any time
   to opt out.

### Optional starter downloads

Choose a starter for a single server mod, extract it, and open `START-HERE.txt`. Each includes a working example and a
GitHub workflow that checks your package and drafts releases:

| Starter | Best for |
| --- | --- |
| [Download Script Mod](https://github.com/LocalExile/LocalExile-Mods/releases/download/mod-starters/script-mod.zip) | Loose C# scripts compiled by the Gateway |
| [Download Server Mod](https://github.com/LocalExile/LocalExile-Mods/releases/download/mod-starters/server-mod.zip) | A compiled C# project that ships a DLL |

[Starter getting started](templates/README.md) · [Archives author guide](https://github.com/LocalExile/Archives/blob/main/catalogue/AUTHORS.md) · [SHA-256 checksums](https://github.com/LocalExile/LocalExile-Mods/releases/download/mod-starters/SHA256SUMS.txt)

If your LECE client DLL generates effects at runtime, see
[how to declare runtime assets](https://github.com/LocalExile/LocalExile-ClientExtender/blob/main/docs/guides/content-and-assets.md#effects-generated-by-a-client-dll)
in your mod's `nativeClient` block.

## To install a mod
Use **[Waypoint](https://github.com/LocalExile/Waypoint)**, LocalExile's launcher. Its **Browse** panel lists both
official mods from this repository and community mods discovered through
[LocalExile/Archives](https://github.com/LocalExile/Archives), and installs one with a click. Its **Mods** panel turns
them on and off and edits their settings. You can also add another repository by URL in Browse or install a mod folder
from your disk.

By hand, without Waypoint:
1. Put the mod's folder into the `Mods/Binaries/` folder of your LocalExile (the extracted release, or a checkout), so it
   becomes `Mods/Binaries/<id>/`. For a script mod that is `mods/<id>/` from this repository; for a project mod, the
   contents of its release zip.
2. Start the game as usual with `LocalExile.exe` (or `live.ps1` in a checkout). A Gateway that is already running loads the
   mod by itself within a second; a mod that brings a league or world data needs the servers restarted.
3. In game, `/mod` lists the mods and why any did not load; `/mod_enable <id>` and `/mod_disable <id>` turn one on or off.

Each mod's own `README.md` says what it does, its chat commands, its settings and the LocalExile versions it works with.

## Releases
Each official mod here is released on its own, from the tag `<id>-v<version>` (for example `gm-commands-v1.0.0`), with the
asset `<id>-<version>.zip`: the folder that goes into `Mods/Binaries/<id>/`. The release notes say which LocalExile
versions it works with. The maintainers publish the releases of the mods in this repository.

## Mods

<!-- mods-table:start -->
| Mod | What it does |
|---|---|
| [afflictionrelics](mods/afflictionrelics/) | Brings back Affliction's That Which Was Taken and Wildwood charms as natural drops (charm sockets come with the Wildwood Primalist). |
| [autoidentify](mods/autoidentify/) | Magic, rare and unique items drop already identified; pick which rarities in the settings. |
| [backpack](mods/backpack/) | An optional native 20-slot extra backpack for every character class. |
| [biggerstacks](mods/biggerstacks/) | Raises per-cell stack limits in the player inventory and normal stash tabs for ordinary stackable item types. |
| [crucible](mods/crucible/) | Restore the Crucible league with weapon and shield passive trees, league drops, Geodes, Remnants, the Forge of the Titans combining bench and furnaces, and an optional LECE plugin for the native Forge interface (a league's mod) |
| [currencyaura](mods/currencyaura/) | Auto-loots currency, and optionally divination cards, scarabs and fragments, near you like gold, with an optional delay so you still see the drops land. |
| [currencyloot](mods/currencyloot/) | Adds configurable bonus rolls for specific currencies on monster kills. |
| [deathrecap](mods/deathrecap/) | A Path of Exile 2 style Death Summary for PoE1: after you die, see how much damage you took and how fast, each damage type taken and mitigated with paired DoTs, numbered scrollable attackers, active ailments and debuffs, and the killing blow. Alt+D toggles the panel (LECE); /recap prints it in chat. Lightweight and tested on a live client for performance checks. |
| [deposit](mods/deposit/) | /deposit at your stash empties currency, fragments, divination cards, essences, gems and flasks from your inventory into their special tabs in one go. Choose which tabs it fills and which items it keeps; gear always stays. |
| [endlessstrand](mods/endlessstrand/) | A league with no campaign: one map from level 1 to 100, picks that stack until you die, Pacts, a Forge, Endless runs and Prestige (a league's mod) |
| [equipmentfusion](mods/equipmentfusion/) | Adds non-weapon skin-transfer donor attributes and independently calculated defences automatically. |
| [fastcampaign](mods/fastcampaign/) | A faster campaign: 5x kill experience, +50% movement speed, and /fast lists the commands that skip ahead. |
| [forbiddencrafting](mods/forbiddencrafting/) | Crafting currencies that move, empower and add modifiers, among them unique items' modifiers, Necropolis, runesmithing, Labyrinth enchantments and Scourge modifiers, and a Forbidden Orb of Siphoning beside Siphon Orb. |
| [globalchat](mods/globalchat/) | Talk to other LocalExile players: global, trade and whisper chat go through the LocalExile global chat server. |
| [gm-commands](mods/gm-commands/) | The development and testing chat commands: teleport, items, monsters, experience, quest flags, test hits and protocol probes. |
| [harvestheartofthegrove](mods/harvestheartofthegrove/) | The 3.13 Heart of the Grove: on rare occasions a map's Sacred Grove holds Oshabi's encounter instead of crops (a league's mod) |
| [idols](mods/idols/) | Legacy of Phrecia's Idols: items with map modifiers that affect every map you open while they lie in the Idol inventory, with an optional LECE 32-cell Idol Board (a league's mod) |
| [itemquantity](mods/itemquantity/) | 10 times as many item drops from every kill. |
| [itemrarity](mods/itemrarity/) | 10 times the chance of magic, rare and unique equipment. |
| [liveeconomy](mods/liveeconomy/) | Faustus's Currency Exchange as a live market: the official Path of Exile leagues' prices, a spread, depth, and orders that fill with time. |
| [loottools](mods/loottools/) | Pull, pick up and merge nearby loot with /loottools or use the optional LECE toolbar for filter-aware actions and quick filter reloads. |
| [lootweights](mods/lootweights/) | Tune drop quantity, rarity, gold, maps, item kinds, map cards and scarabs, and single currencies, cards and scarabs. |
| [mapdrop](mods/mapdrop/) | Adds configurable bonus map drops in Atlas maps and optionally in the late campaign. |
| [mercenaries326](mods/mercenaries326/) | Hire permanent mercenaries on any class, duel to exile attribute types for ten encounters, and customize unique armour, encounter levels and Luminary bonuses. |
| [mirage](mods/mirage/) | The Mirage league (3.28): Faridun's captive djinn, Wishes and mirage areas in maps, in every league and Standard. |
| [necropolis](mods/necropolis/) | Core Necropolis corpse-crafting in a 2D 64-plot Morgue & Coffin Locker UI with magnetic auto-collect and Undertaker Arimor. |
| [nessadevelopmenttabs](mods/nessadevelopmenttabs/) | Nessa sells Awakened Gems, Exceptional Gems, Maps, Originator Maps and Unique Maps in the leagues that list this mod (a league's mod) |
| [overlay](mods/overlay/) | Dear ImGui and ImPlot in-game overlay and shared Mod-Tab Hub powered by LECE 1.5.0+ (DX12 and Vulkan). Includes live Status, Player, Entities, Mod Tabs, Console, Help command forms, World/Travel, Character tools, interactive server walkable Minimap with right-click teleport, Sync drift and Timing charts, Packet counters, Capture Checklist with click-through HUD strip, Log, and Settings. Insert toggles; /overlay prints a chat summary without LECE. |
| [passiveloadouts](mods/passiveloadouts/) | Keep several named passive skill trees per character and switch between them from tabs on the passive tree (LECE) or with /tree, as the Atlas keeps its trees. |
| [passivemultiplier](mods/passivemultiplier/) | Separate multipliers for every passive point source: the passive skill tree, ascendancy, the Atlas tree, Wildwood ascendancy and the Genesis Tree. |
| [petloot](mods/petloot/) | Worn pets collect selected currency with per-character filters and an immediate pause switch. |
| [phreciaascendancies](mods/phreciaascendancies/) | Legacy of Phrecia's alternate ascendancy classes and the Phrecia league, which also needs the idols mod (a league's mod) |
| [playerbots](mods/playerbots/) | Server-driven characters that play the campaign, visit the towns and can join a party, so a server feels lived in (a league's mod) |
| [prestige](mods/prestige/) | Retire your exile with Navali, earn a permanent bonus or gold, and begin another life with your waypoints and Book of Lives (a league's mod) |
| [sentinel](mods/sentinel/) | Restore the Sentinel league (3.18.0e): Stalker, Pandemonium and Apex Sentinels that drop from monsters, deploy from the league HUD, empower enemies and grant rewards, with the Sentinel Controller, Sentinel Caches, unique Sentinels, Power Cores and Recombinators, the 3.18.0 drop levels and modifier weights, and an optional LECE plugin for the assembly window (a league's mod) |
| [siphon-orb](mods/siphon-orb/) | Adds Orb of Siphoning and Charged Orb of Siphoning custom currencies with a native Recombinator-style modifier picker UI to steal an explicit modifier from one Magic or Rare item and imbue it onto another. |
| [skip-campaign](mods/skip-campaign/) | Adds an opt-in Skip Campaign toggle to character creation (with LECE) and /skipcampaign fallback so eligible characters start directly in Karui Shores with campaign quest flags, Pantheon gods, Lilly Roth unlocks, passive and refund books, Kitava penalties, waypoints, refund points, and ascendancy trials applied. |
| [sockets](mods/sockets/) | Controls socket counts, link groups, and socket colours on dropped equipment, with configurable ranges, modes, and rarity filters. |
| [spectremanager](mods/spectremanager/) | Remembers every spectre you raise, corpse-item spectres included, and lets you summon corpses with /spectres or manage your spectres from a window (Alt+L, needs LECE). |
| [stashqol](mods/stashqol/) | Adds an optional stash action rail, affinity deposits, inventory sorting, bulk sales and upgrades, regex crafting, stack use and Path of Building passive plans. |
| [survivors](mods/survivors/) | The Survivors league: survive the horde; skills cast themselves, and each run level offers an upgrade (a league's mod) |
| [thirdringslot](mods/thirdringslot/) | Gives every character the third ring slot, the stat The Unseen Hand ascendancy passive grants. |
| [toptieronly](mods/toptieronly/) | Forces currency-crafted and/or ground-dropped modifiers to roll the highest tier allowed by the item's Item Level, grants independent perfect numeric rolls for Currency, Ground Loot, Crafting Bench, Uniques, Implicits, and Sacred Orb / Ground Base Item Defence Percentile, and excludes Maps. |
| [uniquetracker](mods/uniquetracker/) | Highlights dropped unique items missing from your Unique Stash Tab with configurable ground beams, minimap icons, and chat alerts (English & Chinese). |
| [vaalgemmax](mods/vaalgemmax/) | Applies customizable guaranteed outcomes (Max Level +1, 23% Quality, Vaal variant) when corrupting a Skill Gem with a Vaal Orb. |
| [waypoint-tools](mods/waypoint-tools/) | Lets Waypoint's tools reach the game without the client control bridge: the item crafter gives its items through it. |
| [zoom](mods/zoom/) | A wider view in normal play: the camera stands further back, and /zoom sets how far. |
<!-- mods-table:end -->

## Contributing
People and AI agents are both welcome.

- **New mods:** Publish in your own public GitHub repository and opt into mod discovery with the `localexile-mod` topic
  (see [Publish your own mod](#publish-your-own-mod) and the
  [Archives author guide](https://github.com/LocalExile/Archives/blob/main/catalogue/AUTHORS.md)) rather than opening a
  pull request here.
- **Fixes and improvements to existing official mods:** Start with [AGENTS.md](AGENTS.md) for the repository layout,
  rules, and pull request guidelines.
- **Modding reference:** How mods work (hooks, settings, reloading, and client extensions) is in LocalExile's
  [mod guide](https://github.com/LocalExile/LocalExile/blob/main/Agents/docs/dev/modding.md) and the
  [LECE repository](https://github.com/LocalExile/LocalExile-ClientExtender).
