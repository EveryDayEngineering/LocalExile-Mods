# 3.26 Mercenaries

Hire permanent Mercenaries of Trarthus on any class or ascendancy. Win an **Exile** duel to keep a particular attribute type out of the next ten natural encounters on that character. All gameplay features work with the stock client through chat.

## Exile a mercenary

Open the encounter and hover **EXILE** below the stock actions to see the mercenary's type, wager and remaining exclusions. Review the confirmation and choose **Start Duel**. In chat, `/merc326 exile` starts the duel immediately.

- Victory excludes the exact type. Exiling **Str/Dex** leaves **Str** and **Dex** eligible. You can have three types exiled at once. At the limit, choose which one to replace. Winning against an already exiled type resets its counter to ten.
- The usual wager and refund rules apply. Losing or leaving forfeits the wager and leaves every exclusion unchanged. Exile awards no hire, temporary recruit, gear or Warrant, even with **Should Recruit** checked.
- Each natural encounter uses one count when it spawns, including encounters forced by the all-zone setting. Areas without an encounter cost nothing. Warrant calls bypass the exclusions and consume no counts. The stock **Rematch** action still awards a Warrant.
- Exclusions are saved in the character's mercenary roster. Disabling the mod pauses exclusion and countdown processing. Re-enabling it resumes them.

## Chat commands

| Command | Effect |
|---|---|
| `/merc326`, `/merc326 status` or `/merc326 help` | Show settings, client status and exiled types with remaining counts. |
| `/merc326 exile` | Wager gold on the current encounter. At three exclusions, the command lists replacement choices before taking a wager. |
| `/merc326 exile replace <attr>` | Choose the active type to remove **on victory**, for example `/merc326 exile replace Str/Dex`. |
| `/merc326 hire [join\|reserve]` | Start a permanent Hire duel. Victory invites the mercenary by default. Use `reserve` to keep them in reserve. |
| `/merc326 equip [1-3]` | Equip the identified unique body armour on your cursor. With an empty cursor, the command accepts a single eligible item in your main or expanded inventory. Specify a slot when you have multiple permanent hires. Change reserve equipment in town or your hideout. |

Type names are `Str`, `Dex`, `Int`, `Str/Dex`, `Str/Int`, `Dex/Int` and `Str/Dex/Int`. Case and slashes are optional. Only the owner can choose an encounter duel.

## Settings

Edit these in Waypoint or in `data/mods/mercenaries326.json`. Saving settings or running `/mod_reload mercenaries326` refreshes the mod and preserves an invited permanent follower during a successful reload. Spawn settings apply to newly generated areas.

| Setting | Default | Effect |
|---|---|---|
| `allowUniqueBodyArmour` | `true` | Allow permanent mercenaries to equip identified unique body armour. Turning this off blocks new placements. Already equipped armour stays equipped and its stats remain active until removed. |
| `spawnInAllZones` | `false` | Force an encounter in eligible campaign combat zones from The Mud Flats onward and in eligible maps. In the campaign the mercenary scales to your level, bounded by the area level and ten levels above it. |
| `scaleMapMercenaryLevelToPlayer` | `false` | Maps normally keep their area level. Enable this to raise a natural encounter to your level when higher, independently of all-zone spawning. |
| `enableNobleBloodDamagePenalty` | `false` | Off removes the 30% less Mercenary and Minion Damage penalty even for a Luminary who allocated Noble Blood. On applies the penalty once to every class. |
| `enableOathOfFealty` | `true` | Link skills cost 50% less and stay attached indefinitely. A linked permanent mercenary's death does not kill you. |
| `enableGoldenGlory` | `true` | Light Radius increases and reductions apply to Link buff effect on your permanent mercenary. |
| `enableLoyalBodyguard` | `true` | The nearest permanent mercenary takes 20% of hit damage before your Life or Energy Shield if their Life is higher. If lower, they recoup 40% of damage taken as Life. |
| `enableBestowedKnighthood` | `true` | Grant permanent mercenaries 50% increased non-curse aura effect and 100% chance to taunt on hit. |
| `enableLegendaryArmsDamageBonus` | `true` | Grant 8% more Mercenary and Minion Damage per equipped unique item. |
| `enableLuminarySmallNodes` | `true` | Grant the five active small passives without duplicating allocated nodes. Together they add 30% Mercenary and Minion Life, 15% Mercenary and Minion Damage, 20% Link Cast Speed and 25% Light Radius. |

All-zone spawning skips The Twilight Strand, non-combat hubs, boss arenas without encounters, Ruthless campaign areas and disabled maps. The Coast and The Tidal Island become eligible on backtracking after reaching The Mud Flats. Guaranteed campaign encounters, Warrants and explicit spawn vetoes retain their existing rules.

## Compatibility and optional client plugin

Version **1.2.0** targets LocalExile **0.7.4-beta** with the mercenary encounter, exile and reload hooks in `38c956d966`. Use a build containing those hooks. The optional client plugin targets Path of Exile 3.29.3c and 3.29.3d with **LECE 1.6.11** or later in the 1.x series, including the encounter panel and action slot in `42806391`. The version number alone does not establish that these upstream changes are present.

LECE adds the Exile control and unlocks the native Hire button. The client declares raw access for the two LECE hook chains that handle Hire visibility and unique body armour placement. Both wait for confirmation from the current server session. Native drag and Ctrl+click require an identified unique body armour and a permanent-only roster. With a temporary recruit present, use `/merc326 equip <slot>` for a permanent hire. Temporary equipment remains locked.
