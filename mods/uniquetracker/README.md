# Unique Collection Tracker

Highlights dropped unique items that are missing from your Unique Stash Tab using native ground beam effects, invisible minimap icons, and chat alerts — without modifying your loot filters or the dropped items themselves.

Supports both English and Chinese (`auto`, `en`, `zh`) for chat alerts and commands, with bilingual English/Chinese labels in `settings.json`.

Works with LocalExile **0.8.0-beta**, **0.9.0-beta** and **0.9.1-beta**.

## Features

- **Ground Beam (`beam`)**: Spawns a persistent native client filter beam (11 colors) at the drop location and removes it immediately when the item is picked up. Does not require any loot filter edits.
- **Minimap Icon (`minimapIcon`)**: Spawns an invisible, non-blocking, non-targetable marker with any of the 396 native `LootFilter*` minimap icons (11 colors × 12 shapes × 3 sizes) and hides/removes it when picked up.
- **Chat Alert (`chat`)**: Announces unowned unique drops in chat, with an option to reveal the unique item's name while unidentified or only show its base type.
- **Ownership Scope (`collection`)**: Checks only your Unique Stash Tab(s) by default; optionally check all visible stash tabs and/or items currently carried in your character inventory.
- **Independently Toggleable**: Beam, minimap icon, and chat alert can each be enabled or disabled in any combination.

## Commands

| Command | Description |
|---|---|
| `/uniques` | Show your Unique Stash collection progress (`collected / total`, percentage) and active tracker settings. |
| `/uniques test` | Spawn an 8-second preview of your configured beam, minimap icon, and chat alert at your feet. |

## Settings

| Setting | Default | Description |
|---|---|---|
| `language` | `auto` | Chat & command language: `auto` (detects Chinese locale / extracted Chinese client files), `zh`, or `en`. |
| `beam.enabled` | `true` | Enable or disable ground beam effects on unowned unique drops. |
| `beam.color` | `Cyan` | Beam color (`Cyan`, `Red`, `Green`, `Blue`, `White`, `Brown`, `Yellow`, `Grey`, `Orange`, `Pink`, `Purple`). |
| `minimapIcon.enabled` | `true` | Enable or disable minimap/overlay map icons on unowned unique drops. |
| `minimapIcon.color` | `Cyan` | Icon color (same 11 colors as `beam.color`). |
| `minimapIcon.shape` | `Star` | Icon shape (`Star`, `Circle`, `Diamond`, `Hexagon`, `Square`, `Triangle`, `Cross`, `Moon`, `Raindrop`, `Kite`, `Pentagon`, `UpsideDownHouse`). |
| `minimapIcon.size` | `Large` | Icon size (`Large`, `Medium`, `Small`). |
| `chat.enabled` | `true` | Enable or disable chat alerts when an unowned unique drops. |
| `chat.revealName` | `true` | Reveal the unique's name even while unidentified; turn off to display only the base type. |
| `collection.checkAllStashTabs` | `false` | Off: only check Unique Stash Tab(s). On: check all visible stash tabs in the league. |
| `collection.checkInventory` | `false` | When enabled, uniques currently in your character inventory are also treated as owned. |

---

## 中文说明

自动识别地图中掉落的“传奇仓库页尚未收集”的传奇装备，无需修改过滤器，也不会改动装备本身任何属性：
- **地面光柱 / 小地图图标 / 聊天播报**三项均可自由独立开关与组合，光柱和图标在装备拾取后自动清除。
- 默认仅检查**传奇仓库页**，可选开启“检查全部仓库页”与“包含当前角色背包”。
- 游戏内输入 `/uniques` 查看收集进度与状态，输入 `/uniques test` 在脚下预览当前样式（8 秒后自动消失）。
