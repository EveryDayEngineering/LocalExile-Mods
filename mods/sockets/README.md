# Socket Control

Controls the socket count, link groups, and socket colours of **kill-dropped** equipment. Socket counts and link groups can be rolled within a range or pinned to a fixed value, with optional floor-only (`raise`), cap-only (`cap`), or links-only (`links`) modes and rarity filtering.

Changes take effect immediately when enabled or when settings are edited; no server restart is required.

## Settings

| Setting | Default | Description |
|---|---|---|
| `mode` | `replace` | `replace` rolls every drop in the `sockets` range; `raise` only raises drops below the lower bound; `cap` only lowers drops above the upper bound; `links` keeps socket counts and colours untouched and rerolls links |
| `sockets` | `[1, 6]` | Socket count range. Equal endpoints pin a fixed count (`[6, 6]` = 6 sockets, `[4, 4]` = 4 sockets) |
| `linkMode` | `range` | `range` rolls the largest link group in `links`; `retail` uses the game's normal link odds; `full` links all sockets; `none` unlinks all sockets |
| `links` | `[1, 6]` | Size range for the largest linked group (active when `linkMode` is `range`) |
| `rarities` | all four | `normal`, `magic`, `rare`, `unique`; an empty selection applies to all rarities |
| `colours` | `attribute` | `white` rolls all white sockets; `attribute` rolls red/green/blue weighted by the base's requirements |

### Examples

| Goal | Settings |
|---|---|
| Every drop 6-socket, 6-linked | `sockets` = `[6, 6]`, `linkMode` = `full` (or `links` = `[6, 6]`) |
| Random 1–6 sockets and links | `sockets` = `[1, 6]`, `linkMode` = `range`, `links` = `[1, 6]` |
| Raise drops below 4 sockets to a 4-link, leaving drops with 4 or more sockets unchanged | `mode` = `raise`, `sockets` = `[4, 4]`, `links` = `[4, 4]` |
| Cap drops at 3 sockets | `mode` = `cap`, `sockets` = `[1, 3]` |
| Only Uniques roll 6 sockets | `rarities` = `["unique"]`, `sockets` = `[6, 6]` |
| Keep rolled sockets, make every drop fully linked | `mode` = `links`, `linkMode` = `full` |

## Untouched items and limits

- Items without a `Sockets` component (belts, amulets, rings, jewels), resonators, Stygian Vise, fixed one-socket bases, and items that already contain a socketed gem are left untouched.
- The mod skips Abyss and Delve sockets, items with fixed or forbidden socket counts, forced links or special colour rules, and Tabula Rasa.
- Items that cannot have white sockets use attribute-weighted RGB even in white mode. Cap mode leaves a zero-socket drop unchanged.
- Socket counts respect each item class's cap and grid width (at most 3 sockets per column and 2 columns, so 1-wide staves, one-handed weapons, and shields hold at most 3 sockets).
- Only kill drops are modified; vendor stock, quest rewards, gambling, strongboxes, and crafting bench rolls keep their normal behaviour.

## Compatibility

- LocalExile `0.7.1-beta`, `0.7.2-beta`, `0.7.3-beta`, `0.8.0-beta`, `0.9.0-beta` and `0.9.1-beta`.
- No mod dependencies.
- Originally authored by `mingyue8621` in `mingyue8621/LocalExile-Mods`.
