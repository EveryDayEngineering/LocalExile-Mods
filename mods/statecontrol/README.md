# State Control

> **Needs:** LocalExile 0.7.0-beta or newer (LocalExile #1170, #1172, `SetLevelAsync`, and `SetQuestFlagsAsync`).  
> **Works with:** Works on its own.

Chat commands for testing and practice: keep a character and the stash as they are, change anything, and put them back.
Also: fill the stash's special tabs with everything they hold, add and remove tabs of any kind, empty the stash, and make
a level 100 character of every ascendancy. (It was called Save States; the states it kept then still load.)

Every command starts with `/scon`, State Control's own short prefix, so it does not clash with LocalExile's built-in `/state` or another mod's commands. A save has a name: one
word of letters, digits, `_` and `-`. Without a name the save is called `default`. Saving under a name that is taken
replaces that save.

| Command | Does |
|---|---|
| `/scon save_character [name]` | Keeps the character you are playing as it is now under that name: level and experience, passives, every item it carries or wears, quests, waypoints. |
| `/scon load_character [name]` | Puts the character saved under that name back as it was. If it is the one you are playing you return to the character selection; one that is in game on another client is left alone. |
| `/scon saveall_characters [name]` | Keeps every character of the account as it is now, as one set under that name. |
| `/scon loadall_characters [name]` | Puts every character of that set back. You return to the character selection if yours is among them. |
| `/scon save_stash [name]` | Keeps every tab of this league's stash as it is now under that name. |
| `/scon load_stash [name]` | Puts the stash saved under that name back. |
| `/scon level <1-100>` | Sets this character's level. Its passive points follow: going up gives them, going down takes back the last passives allocated beyond the new total. |
| `/scon pantheon` | Unlocks every Pantheon god with all its upgrades. |
| `/scon rename_character <new name>` | Renames the character you play (3 to 23 letters, digits, `_` or `-`). You return to character selection, where it has its new name. Other mods' notes kept under the old name (Body Auras' picks) do not follow. |
| `/scon undo_stash` | Puts the stash back as it was before the last `load_stash`, `clear_stash`, `remove_tab` or `organise_stash`. |
| `/scon list` | The names of what is saved: characters, sets of characters and stashes. |
| `/scon delete character \| set \| stash <name>` | Forgets one save. |
| `/scon clear_stash confirm` | Empties every tab of this league's stash. The tabs themselves and the gold stay. |
| `/scon fill_stash [amount]` | Fills each special tab with what it holds: `amount` (the `fillAmount` setting without it) in each slot of the Currency, Fragment, Essence, Divination, Delve, Blight and Delirium tabs, and one of each flask in its tab. Uniques go into the unique tab as they roll, and into two unique tabs it adds, `Unique worst rolls` and `Unique best rolls`, with every value at its worst or its best: the best is the highest number, or the lowest where less is better (damage taken, costs, requirements), as gm-commands' `/item_max` has it. Gems go into eight gem tabs it adds, named for what is in them: `Red gems`, `Red gems 20/20` (level 20, 20% quality), and the same for green, blue and white. What is already there stays. The Map, Breach and Ultimatum tabs are left alone: LocalExile does not show items in them yet. |
| `/scon add_tab <type> [count] [name]` | Adds stash tabs of any kind to this league's stash: `normal`, `premium`, `quad`, `currency`, `map`, `fragment`, `essence`, `divination`, `unique`, `delve`, `blight`, `ultimatum`, `delirium`, `flask`, `gem`, `breach`; 1 to 50 at a time, named `name` (or the kind) with a number when there are several. `/scon add_tab list` shows the kinds. Folders are made in the stash itself: a tab's settings, Folder, Create New Folder. |
| `/scon organise_stash confirm` | A clean stash in nine folders: Dump (3 quads), Armour, Weapons, Jewellery, Uniques (`Unique Copies` quad for spares), Currency & Crafting, Mapping, Gems, Flasks & Cards, and Projects (3 quads, 4 premium tabs). Every tab is named and coloured by its folder (folders have no colour of their own) and special tabs get their native stash affinities (pair with `stashqol`'s configurable custom affinities if desired for gear tabs). Special tabs are kept with what is in them; the items of your normal, premium and quad tabs go into the Dump tabs. `fresh` (`/scon organise_stash fresh confirm`) removes everything first, items too. `/scon undo_stash` puts the old stash back. `organize_stash` works too. |
| `/scon remove_tab <name>` | Removes the tabs of that name, with what is in them. A Map or Unique tab's pages go with it; a folder's tabs move out of it. `/scon undo_stash` puts them back. |
| `/scon remove_tab all confirm` | Removes every tab of this league's stash, with what is in them, and leaves one empty premium tab named `Stash`. `/scon undo_stash` puts them back. |
| `/scon make_characters [campaign]` | Makes one level 100 character of each ascendancy on the account (21, so the account needs that many free places), named `<Ascendancy>_100`, with its class's start items, the passive points of the campaign's quests and all eight ascendancy points to spend. With `campaign` they stand at the end of the story instead: the quest flags of the game's own epilogue start state, every waypoint, in Karui Shores. |

A state is kept in the save database, beside the saves, so it lasts across restarts. A loaded stash puts back only its
tabs and their items: the league's gold, its quest flags (the trials every character shares) and other mods' data stay as
they are now. The stash's change shows at once. What was saved before saves had names loads as `default`.

**Loading the character you play.** A character in game cannot be written over: its connection saves once more when it
ends. Loading it therefore ends the connection, and the state goes in after that last save, at LocalExile's
`CharacterAtRest` event, before you select the character again. When that last save fails, or the connection takes more
than two minutes to end, the character is left as it is and the log says so: load it again.

## Settings

| Setting | Default | Does |
|---|---|---|
| `fillAmount` | 1000 | How many of each item `/scon fill_stash` puts in a slot. |
| `questPassivePoints` | 24 | The passive points `/scon make_characters` gives for the campaign's quests (22 from quests, 2 for killing the bandits). |

Works with LocalExile 0.7.0-beta and later (the player and stat-id core, `SetLevelAsync`, and `SetQuestFlagsAsync`). It uses the `CharacterAtRest` event
([#1172](https://github.com/LocalExile/LocalExile/pull/1172)) and stash tab removal
([#1170](https://github.com/LocalExile/LocalExile/pull/1170)), both in LocalExile's main.
