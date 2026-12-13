# Fast Campaign

A faster campaign: more experience from kills, extra movement speed, and `/fast`, which lists shortcuts provided by the optional `gm-commands` mod (waypoints, area travel, level). Its chat lines are in English, Simplified or Traditional Chinese.

| Command | Does |
|---|---|
| `/fast` | its settings, and the commands that skip ahead |
| `/fast_xp <1-100>` | sets the kill experience multiplier (saved) |
| `/fast_speed <0-300>` | sets the extra movement speed in the current area and saves it for subsequent areas |
| `/fast_lang <en \| zh-Hans \| zh-Hant>` | sets the language of its chat lines (saved) |

| Setting | Default | |
|---|---|---|
| `experience` | 5 | kill experience multiplier (1 to 100) |
| `speed` | 50 | extra movement speed, % (0 to 300) |
| `language` | en | `en`, `zh-Hans` or `zh-Hant` |

The settings apply to all players in every league. Anyone can read `/fast`. Only a loopback connection on the server machine can change the settings in chat.

Off by default: `/mod_enable fastcampaign` in game, or Waypoint's Mods section.

Movement speed changes from chat or Waypoint take effect on the next active game frame. Setting the bonus to `0` or disabling Fast Campaign removes its movement speed bonus.

## Compatibility

Fast Campaign 1.2.2 targets LocalExile 0.6.0-beta, 0.6.1-beta and 0.7.0-beta through 0.7.3-beta.
