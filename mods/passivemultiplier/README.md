# Passive Multiplier

Separate multipliers for every source of passive points:

- **Passive skill tree:** character levels and quest/generic Books of Skill.
- **Ascendancy (Labyrinth):** the four Labyrinth ascendancy awards.
- **Atlas tree:** normal/unique/Nightmare map bonus objectives, Maven invitations, and pinnacle/memory Atlas Books of Skill.
- **Wildwood ascendancy:** the Wildwood descendancy layer's points (Primalist, Warden of the Maji, Warlock of the Mists).
- **Genesis Tree:** Breach quest and gift points for all four sub-trees, including their unlock caps.

| Setting | Default | |
|---|---|---|
| `passive` | 2 | passive skill points from levels and Books of Skill (1 to 100; 1 keeps the live values) |
| `ascendancy` | 2 | Labyrinth ascendancy points (1 to 100) |
| `atlas` | 2 | all Atlas passive point sources (1 to 100) |
| `wildwood` | 2 | Wildwood descendancy points (1 to 100) |
| `genesis` | 2 | Genesis Tree points and caps (1 to 100) |

Each multiplier applies independently to all players in every league. Existing online characters are refreshed when the mod loads or reloads; new characters and later point gains use the current multipliers immediately. Existing saved Atlas points are raised to the multiplied earned total, never lowered.

No chat commands. Hot reload updates the hooks and the online passive trees, Atlas points and Genesis Tree state; unloading restores the live hooks and level points.

Requires LocalExile PR #2386 (`DescendancyCatalog.BonusPointsHook`) for the Wildwood multiplier; listed against the latest release, 0.8.0-beta, for now.
