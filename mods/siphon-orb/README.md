# Orb of Siphoning

Adds two custom crafting currencies — **Orb of Siphoning** and **Charged Orb of Siphoning** — with a native Recombinator-style modifier picker UI so you can steal a chosen explicit modifier from one Magic or Rare item and imbue it onto another.

## How it works

1. Obtain empty **Orbs of Siphoning** from natural world currency drops (configurable in `settings.json`, starting at area level 45 by default) or with `/siphon give [1..20]`. Natural drops and `/siphon give` are gated so Siphon Orbs only drop or spawn when connected with the required LECE `siphon-orb` client plugin.
2. **Right-click Orb of Siphoning → Left-click** an uncorrupted, unmirrored, identified Magic or Rare item in your backpack, unlocked expanded inventory or an open, permitted stash tab.
3. The native Recombinator-style **`SiphonPicker.ui`** modal opens cleanly to the left of your Inventory (keeping the source item unobstructed) and lists every explicit modifier on the item with true affix tiers and formatted Path of Exile stat text. Nothing is pre-selected — pick an eligible modifier, review the consequence and orb cost preview, and click **Siphon Modifier** (or press **Escape** / **Cancel** to abort without spending an orb). The server atomically removes that modifier from the source item (clearing any Hinekora's Lock foreseeing state), consumes 1 empty orb, and places a persistent **Charged Orb of Siphoning** (`stack size = 1`) into your main inventory showing the stolen modifier on its native hover tooltip.
4. **Right-click Charged Orb of Siphoning → Left-click** a compatible Magic or Rare item. **`SiphonPicker.ui`** opens in **Imbue** mode displaying the stored modifier above the destination item's explicit modifiers, automatically locking fractured modifiers, overlapping modifier families, and slots that would exceed the item's Prefix/Suffix caps. By default, imbuing requires the stored modifier to be compatible with the destination item's class/domain/tags (configurable via `allowCrossClassImbue`). Pick a compatible modifier and click **Replace Modifier** to imbue the modifier and consume the Charged Orb.
5. **Shift-repeat:** Holding **Shift** while applying an **Empty Orb of Siphoning** searches for the next eligible Empty Orb stack (same open non-public stash tab, then carried inventory, then other open non-public stash tabs). Shift-repeat is intentionally disabled for **Charged Orbs of Siphoning** because each Charged Orb stores a unique modifier — right-click the specific Charged Orb you intend to apply.

If the native picker cannot open, the current item's numbered modifiers appear in chat. Use `/siphon pick <number>` to **commit** an eligible choice immediately or `/siphon cancel` to abort. Locked rows keep their numbers. Opening another item replaces the previous selection. After a failed native mount, further offers use chat until the HUD changes or you reconnect. To avoid even the first mount on affected clients, add character names to `chatCharacters` in the mod settings. This applies to both steal and imbue and still requires the client plugin.

### Crafting restrictions

Only explicit prefixes and suffixes can be moved. Fractured, still-veiled and protected modifiers are locked. Synthesised implicits stay on the base. Previously siphoned items can be used again if an eligible modifier remains. The result must respect modifier groups, prefix and suffix limits, crafted modifier limits and item level requirements. Enabling `allowCrossClassImbue` bypasses the normal class, domain and tag checks, including influence requirements.

Moving or changing either item, including the orb stack, invalidates the selection. Reopen the picker after a change. The server checks both items again before saving the craft and currency changes together.

## LECE Client Plugin & Composable `.datpatch.json`

This is a **dual-side mod requiring LECE** (`nativeClient.required: true`, `sdkVersionRange: ">=1.6.11 <2.0.0"`, zero `rawAccess` required):

- `client-assets/patches/siphon-orb.datpatch.json` appends `ItemVisualIdentity`, `BaseItemTypes`, and `CurrencyItems` rows cleanly via Waypoint's `DatPatchMerger` without overwriting any stock currency row and composes alongside other `.datpatch.json` mods using dynamic runtime row resolution (`IContentRegistry.TryResolveRow`).
- `client-assets/Metadata/Items/Currency/Mods/siphon-orb/*.it` and `client-assets/Metadata/UI/Mods/siphon-orb/SiphonPicker.ui` supply the item definitions and native 1120×1120 VU Recombinator-style modifier picker window.
- `siphon-orb.Client.dll` builds the 78×78 PoE 3.29 DX10 RGBA8 `.dds` + `.dds.header` icons for both orbs in pure C# at load time (via `IFileOverlayService.RegisterVirtualFile`) and drives `SiphonPicker.ui` over `HostRuleset 0xA0` (`channel: "siphon-orb"`), coordinated through the shared `GatewayBridgeBus` so `/mod_reload siphon-orb` preserves live client readiness.

## Uninstalling Safely

> [!WARNING]
> **Empty and Charged Orbs of Siphoning are saved in your character and stash databases using custom item type hashes registered while `siphon-orb` is enabled.** Disabling or removing `siphon-orb` while any character or stash tab still contains Siphon Orbs can cause LocalExile to fail loading that save with `UnknownSavedItemException`.

Before disabling or uninstalling `siphon-orb`, run the built-in cleanup command on every character/league that holds Siphon Orbs:

1. `/siphon purge` (or `/siphon uninstall-purge`) — scans your character inventories and accessible league stashes (personal, merchant, and permitted guild stash) and reports how many Empty and Charged Orbs will be deleted.
2. `/siphon purge confirm` — confirms the scan within 30 seconds. If the set of orbs or any stack changed, scan again. Release reserved items before purging. Use `/siphon cancel` to abort.
3. Repeat on any other characters carrying Siphon Orbs in their personal inventories, then disable or remove the mod cleanly.

## Chat commands

| Command | What it does |
|---|---|
| `/siphon` or `/siphon help` | Shows Orb of Siphoning usage instructions |
| `/siphon give [1..20]` | Grants empty Orbs of Siphoning to your main inventory (defaults to `defaultGrantCount`; requires the LECE client plugin) |
| `/siphon pick <1..N>` | Selects modifier `1..N` in the active Steal or Imbue prompt |
| `/siphon cancel` | Cancels an active Steal/Imbue prompt or pending purge confirmation without consuming or deleting anything |
| `/siphon purge` / `/siphon uninstall-purge` | Scans character inventories and accessible stashes for Siphon Orbs and arms a 30-second deletion confirmation |
| `/siphon purge confirm` | Permanently removes all Empty and Charged Orbs of Siphoning from the character and accessible league stashes so the mod can be safely disabled |

## Settings

Editable in Waypoint or `data/mods/siphon-orb.json`:

| Setting | Default | Description |
|---|---|---|
| `defaultGrantCount` | `5` | Number of empty Orbs of Siphoning granted by `/siphon give` when no count is given (`1`–`20`) |
| `allowCrossSlotReplacement` | `true` | Allow a stored Prefix to replace a Suffix (or vice versa) when the target item remains within its Prefix/Suffix caps |
| `allowCrossClassImbue` | `false` | Allow imbuing a stored modifier onto an item class/domain/tag set where that modifier cannot normally roll (`false` restricts imbuing to compatible item classes and domains) |
| `preserveExactRolledValues` | `true` | Keep the exact integer stat rolls stolen from the source item when imbuing; when `false`, re-rolls values within the modifier's tier range |
| `enableNaturalDrops` | `true` | Register Empty Orbs of Siphoning into LocalExile's natural currency drop pool (`DropDataProvider.Default.RegisterOverlay`) |
| `dropWeight` | `25` | Relative currency pool weight for natural drops (`0.01`–`100000`) |
| `minAreaLevel` | `45` | Minimum area/monster level for natural drops (`1`–`100`) |
| `maxAreaLevel` | `0` | Optional inclusive maximum area/monster level (`0` = unbounded) |
| `sources` | `MonsterKill`, `Container`, `Strongbox`, `BossBonus`, `MapCurrency` | Eligible natural drop sources |
| `monsterRarity` | `Normal`, `Magic`, `Rare`, `Unique`, `Boss` | Eligible monster rarities and boss archetypes |

## Compatibility

Targets LocalExile **0.8.0-beta**, **0.9.0-beta** and **0.9.1-beta** and requires **LECE 1.8.0 or newer in the 1.x series** through Waypoint. The release build compiles against the SDK 1.5.0 package available in the release workflow. The runtime requirement covers the native UI, bridge, and pre-area merged-content handshake features used by the mod.

If a charged orb caused a Buffer Underflow on area entry, restart the Gateway once after updating the server mod. A hot reload updates the catalog, but the Gateway can still hold previously loaded stash items with the old component list. The stored modifiers stay in the save.
