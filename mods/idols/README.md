# Idols

Legacy of Phrecia's Idols (3.25): items with map modifiers that affect every map you open while they lie in the Idol
inventory, and are not used up. Monsters in maps drop them, the 41 unique ones too, and Faustus gambles them.

- **With the optional LECE client half (`idols.Client.dll`):** unlocks the full **32-cell Phrecia Idol Board** (a 6×6
  grid with the 4 corner cells locked), persisted automatically in `characters.db` inside `MapRelics1` (inventory row
  89). Real Idols move atomically between your inventory and the 32-cell board with hover tooltips showing their real
  modifiers, plus a one-click migration button from the vanilla 4×5 side panel.
- **Vanilla 3.29.3 clients (graceful fallback):** the 3.29.3 clients have the Idols' data but no Idol panel, so vanilla
  clients continue to use the map device's storage grid in the Atlas screen's left side panel (`MapDeviceStorage1`, row
  62, 4×5 = 20 cells). Modifiers and `UniqueMapRelicLimits` apply seamlessly across **both** row 62 and row 89.

It was LocalExile's Legacy module `Idols`. Path of Exile 3.29 has no Idols, so it lives here now. What it does in
detail, and what the client shows: LocalExile's
[Agents/docs/game/idols.md](https://github.com/LocalExile/LocalExile/blob/main/Agents/docs/game/idols.md).

## Turning it on

It is a league's mod (`"leagues": "listed"`): it runs only in the leagues that list it. The Phrecia league of the mod
[phreciaascendancies](../phreciaascendancies/) lists it; install both for Phrecia. For another league, tick **Idols** in
its list in Waypoint's Leagues section, or add it in `data/league-modules.json` of your LocalExile:

```json
{ "Standard": { "add": ["idols"] } }
```

Then restart the servers: they read which leagues list a mod when they start.

A league that listed the old module (`Legacy/Idols` or `Idols`) lists this mod: the id is the same in any case. The
settings below move with it, from `data/modules/Idols.json` to `data/mods/idols.json`, at the first start.

| Setting | Default | |
|---|---|---|
| `enableAtlasTree` | off | off, as in Legacy of Phrecia: Idols replace the Atlas passive tree, which the client hides; on, the tree stays usable beside them |
| `dropRate` | 1 | how many times as often monsters in maps drop Idols; 0 stops them |

## Chat commands & controls

| Command / Keybind | What it does |
|---|---|
| `/idols` | Opens the 32-cell Phrecia Idol Board when LECE is connected; on a vanilla client, prints your placed Idol counts and active map modifier summary |
| `/idols status` | Prints placed Idol counts on both the 32-cell board (row 89) and the 4×5 side panel (row 62), active map modifier summary, and LECE status |
| `/idols migrate` | Moves Idols from the vanilla 4×5 Atlas side panel (row 62) into free valid slots on the 32-cell Idol Board (row 89) |
| `/idols unmigrate` | Moves Idols from the 32-cell Idol Board (row 89) back into the 4×5 Atlas side panel (row 62), as many as fit |
| `Alt+I` / HUD **Idol Board** button | Toggles the 32-cell Phrecia Idol Board (only shown in leagues where `idols` is active) |

## The unique Idols

`sql/updates/world/` adds the 41 unique Idols to the world database, marked so they never drop as ordinary uniques:
only this mod drops them. The file is LocalExile's own, moved here unchanged. A database that already has it from
LocalExile does not run it again: the updater knows the file by its text and only renames its record.

Unique Idol limits (`UniqueMapRelicLimits`) are enforced across both row 62 and row 89 combined.

## LocalExile versions

Needs a LocalExile with league mods ([LocalExile #1588](https://github.com/LocalExile/LocalExile/pull/1588)): works with
LocalExile v0.7.0-beta and v0.7.1-beta (1.0.0: v0.6.1-beta). The optional LECE client half requires
`LocalExile.Client.Sdk` `>=1.2.3 <2.0.0` (3.29.3c / 3.29.3d). While a LocalExile still has the Legacy module, that
module runs and this mod waits ("LocalExile has a module of that id").

`tests/` holds its tests from LocalExile; they need LocalExile's test project and do not run here yet.
