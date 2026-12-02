# Death Recap

A Path of Exile 2–style **Death Summary** panel for Path of Exile 1, by **shefskii**.

When you die, Death Recap records the last 10 seconds of incoming monster hits, damage over time (Bleeding, Poison, Ignite, Corrupted Blood, Decay, and ground/degen effects), and active ailments/debuffs, then displays a PoE-themed Death Summary window (with LECE) and prints a summary to chat (`/recap` fallback without LECE).

## Features

- **Death-screen skull button & `Alt+D` toggle:** Opens the Death Summary window right under the Resurrect panel (rebindable in LECE keybinds as *Toggle Death Recap*).
- **Damage Taken by type:** Physical, Fire, Cold, Lightning, and Chaos bars showing taken vs. mitigated hit damage, paired with each type's DoT total (`DoT` indicator + hover breakdown by source).
- **Numbered, scrollable Attackers list:** Every monster that hit you in the last 10 seconds, ranked by damage dealt with hit counts, damage-type splits, hover tooltips, mouse-wheel scrolling, and a PoE-orange scrollbar when more than 4 attackers landed hits.
- **All ailments & debuffs:** Elemental ailments (Ignite, Chill, Freeze, Shock), alternate ailments (Scorch, Brittle, Sap), damaging ailments/DoTs (Bleeding, Poison, Corrupted Blood, Decay), and combat/ground/curse debuffs (Crushed, Maimed, Hindered, Blinded, Intimidated, Unnerved, Withered, Covered in Ash/Frost, Fire/Cold/Lightning Exposure, Curses/Marks, and hostile grounds) with percentages, stack counts, colored damage-type tooltips, and a scrollable icon strip.
- **Zero extra downloads or custom assets:** Uses only built-in PoE1 (3.29.3c/3.29.3d) UI sprites and the two small mod DLLs.
- **Graceful fallback:** Works without LECE via `/recap` in chat.

## Chat Commands

| Command | Description |
|---|---|
| `/recap` | Prints your last death summary in chat (and reopens the panel if LECE is active) |

## Controls (LECE)

| Input | Action |
|---|---|
| Death-screen skull button / `Alt+D` | Toggle Death Summary panel |
| Mouse wheel / scrollbar click | Scroll Attackers or Debuffs when the list overflows |
| Hover any row or debuff icon | View detailed breakdown tooltip |
| `Alt+Shift+D` | Toggle cursor-check debug readout in the footer |

## Requirements

- **LocalExile:** Uses the `MonsterHitTaken`, `PlayerDamageOverTime`, and active player debuff hooks merged in [LocalExile/LocalExile#1861](https://github.com/LocalExile/LocalExile/pull/1861) (`GameEvents.MonsterHitTaken`, `GameEvents.PlayerDamageOverTime`, and active player debuff read-only queries).
- **LECE (optional):** Client SDK `>= 1.2.3 < 2.0.0` on 3.29.3c / 3.29.3d for the native HUD panel; without LECE, `/recap` works in chat.
