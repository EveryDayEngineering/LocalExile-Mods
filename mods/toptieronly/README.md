# Top Tier Only (`toptieronly`)

Forces newly rolled explicit modifiers on Magic and Rare items to select the highest modifier tier allowed by the item's Item Level (`Level <= ItemLevel`), grants independent perfect numeric rolls for Currency Crafting, Ground Loot, the Crafting Bench, Uniques, Implicits, and Sacred Orb / Ground Base Item Defence Percentile, and excludes Maps by default.

## Compatibility

- **LocalExile:** `0.7.3-beta`
- **Dependency:** Game (for league-specific item, tier and unique data)
- **Leagues:** All (`"leagues": "all"`)
- **Hot Reload:** Supported (`/mod_reload toptieronly`, `/mod_disable toptieronly`)

### Interactions with other mods

Top Tier Only leaves Forbidden Crafting's Orb of Empowerment result untouched. When a drop, transfer or craft produces a modifier with a value outside its roll range, the entire modifier keeps its tier and values. Other modifiers are processed as usual. An explicit reroll such as a Divine Orb can still replace an empowered roll.

## Features

- **Mod Base**
  - **Status:** Master switch for the entire mod.
  - **Using Currency - Top Item Tier Only:** Whenever currency orbs (Transmutation, Alteration, Augmentation, Alchemy, Regal, Chaos, Exalted, etc.) roll new explicit modifiers on Magic or Rare items, each newly rolled modifier is promoted to the highest tier available in its modifier family for the item's current Item Level. Fractured and pre-existing preserved modifiers remain untouched.
  - **On Drop Ground Loot - Top Item Tier Only:** Upgrades explicit modifiers on Magic and Rare items dropped on the ground to the highest tier allowed by the item's Item Level.
- **Max Rolls**
  - **Currency:** Maximizes numeric stat values within the rolled tier on Magic and Rare items during currency crafting.
  - **On Drop Ground Loot:** Maximizes numeric stat values on Magic and Rare items dropped on the ground (works independently of tier promotion).
  - **Crafting Bench:** Maximizes numeric values on modifiers applied via the Crafting Bench.
  - **Unique:** Maximizes numeric values on Unique item explicit modifiers when rolled with currency (e.g. Divine Orb) or dropped.
  - **Implicit:** Maximizes newly rolled numeric values on Implicit modifiers (base implicits, Vaal corrupted implicits, Synthesis implicits, etc.).
  - **Base Item Percentile:** Maximizes the base defence percentile roll (Armour, Evasion, Energy Shield, Ward) when using a Sacred Orb, and also applies to ground drops whenever either ground loot option is enabled.
- **Exclude**
  - **Exclude Maps:** Prevents all Top Tier Only and Max Roll rules from modifying Maps.

Tier promotion uses the current league's eligible affix pool and requires the same modifier type, generation type and full family list. Essence-only and bench affixes are excluded. A Divine Orb can maximize values without changing tiers. Applying Hinekora's Lock leaves the item rolls alone. Mirrored and vestigial items are skipped.

The bench compares consecutive observations of the same item while the bench is open. It skips ambiguous changes, including a move and craft in the same message batch, a missing previous observation after reload, or a reroll identical to the old roll. Reinsert the item after a reload. Disabling the mod stops future changes. It does not undo completed crafts or drops.

## Chat Commands

Anyone can read status. Only a loopback connection on the server machine can change the server-wide settings in chat.

| Command | Description |
|---|---|
| `/tto` | Displays the current status of all settings grouped by category. |
| `/tto_toggle` | Enables or disables the entire mod (**Status**). |
| `/tto_items` | Toggles **Using Currency - Top Item Tier Only**. |
| `/tto_drops` | Toggles **On Drop Ground Loot - Top Item Tier Only**. |
| `/tto_maxroll` | Toggles **Max Rolls - Currency**. |
| `/tto_drops_maxroll` | Toggles **Max Rolls - On Drop Ground Loot**. |
| `/tto_bench` | Toggles **Max Rolls - Crafting Bench**. |
| `/tto_uniques` | Toggles **Max Rolls - Unique**. |
| `/tto_implicits` | Toggles **Max Rolls - Implicit**. |
| `/tto_base` | Toggles **Max Rolls - Base Item Percentile**. |
| `/tto_maps` | Toggles **Exclude Maps**. |

## Settings (`settings.json`)

Settings can be edited directly in **Waypoint** (under the mod's settings panel) or via chat commands, which persist changes to `data/mods/toptieronly.json`:

- **`modBase.enabled`** (`bool`, default: `true`): Master switch for the mod.
- **`modBase.craftItems`** (`bool`, default: `true`): Enables Item-Level-capped top tier promotion on currency crafting.
- **`modBase.applyToGroundDrops`** (`bool`, default: `false`): Enables Item-Level-capped top tier promotion on ground loot drops.
- **`maxRolls.maxRollsCurrency`** (`bool`, default: `false`): Maximizes numeric rolls on Magic/Rare items during currency crafting.
- **`maxRolls.maxRollsGroundDrops`** (`bool`, default: `false`): Maximizes numeric rolls on Magic/Rare items dropped on the ground.
- **`maxRolls.perfectCraftingBench`** (`bool`, default: `true`): Maximizes numeric rolls on Crafting Bench modifiers.
- **`maxRolls.maxUniqueRolls`** (`bool`, default: `true`): Maximizes numeric rolls on Unique items.
- **`maxRolls.maxImplicitRolls`** (`bool`, default: `true`): Maximizes numeric rolls on Implicit modifiers.
- **`maxRolls.maxBasePercentile`** (`bool`, default: `true`): Maximizes base defence percentile rolls (`DefenceBaseRoll = 31`) when using a Sacred Orb, and on ground drops when ground loot options are active.
- **`exclude.excludeMaps`** (`bool`, default: `true`): Excludes Maps from all rules.
