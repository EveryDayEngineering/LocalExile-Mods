# Third-party notices

A copy of the Apache License 2.0 is in [`LICENSE`](LICENSE). Files derived from the code below carry a header naming
the original file and saying they were modified; [docs/PROVENANCE.md](docs/PROVENANCE.md) lists every file.

## Orb of Siphoning (siphon-orb)

| | |
|---|---|
| Author | mrnamwen (Liam Newman) |
| Source | https://github.com/LocalExile/LocalExile-Mods, folder `mods/siphon-orb` |
| Version, commit | 1.1.0, `cd5366cec86cfe9493ff1b17b8d63557a1f07a2b` (2026-12-08); first added in `1ab5131` (2026-11-29) |
| License | Apache License, Version 2.0 (the repository's `LICENSE`; the mod has no license, NOTICE or file headers of its own) |
| Used in | picker window and its messages, siphoning sessions, inventory helpers, modifier text, the Orb of Siphoning (rules, items) |

Details: [docs/SIPHON_ORIGIN.md](docs/SIPHON_ORIGIN.md).

Its two orb icons were used until 0.5.14 and are no longer part of Forbidden Crafting (0.5.15 has its own).

## Exciting Items (excitingitems)

| | |
|---|---|
| Author | marshmellion; fixes by evrydayjunglist (`f097657`) and Wrathen (`84941a1`, port to a newer server API) |
| Source | https://github.com/LocalExile/LocalExile-Mods, `mods/excitingitems/Server/ExcitingItems.cs` |
| Version, commit | 1.1.0, `cd5366cec86cfe9493ff1b17b8d63557a1f07a2b`; first added in `e32c59b` (2026-11-19) |
| License | Apache License, Version 2.0 (the repository's `LICENSE`; no NOTICE or file headers of its own) |
| Used in | `Server/Awakening.cs` (the unique-implicit pool, its placement modes and weights), `Server/Empowerment.cs` (the value scaling and the stat filters) |

## The platform

Forbidden Crafting runs on LocalExile (server, GPL-2.0) and the LocalExile Client Extender SDK (GPL); it contains none
of their code. It is installed with Waypoint (MIT). The official LocalExile mods it builds on are Apache-2.0.

## The game

Forbidden Crafting refers to the game's own files (UI sprites, `.ao` files, table rows to clone) by their paths only and reads the game's data at run time; it does not contain them. The
DDS icon files use the game's DDS header layout. Path of Exile is a trademark of Grinding Gear Games; Forbidden
Crafting is not affiliated with or endorsed by them.

Icons: every icon is Forbidden Crafting's own (docs/PROVENANCE.md). Until 0.5.14 the Orb of Empowerment and Orb of
Awakening icons were reworks of the game's Jewellery Recombinator and Broken Mirror of Kalandra icons, and the Orbs of
Implicit Siphoning used the game's Engineer's Orb icons by path; none of them is used any more.
