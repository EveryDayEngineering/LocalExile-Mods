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

| Mod | What it does |
|---|---|
| [liveeconomy](mods/liveeconomy/) | Faustus's Currency Exchange as a live market, at the official Path of Exile leagues' prices |
| [fastcampaign](mods/fastcampaign/) | a faster campaign: 5× kill experience, +50% movement speed, `/fast` lists the commands that skip ahead |
| [gm-commands](mods/gm-commands/) | the development and testing chat commands: teleport, items, monsters, experience, test hits, protocol probes |
| [gm-web](mods/gm-web/) | gm-commands as a browser page at http://127.0.0.1:6111/ (loopback only): pick a command, it runs in game; snapshots the saves before a command, and searches gems and jewels too |
| [globalchat](mods/globalchat/) | talk to other LocalExile players through the LocalExile global chat server |
| [waypoint-tools](mods/waypoint-tools/) | lets Waypoint's tools reach the game without the client control bridge: the item crafter gives its items through it |
| [equipmentfusion](mods/equipmentfusion/) | automatic attributes and defences from non-weapon native skin transfers; donor gems and skills excluded |
| [backpack](mods/backpack/) | an optional native 20-slot extra backpack for every class, with safe recovery after disable |
| [petloot](mods/petloot/) | optional pet pickup with per-character filters, minimum stacks, pause/resume and configurable 2x pet speed |
| [zoom](mods/zoom/) | a wider view in normal play: the camera stands further back, the mouse wheel reaches it, `/zoom` sets how far |
| [itemquantity](mods/itemquantity/) | 10× as many item drops |
| [currencyloot](mods/currencyloot/) | Configurable bonus currency per eligible kill |
| [lootweights](mods/lootweights/) | Drop quantity, rarity, gold, maps, item kinds, map cards and scarabs, and single currencies, cards and scarabs |
| [mapdrop](mods/mapdrop/) | Configurable bonus map rolls for eligible kills |
| [pob](mods/pob/) | preview and import character builds through an external converter; requires LocalExile #639 |
| [itemrarity](mods/itemrarity/) | 10× the chance of magic, rare and unique equipment |
| [harvestheartofthegrove](mods/harvestheartofthegrove/) | the 3.13 Heart of the Grove: now and then a map's Sacred Grove holds Oshabi's encounter instead of crops; a league's mod |
| [idols](mods/idols/) | Legacy of Phrecia's Idols: items with map modifiers for every map you open, the 41 unique ones too; a league's mod |
| [nessadevelopmenttabs](mods/nessadevelopmenttabs/) | Nessa sells Awakened and Exceptional Gems and Maps of every kind; a league's mod |
| [phreciaascendancies](mods/phreciaascendancies/) | Legacy of Phrecia's alternate ascendancy classes and the Phrecia league; a league's mod |
| [playerbots](mods/playerbots/) | server-driven characters that play the campaign, visit the towns and join a party; a league's mod |
| [survivors](mods/survivors/) | the Survivors league: survive the horde, skills cast themselves, an upgrade each run level; a league's mod |
| [excitingitems](mods/excitingitems/) | rare drop surprises: unique modifiers as extra implicits, empowered modifiers and a fractured extra modifier, all configurable |
| [skip-campaign](mods/skip-campaign/) | opt-in Skip Campaign toggle on character creation (with LECE, formerly NativeMods) and `/skipcampaign apply` fallback to spawn directly in Karui Shores at Lv.68 with campaign quest flags, passive books, Kitava penalties, waypoints, refund points, ascendancy trials, and starting gold |
| [siphon-orb](mods/siphon-orb/) | custom Orb of Siphoning and Charged Orb of Siphoning currencies with a native LECE Recombinator-style modifier picker UI (and `/siphon` chat fallback) to steal an explicit modifier from one Magic or Rare item and imbue it onto another |
| [mercenaries326](mods/mercenaries326/) | 3.26 Mercenaries of Trarthus for every class: permanent mercenaries, all unique slots including body armour, optional all-zone spawning from Mud Flats, and Luminary bonuses that are on by default and can each be turned off; needs LocalExile 0.7.0-beta or later |
| [deposit](mods/deposit/) | `/deposit` at your stash sends currency, fragments, cards, essences, gems and flasks to their special tabs in one go, with a keep list |
| [currencyaura](mods/currencyaura/) | auto-loots currency near you like gold, with optional divination cards and scarabs, an adjustable radius and a never-pick-up list |
| [thirdringslot](mods/thirdringslot/) | the third ring slot for every character, the stat The Unseen Hand grants, without the ascendancy |
| [statecontrol](mods/statecontrol/) | testing and practice tools: save and load characters and the stash, fill, add and remove stash tabs, make level 100 characters; requires LocalExile #1170 and #1172 |
| [prestige](mods/prestige/) | retire your exile with Navali in Prestige Rebirth, keep waypoints and Atlas progress, and earn a permanent bonus or league gold |
| [crucible](mods/crucible/) | Crucible (3.21) league: in-zone Crucible Forges, branching weapon/shield passive trees, Magmatic Ore, sell-bonus vendor rewards, Geodes/Remnants, and Forge of the Titans tree combining; a league's mod |
| [loottools](mods/loottools/) | filter-aware Loot Magnet (`Alt+M`), AoE Pickup (`Alt+G`), atomic Ground Loot Merger (`Alt+R` + optional auto-merge), and quick Item Filter reload (`Alt+F`) with optional LECE HUD/keybinds and `/loottools` chat fallback |
| [stashqol](mods/stashqol/) | Stash & inventory QoL: Deposit All, Vendor All, 12×5 Inventory Sort, Map 3→1 Upgrade, Blight Oil Cascade, Regex Item Roller, `Ctrl+Shift+RMB` Bulk Stack Use, PoB Passive Auto-Apply, and custom stash affinities (with optional LECE native UI and `/stashqol` fallback) |
| [deathrecap](mods/deathrecap/) | Path of Exile 2–style Death Summary panel (with LECE) and /recap chat fallback: damage taken & mitigated by type with paired DoTs, numbered scrollable attackers, and all active ailments/debuffs |
| [qol](mods/qol/) | Quality of Life: smart Deposit All (works best with State Control's `/state organise_stash confirm`), stash-open leftmost/Shift-Currency tab defaults & auto-collapsed tab list, inventory/tab sort, Vendor Tab, Map 3→1 upgrade, filter-aware Bring Loot, Auto-Collect Gold, scroll-free portal keybind, pickup price popups, and Unique Copies overflow (LECE UI, Windows overlay, and `/qol` commands) |

## Contributing
People and AI agents are both welcome. Start with [AGENTS.md](AGENTS.md): how a mod is laid out, the rules, and how to
open a pull request. How mods work (hooks, settings, reloading) is in LocalExile's
[mod guide](https://github.com/LocalExile/LocalExile/blob/main/Agents/docs/dev/modding.md).
