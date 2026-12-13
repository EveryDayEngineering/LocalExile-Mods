# Orb of Siphoning: where the code comes from

This page draws the line between the original Orb of Siphoning and Forbidden Crafting's fork of it.

## 1. The original (upstream)

- Project: **Orb of Siphoning** (`siphon-orb`), a LocalExile mod.
- Author: **mrnamwen** (Liam Newman); the LocalExile maintainers later moved the folder and raised its version (no change
  to how it works).
- Repository: https://github.com/LocalExile/LocalExile-Mods, `mods/siphon-orb`.
- Version and commit used: **1.1.0**, `cd5366cec86cfe9493ff1b17b8d63557a1f07a2b`.
- License: Apache License 2.0 (repository `LICENSE`; no NOTICE file, no file headers).

## 2. Our changes before the integration: siphon-orb 1.1.1 (Gerden)

Kept by the author as a patch on 1.1.0 (not part of the
mod). The installed 1.1.1 was built from exactly that.

- `SiphonPicker.ui`: the picker window opens on the 3.29.3 client.
- Client: the window is closed on leaving an area and forgotten on a disconnect; each use loads a fresh one (no crash
  after an area change or relog).
- Server: a use of the orbs is always claimed, even when the handler fails (otherwise the client action the orb borrows,
  `remove_random_mod`, could run on the target); `[siphon-orb]` log lines; the chat list of choices always shown.

## 3. What Forbidden Crafting took, and what it changed

| Forbidden Crafting file | From (siphon-orb) | Changes by Gerden |
|---|---|---|
| `Server/PickerBridge.cs` | `Server/NativeBridgeProtocol.cs` (1.1.1) | this mod's channel and messages (0.5.x) |
| `Client/ForbiddenCraftingClientMod.cs` | `Client/SiphonClientMod.cs` (1.1.1) | one window for all siphoning orbs, modes, texts; no table rows or icons in code |
| `client-assets/Metadata/UI/Mods/forbiddencrafting/ImplicitPicker.ui` | `SiphonPicker.ui` (1.1.1) | window id, texts |
| `ForbiddenCraftingContract.cs` | `SiphonContract.cs` | the message shapes only, for this mod |
| `Server/SiphonSessions.cs` | `Server/SiphonOrbMod.cs` (use packets, choice in chat, picker flow) | rewritten: shared sessions for three orbs, one save transaction, a choice is checked against the item at the pick, the choice ends on any area change |
| `Server/Inventory.cs` | `Server/SiphonAffixService.cs` (locate, consume, change, diffs, atomic save) | rewritten for this mod |
| `Server/ModText.cs` | `Server/SiphonAffixService.cs` (modifier text formatting; the item's name, `ResolveDisplayName`, 0.5.21) | none (both as they are) |
| `Server/StandardSiphoning.cs` (0.5.13) | `Server/SiphonAffixService.cs` (caps, item inspection, mod groups, replace checks, re-roll) | rules only, see below |
| `Server/Currencies.cs` (Siphon rows, 0.5.13) | `SiphonContract.cs` (ids, visuals, stack, action) | stack and action as they are; this mod's own ids, names and visuals (`ForbiddenCraftingSiphonIdentity.cs`), so it lives beside siphon-orb |
| `client-assets/patches/forbiddencrafting.datpatch.json` (`siphon_orb_*` rows) | `client-assets/patches/siphon-orb.datpatch.json` | this mod's ids, names, visual ids and HASH16 keys (0xFC16, 0xFC17) |
| `client-assets/Metadata/Items/Currency/Mods/forbiddencrafting/*ForbiddenOrbOfSiphoning.it` | `Metadata/Items/Currency/Mods/siphon-orb/*.it` | this mod's paths |
| `client-assets/Art/2DItems/Currency/Mods/forbiddencrafting/SiphonOrb*.dds(.header)` | 0.5.13–0.5.14: built by `Client/SiphonOrbIconAssets.cs` | replaced in 0.5.15 by Forbidden Crafting's own icons (docs/PROVENANCE.md) |
| `settings.json` (`enableSiphon`, `siphon*`) | `settings.json`, `Server/SiphonSettings.cs` | same choices and defaults under this mod's names; `defaultGrantCount` dropped |

Not taken: the client's table declarations
with fixed row numbers and its icon builder, the `/siphon` command.

### Behaviour changes of the Orb of Siphoning in Forbidden Crafting (0.5.13)
1. Modifiers implanted by the Orb of Unique Siphoning (generation type 3) are neither offered nor replaced.
2. A choice is carried out only when the chosen modifier is still on the item with the same values; otherwise nothing
   is spent (the original took whatever was at the chosen position).
3. A waiting choice ends on any area change, not only on a disconnect.
4. Chat: `/fc pick`, `/fc cancel`, `/fc give siphon` instead of `/siphon …`.
Everything else (targets, caps, cross-slot, groups, exact or re-rolled values, drops) is the original's.

## 4. From here on

Forbidden Crafting develops its Orb of Siphoning on its own. It does not load, read or need the original mod, and
upstream changes do not reach it. An upstream fix worth having is to be read and brought over by hand, and listed here.
