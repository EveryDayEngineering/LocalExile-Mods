# Orb of Siphoning

Adds two custom crafting currencies — **Orb of Siphoning** and **Charged Orb of Siphoning** — with a native Recombinator-style modifier picker UI so you can steal a chosen explicit modifier from one Magic or Rare item and imbue it onto another.

## How it works

1. Obtain empty **Orbs of Siphoning** from natural world currency drops (configurable in `settings.json`, starting at area level 45 by default) or with `/siphon give [1..20]`.
2. **Right-click Orb of Siphoning → Left-click** any uncorrupted, unmirrored, identified Magic or Rare item in your inventory or stash.
3. The native Recombinator-style **`SiphonPicker.ui`** modal opens listing every explicit modifier on the item with formatted Path of Exile stat text. Pick a non-fractured modifier and click **Siphon Modifier** — the server removes that modifier from the source item, consumes 1 empty orb, and places a persistent **Charged Orb of Siphoning** (`stack size = 1`) into your inventory showing the stolen modifier directly on its native hover tooltip (persisted in `characters.db`).
4. **Right-click Charged Orb of Siphoning → Left-click** a second Magic or Rare item. **`SiphonPicker.ui`** opens in **Imbue** mode displaying the stored modifier above the destination item's explicit modifiers, automatically locking fractured modifiers, duplicate mod groups, and slots that would exceed Prefix/Suffix caps. Pick a compatible modifier and click **Replace Modifier** to imbue the modifier (preserving exact rolled values by default) and consume the Charged Orb.

## LECE Client Plugin & Composable `.datpatch.json`

This is a **dual-side mod** for LECE (LocalExile Client Extender, `sdkVersionRange: ">=1.2.3 <2.0.0"`, zero `rawAccess` required):

- **With LECE (`Client/` → `siphon-orb.Client.dll` + `client-assets/`):**
  - `client-assets/patches/siphon-orb.datpatch.json` appends `ItemVisualIdentity`, `BaseItemTypes`, and `CurrencyItems` rows cleanly via Waypoint's `DatPatchMerger` without overwriting any stock currency row and composes alongside other `.datpatch.json` mods.
  - `client-assets/Metadata/Items/Currency/Mods/siphon-orb/*.it` and `client-assets/Metadata/UI/Mods/siphon-orb/SiphonPicker.ui` supply the item definitions and Recombinator-style modifier picker window.
  - `siphon-orb.Client.dll` builds the 78×78 PoE 3.29 DX10 RGBA8 `.dds` + `.dds.header` icons for both orbs in pure C# at load time (via `IFileOverlayService.RegisterVirtualFile`) and drives `SiphonPicker.ui` over `HostRuleset 0xA0` (`channel: "siphon-orb"`).
- **Without the LECE client plugin (`nativeClient.required = false`):**
  - If the client lacks the LECE picker plugin, the server falls back to numbered chat prompts (`/siphon pick <1..N>` and `/siphon cancel`). Note that displaying and right-clicking custom appended currency items in-client requires Waypoint's `.datpatch.json` merge (`Client/Mods/.merged-cache/`) enabled with LECE.

## Chat commands

| Command | What it does |
|---|---|
| `/siphon` or `/siphon help` | Shows Orb of Siphoning usage instructions |
| `/siphon give [1..20]` | Grants empty Orbs of Siphoning to your main inventory (defaults to `defaultGrantCount`) |
| `/siphon pick <1..N>` | Chat fallback: selects modifier `1..N` in the active Steal or Imbue prompt |
| `/siphon cancel` | Cancels the active Steal or Imbue prompt without consuming any orb |

## Settings

Editable in Waypoint or `data/mods/siphon-orb.json`:

| Setting | Default | Description |
|---|---|---|
| `defaultGrantCount` | `5` | Number of empty Orbs of Siphoning granted by `/siphon give` when no count is given (`1`–`20`) |
| `allowCrossSlotReplacement` | `true` | Allow a stored Prefix to replace a Suffix (or vice versa) when the target item remains within its Prefix/Suffix caps |
| `preserveExactRolledValues` | `true` | Keep the exact integer stat rolls stolen from the source item when imbuing; when `false`, re-rolls values within the modifier's tier range |
| `enableNaturalDrops` | `true` | Register Empty Orbs of Siphoning into LocalExile's natural currency drop pool (`DropDataProvider.Default.RegisterOverlay`) |
| `dropWeight` | `25` | Relative currency pool weight for natural drops (`0.01`–`100000`) |
| `minAreaLevel` | `45` | Minimum area/monster level for natural drops (`1`–`100`) |
| `maxAreaLevel` | `0` | Optional inclusive maximum area/monster level (`0` = unbounded) |
| `sources` | `MonsterKill`, `Container`, `Strongbox`, `BossBonus`, `MapCurrency` | Eligible natural drop sources |
| `monsterRarity` | `Normal`, `Magic`, `Rare`, `Unique`, `Boss` | Eligible monster rarities and boss archetypes |

## Compatibility

Works with LocalExile **0.7.1-beta** or later (uses `ItemCatalog.RegisterOverlay` and `DropDataProvider.Default.RegisterOverlay` runtime overlays with zero SQLite mutation). For custom currency visuals, tooltips, and the native Recombinator-style picker UI, install through Waypoint with LECE **1.2.3** or later enabled.
