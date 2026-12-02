# Death Recap

A Path of Exile 2–style **Death Summary** panel for Path of Exile 1, by **shefskii**.

When you die, Death Recap summarizes monster hits and damage over time from the last 10 seconds in your current area. It shows damage by type and lists the ailments and debuffs active at the latest damage snapshot. Open the summary with the death-screen button or read it in chat with /recap.

## Features

- **Death-screen skull button & `Alt+D` toggle:** Opens the Death Summary window right under the Resurrect panel (rebindable in LECE keybinds as *Toggle Death Recap*).
- **Damage Taken by type:** Physical, Fire, Cold, Lightning, and Chaos bars showing taken vs. mitigated hit damage, paired with each type's DoT total (shown in the row and its tooltip).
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

- **LocalExile 0.7.2-beta:** Uses [LocalExile/LocalExile#1861](https://github.com/LocalExile/LocalExile/pull/1861) (`GameEvents.MonsterHitTaken`, `GameEvents.PlayerDamageOverTime`, and active player debuff read-only queries).
- **LECE (optional):** Client SDK `>= 1.2.3 < 2.0.0` on 3.29.3c / 3.29.3d for the native HUD panel; without LECE, `/recap` works in chat.
