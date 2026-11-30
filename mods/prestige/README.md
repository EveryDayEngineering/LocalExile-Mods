# Prestige

Prestige Rebirth is an opt-in softcore league. Retire an exile with Navali in Karui Shores to start the same character on the Twilight Strand with a new class starter kit. Each retirement earns one rank and a choice of a permanent character bonus or league gold.

Prestige 0.1.2 supports LocalExile 0.7.1-beta. To install a local package, close the game, stop the servers in Waypoint and extract the zip. Open **Waypoint → Mods → ⋮ → Install from folder…** and select the folder containing `mod.json`, `prestige.dll` and `prestige.Client.dll`. Waypoint installs both parts. Start the game through Waypoint.

With LECE 1.3 enabled on game build 3.29.3d, press **C** (keyboard and mouse) to see **Prestige Rank** between the area name and Life. A broad gold highlight moves slowly across the caption, inspired by the Aureate foil on reliquary items. The number stays steady. The line appears only in prestige-enabled leagues. It shows **Prestige Rank 0** before your first retirement and reads your completed retirements from the Book of Lives when you enter an area. Players using the standard client can type `/prestige` to see their rank in chat.

## Play

1. Install Prestige in Waypoint, restart LocalExile, and create a character in **Prestige Rebirth**. The mod runs in leagues that list `prestige`.
2. Beat Act 10 Kitava in this life and reach the rank's required level. Defaults start at 80 and rise by two to 100. Later ranks continue at 100. Campaign Skip's synthetic completion is ineligible.
3. Speak to **Navali** beside the Karui Shores waypoint. Her stock nameplate reads Navali. She introduces herself as the Chronicler in chat. You can also type `/prestige` for the same preview.
4. Bank your possessions, including equipment, flasks, socketed jewels, both weapon sets and backpack items. The preview identifies the first item to put away. Ordinary unmodified class starter supplies and recognized campaign quest items can be surrendered.
5. In town, type `/prestige choose life`, `/prestige choose mana`, `/prestige choose speed`, or `/prestige choose gold`. Review the amount, then speak to Navali again. With chat confirmation enabled, `/prestige confirm` also works in town. `/prestige cancel` withdraws the choice. Traveling or reconnecting requires another choice.
6. Retirement ends your session. Sign in if prompted and select the same character again. It begins at level 1. Use `/prestige history` to read the Book of Lives, newest first. `/prestige history 2` opens its next page.

| Starts over | Carries forward |
|---|---|
| Character level and XP, skill bar, character passives and mastery choices, ascendancy, campaign quests and rewards, Pantheon choices and Kitava penalties | Name, class, cosmetics, banked items, shared gold, Atlas progression, hideout decorations, all discovered campaign waypoints and the Book of Lives |

Waypoints can be used as soon as you reach a waypoint in the new life. Account-wide Labyrinth trial unlocks follow ordinary league rules. Retiring clears your active hideout destination so you start on the beach.

## Rewards and milestones

Each life records the required level, actual level, ascendancy, and reward amount. Retiring at level 94 when the first requirement was 80 records level 94, grants rank 1, and sets the next default requirement to **82**.

| Reward | Starting values |
|---|---|
| Maximum life | +5 per choice, up to five choices |
| Maximum mana | +5 per choice, up to five choices |
| Movement speed | +1% per choice, up to five choices |
| Gold | 5,000 league gold at rank 1, plus 1,000 for each additional rank |

The default budget is ten permanent choices across the three stats. A gold reward leaves that budget available for a later retirement. Earned bonuses belong to the character in a prestige-enabled league. Gold belongs to the league stash.

The Book records eligibility for a future heirloom at rank 5 and a separate milestone on the first retirement whose **requirement** is level 100.

## Configure

Open **Waypoint → My Mods → Prestige** to edit the declared settings. You can also set override values in `data/mods/prestige.json`. Changes affect future retirements. Historical entries and the amount of a previously earned bonus stay as recorded.

| Setting | Effect |
|---|---|
| `baseLevel`, `levelsPerRank`, `levelCap` | First requirement, increase per rank, and maximum requirement |
| `rankLevelOverrides` | Required level at named ranks. Later ranks increase from the most recent override until the cap. Ranks must rise until they reach the cap. |
| `requireKitava`, `allowChatConfirmation` | Require fresh Act 10 completion and allow the final confirmation command in town |
| `rankShimmer` | Show the Aureate foil animation on the character-panel caption. Turn this off for static text and restart the server. |
| `heirloomRank` | First rank eligible for the heirloom milestone |
| `maxBonusPicks` | Total permanent reward choices per character |
| `lifePerPick`, `manaPerPick`, `movementSpeedPerPick` | Amount granted by each future choice |
| `maxLifePicks`, `maxManaPicks`, `maxMovementSpeedPicks` | Per-stat limits on permanent choices |
| `baseGold`, `goldPerRank` | First payout and increase per rank when choosing gold |

For example, this keeps the early ranks two levels apart, then requires 97, 98, 99 and 100 for ranks 9 through 12.

```json
{
  "baseLevel": 80,
  "levelsPerRank": 2,
  "levelCap": 100,
  "rankLevelOverrides": { "9": 97, "10": 98, "11": 99 }
}
```

Credit: evrydayjunglist. The icon depicts a bronze ouroboros around the Book of Lives.
