# Cosmetic Drops

> **Compatibility:** LocalExile `0.7.2-beta`+ (uses `GameEvents.OwnedCosmetics`, `OwnedHideouts`, `Drops`, and `ChestDrops`; zero client patching required)

Turns PoE's **6,520 microtransactions and 93 hideouts** into target-farmable progression unlocks earned directly from monster kills and strongboxes.

## How It Works

- **Starts Locked:** Your account starts with only vanilla free hideout props, hideout NPCs/benches, campaign hideouts, and Invisible Buff/Flask Effects. Unused `[DNT]` / uncatalogued cosmetics stay locked. Turning the mod off restores everything (your worn picks remain saved).
- **Target Farming (`target` / `hybrid`):** Every cosmetic and hideout belongs to a thematic source — pinnacle bosses (Sirus, Shaper, Elder, Maven, Exarch, Eater, Atziri, Kitava), league monsters (Delirium, Legion, Breach, Harvest, Heist, etc.), strongboxes, or one of 15 map tilesets (whole armour sets stay together). Killing monsters there unlocks missing cosmetics from that source live in-game.
- **Random Unlocks (`box` / `hybrid`):** Kills and strongboxes also roll a chance to unlock any random missing cosmetic or hideout, weighted by shop price (rarer/pricier cosmetics drop less often).
- **Configurable Copies per Unlock:** Unlocked cosmetics grant lightweight copy counts by default (1 per unlock, 2 for pets/weapon effects, 5 for invisible effects, 1–5 per hideout decoration drop stacking up to 127; all configurable up to 127 in settings).
- **Per-Account Saves:** Saved in `data/mods/cosmeticdrops/saves/<account>.json`.

## Commands (`/cosmetics`)

| Command | Description |
| --- | --- |
| `/cosmetics` | Show how many cosmetics and hideouts you have unlocked |
| `/cosmetics where <name>` | Look up which boss, league, or map tileset drops a cosmetic or hideout |
| `/cosmetics sources` | List all drop sources and their cosmetic counts |
| `/cosmetics source <id>` | Show unlocked vs missing cosmetics for a specific source |
| `/cosmetics missing [source]` | Show what you are still missing in your current map's tileset (or a named source) |
| `/cosmetics owned [filter]` | Search cosmetics you have already unlocked |
| `/cosmetics give <name\|all>` | *(Test)* Unlock a cosmetic/hideout by name, or `all` *(alias: `/cosmetics unlock`)* |
| `/cosmetics roll [n]` | *(Test)* Perform `n` random price-weighted cosmetic unlocks, 1–20 *(alias: `/cosmetics cache [n]`)* |
| `/cosmetics lock <name\|all>` | *(Test)* Re-lock a cosmetic/hideout (or `all`) |

## Settings

All modes (`hybrid`, `target`, `box`), drop chances, per-source multipliers, custom source moves, copy counts, and notification toggles are configurable in Waypoint's Mods panel (`settings.json`).

## Features Not Included / Disabled in Official LocalExile Version

Compared to the EX-citing Build variant, features requiring custom ContentPatches or EX-citing-only integrations are **disabled / not included** in this official LocalExile release:

- **Physical Sealed Cosmetic & Cosmetic Cache Drop Items** (`target.sealedItem`, `target.sealedNote`, `/cosmetics sealed <name>`, custom item icons/ContentPatch) — *Disabled / not included (cosmetics unlock directly on kill or strongbox open instead; `/cosmetics roll [n]` replaces Cache drops)*
- **Challenge Reward Artwork Popups & Challenge Complete Banners** (`content/cosmeticnotices.json`, `notices.rewardToast`, `notices.banner`) — *Disabled / not included (uses chat + the game's native new-cosmetic notice)*
- **QoL Overlay Toasts & Custom Unlock Chime** (`unlock.wav`, `notices.overlay`, `notices.sound`) — *Disabled / not included*
- **Body Auras Integration** — *Not included (EX-citing Build only)*
- **Lighter Default Copy Counts:** Defaults to `1` copy per unlocked cosmetic (`2` for pets/weapon effects, `5` for invisible effects, `1–5` per hideout decoration drop stacking up to `127`, `1` for non-stackable cosmetics) instead of `2` / `100` defaults on EX-citing — all configurable up to `127` in settings.
