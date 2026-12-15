# Where every part of Forbidden Crafting comes from

Audit of 2026-12-12 (Forbidden Crafting 0.5.14). Method: each file's comments and history, and a line-by-line
comparison (lines of 40 characters or more, comments left out) with every mod of LocalExile-Mods and the whole
LocalExile server source. Kinds: **own** (written for Forbidden Crafting), **derived** (built on another project's code,
named in the file's header), **game data** (read from the player's client at run time or referred to by path, never
copied).

Donors, both Apache-2.0, LocalExile-Mods commit `cd5366c` (THIRD_PARTY_NOTICES.md):
- **Orb of Siphoning** (`siphon-orb`), mrnamwen;
- **Exciting Items** (`excitingitems`), marshmellion, with fixes by evrydayjunglist and Wrathen.

## Code

| File | Kind | From | What is ours |
|---|---|---|---|
| `Server/Awakening.cs` | derived | Exciting Items: the unique-implicit pool, placement modes (wild, thematic, sanity), weights, theme patterns | the orb, its limit and replacement, kinds of item, extra-implicit rules |
| `Server/Empowerment.cs` | derived | Exciting Items: value scaling, stat filters (`PicksSomething`, `LessIsBetter`, `LowerIsBetter`, `OnEnemies`) | the orb, percent range, limit, Scourge option, ContentData record, gem-level and granted-skill rules |
| `Server/Inventory.cs` | derived | Orb of Siphoning: locate, consume, change, diffs, atomic save | rewritten as shared helpers |
| `Server/ModText.cs` | derived | Orb of Siphoning: modifier text formatting | — |
| `Server/PickerBridge.cs` | derived | Orb of Siphoning: `NativeBridgeProtocol` | channel, messages, handshake kept across reloads |
| `Server/SiphonSessions.cs` | derived | Orb of Siphoning: use packets, chat choice, picker flow | sessions for three orbs, one transaction, checks at the pick |
| `Server/StandardSiphoning.cs` | derived | Orb of Siphoning: affix rules | rules without the inventory, unique implants left out |
| `Client/ForbiddenCraftingClientMod.cs` | derived | Orb of Siphoning: `SiphonClientMod` | one window for all orbs, modes, texts |
| `ForbiddenCraftingSiphonIdentity.cs` | own | — | the Orbs of Siphoning's ids, names and visuals in one place (0.5.16) |
| `ForbiddenCraftingContract.cs` | derived | Orb of Siphoning: `SiphonContract` (message shapes) | this mod's messages |
| `Server/Siphoning.cs` | own | (the Charged Orb's format follows Orb of Siphoning's) | Orb of Implicit Siphoning |
| `Server/UniqueSiphoning.cs` | own | game data | Orb of Unique Siphoning |
| `Server/Necropolis.cs`, `Rune.cs`, `Labyrinth.cs`, `Scourge.cs` | own | game data (league modifiers, weights, tags) | the orbs |
| `Server/Currencies.cs`, `ForbiddenCraftingMod.cs` | own | Orb of Siphoning's item ids and drop settings for its two orbs | everything else |
| `settings.json` | own | Orb of Siphoning's settings for its orb; modifier ids are the game's | — |

Not part of the mod: the author's tests and icon tools (scaling the generated art to 78×78 DDS), both own.

## Client assets

| File | Kind | From |
|---|---|---|
| `client-assets/Metadata/UI/Mods/forbiddencrafting/ImplicitPicker.ui` | derived | Orb of Siphoning's `SiphonPicker.ui`; game sprites by path |
| `client-assets/Metadata/Items/Currency/Mods/forbiddencrafting/*.it` | own + Orb of Siphoning templates | extend the game's `StackableCurrency` by path |
| `client-assets/patches/forbiddencrafting.datpatch.json` | own + Orb of Siphoning's 6 rows | rows clone the game's rows by id; no game data copied |

## Icons

| Icon | Made | Rights |
|---|---|---|
| All 12: Orbs of Siphoning, Implicit and Unique Siphoning (each empty and charged), Empowerment, Awakening, Necropolis, Rune, Labyrinth and Scourge Orbs | generated with OpenAI's ChatGPT from a prompt on Gerden's account, scaled to 78×78 DDS by the author's tool (Labyrinth Orb uses the Rune Orb icon as a placeholder for local testing until its own icon is made) | Gerden claims no rights to them: anyone may use them. Their source is stated here. |
| The mod's own image, `icon.png` (Waypoint, 0.5.17) | generated with OpenAI's ChatGPT from a prompt on Gerden's account, scaled to 512×512 PNG | Gerden claims no rights to it: anyone may use them. Their source is stated here. |

Replaced in 0.5.15 and no longer in the mod: Orb of Siphoning's own two icons (from its source code); the Orb of
Empowerment and Orb of Awakening icons (reworks of the game's Jewellery Recombinator and Broken Mirror of Kalandra
icons); the game's Engineer's Orb and Infused Engineer's Orb, which the Orbs of Implicit Siphoning showed by path.

## The platform

LocalExile (server) is GPL-2.0 and the LocalExile Client Extender SDK is GPL; Forbidden Crafting contains none of their
code (the comparison found no shared line) but runs in the server and links the SDK. The official LocalExile mods,
including both donors, are Apache-2.0, and so is Forbidden Crafting. Before a public release, ask the LocalExile
maintainers how they see mod licensing.
