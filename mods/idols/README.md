# Idols

Legacy of Phrecia's Idols (3.25): items with map modifiers that affect every map you open while they lie in the Idol
inventory, and are not used up. Monsters in maps drop them, the 41 unique ones too, and Faustus gambles them.

- **With the optional LECE client half (`idols.Client.dll`):** unlocks the full **32-cell Phrecia Idol Board** (a 6×6
  grid with the 4 corner cells locked), persisted automatically in `characters.db` inside `MapRelics1` (inventory row
  89). Real Idols move atomically between your inventory and the 32-cell board with hover tooltips showing their real
  modifiers. The board offers a migration button when the 4×5 side panel contains Idols.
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
| `/idols clear` | Returns as many placed Idols as fit in your main Inventory. Any that do not fit stay on the board. |
| `Alt+I` / **Idol Board** icon or HUD menu entry | Toggles the board in leagues with Idols enabled. LECE lets you rebind the shortcut. |

### Using the board

The board docks on the left alongside your Inventory. Close Stash, trade and vendor panels first. If Inventory
doesn't open automatically, press **I**. On a narrow screen, close Inventory to inspect the board separately.

- Click an Idol in your main Inventory or on the board, then click its destination. You can also drag and drop.
  The square you grabbed stays under the pointer. Green means the whole Idol fits. Red gives a reason it cannot go there.
- **Ctrl-click** an Idol for the first available space on the other side. **Right-click** a placed Idol to return it.
  Drop it on a particular free Inventory cell to choose the destination.
- **Right-click** while holding an Idol or press **Escape** to cancel. Moving a placed Idol directly between slots
  works even with a full Inventory. Occupied cells and the four locked corners cannot receive drops.
- Hover a placed Idol to inspect its rolls. Use the mouse wheel over **Active Modifiers** or **Page Up / Page Down**
  to see all effects from identified Idols on the board and in the Atlas side panel.
- If you install the client half during play, the HUD menu entry appears the next time the game builds the HUD.
  The icon and shortcut work once the board has synced.

## The unique Idols

`sql/updates/world/` adds the 41 unique Idols to the world database, marked so they never drop as ordinary uniques:
only this mod drops them. The file is LocalExile's own, moved here unchanged. A database that already has it from
LocalExile does not run it again: the updater knows the file by its text and only renames its record.

Unique Idol limits (`UniqueMapRelicLimits`) are enforced across both row 62 and row 89 combined.

## LocalExile versions

Idols 1.3.4 targets LocalExile `0.7.3-beta`, `0.8.0-beta`, `0.9.0-beta` and `0.9.1-beta`. Its map modifier handling uses
`MapMods.ExplicitModKinds`, added in `0.7.3-beta`. For `0.7.0-beta`, `0.7.1-beta` or `0.7.2-beta`, use Idols 1.2.0.
The optional board requires matching Idols 1.3.0 client and server halves and LECE `>=1.7.0 <2.0.0`
for Path of Exile 3.29.3c or 3.29.3d. If LocalExile still has the Legacy module, that module takes precedence.

`tests/` holds its tests from LocalExile; they need LocalExile's test project and do not run here yet.
