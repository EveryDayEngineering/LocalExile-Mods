# Bigger Stacks

Raises the per-cell stack limit of ordinary stackable item types in the player inventory and normal stash tabs.

| Setting | Default | |
|---|---|---|
| `maxStack` | 65535 | per-cell stack limit, up to the wire maximum; types whose live limit is higher keep their own |
| `belowStack` | 1000 | only item types whose live stack size is below this are raised (2 to 65,535; set 65,535 to cover every ordinary type) |

Types that turn into another item when full (shards, splinters) keep their own live limit so their conversion still happens at the stock threshold. High-cap types at or above `belowStack` (Rogue's Markers, Expedition artifacts, lifeforce, gold and the other 1,000/5,000/25,000/50,000 stacks) keep their own limits. Special stash tabs keep their own stack limits.

The setting applies to the player inventory and normal stash tabs through LocalExile's existing `ItemCatalog.RegisterOverlay` catalog overlays; existing stacks above a lowered limit stay as they are until split or moved. No chat commands. Uses no new LocalExile API and works with the latest release, 0.9.1-beta.
