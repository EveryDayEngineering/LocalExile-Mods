# Mirage

The Mirage league of Path of Exile 3.28 (Faridun), with the encounter flow of 3.30, as content for every league and
Standard. Later, the Mirage clusters of the 3.30 Atlas passive tree, once LocalExile-ClientExtender lets mods add Atlas
nodes.

**Status:** first playable version. Needs LocalExile with the instance copy and loading screen hand-over
(`PendingTransfer.CopyOf` and `PendingTransfer.LoadingScreen`).

## The encounter

- **A captive djinn in maps.** Each map rolls a captive djinn (50% by default; maps only, not the campaign, not maps
  with "no extra content"). She is held by two Rotheld Wardens with a pack of Faridun soldiers around them.
- **Varashta and her Wishes.** Kill the wardens and Varashta, the Winter Sekhema, emerges next to the captive. Her
  dialogue opens the client's own wish window with three wishes. The choice belongs to the map: one wish per map.
- **The Mirage of the map.** After the wish a Djinn portal opens below the captive. It leads to a Mirage of the same
  map: the same layout, the mirage look and loading screen, the minimap revealed, the map's modifiers plus the wish.
  The party shares one Mirage per map.
- **The Astral Chain.** The Mirage holds an Astral Chain with three anchors, each guarded by an Astral Warden. Kill
  the three wardens and the chain breaks ("MIRAGE COMPLETE"); a Silver Djinn's Currency Cache appears where it stood.
  Back in the map, Varashta tells you the chain is broken ("The Astral Chain is broken.") when you come to her.
- **Zarokh's anomalies.** Each Mirage holds a few packs of Zarokh's monsters; each may leave a Bronze, Silver or
  Golden Djinn's Cache (currency, jewellery, weapons, armour or miscellaneous items).
- **The way back** is the Djinn portal near the Mirage's entrance. Portal scrolls do not open in a Mirage.

### Wishes

| Wish | Effect in the Mirage |
|---|---|
| Foes | Rare monsters have 2 additional modifiers |
| Troves | Contains a unique strongbox |
| Wealth | 100% more currency drop chance |
| Foreknowledge | 100% more divination card drop chance |
| Scarabs | 80% more scarab drop chance |
| Hordes | 20% increased pack size |
| Gold | 80% increased gold found |
| Meddling | 12 more of Zarokh's anomalies |
| Knowledge | 50% increased experience gain |
| Souls | Players consume the souls of nearby monsters |
| Jewels | A Bronze, Silver or Golden Jewel Cache |

The numbers are the wishes' 3.28 values; wishes whose effect LocalExile cannot apply yet are not offered.

## Not yet

- The Mirage clusters of the Atlas passive tree (needs Atlas node support in LocalExile-ClientExtender).
- The HUD "return to the entrance" skill of a Mirage, the Ruthless and hard-mode wishes, the campaign wishes, and
  the wishes whose map effects LocalExile does not apply yet.
- The chain's beams and the anomaly spawner objects: the anomalies spawn their packs when the Mirage is made.
- A completed Mirage cannot be made again once its instance is gone.
- The way back is labelled "Enter Mirage" (in 3.30 it shows the map's name). A map instance closes 6 minutes after its
  last player leaves; if it closed during a long Mirage, the way back leads to your hideout (or the last town).

## Chat commands

None.

## Settings

| Setting | Default | Effect |
|---|---|---|
| `mirage_chance` | 50% | Chance for a map to hold a captive djinn |
| `zarokh_anomalies` | 4 | Zarokh's anomalies in each Mirage (Meddling adds 12) |
| `cache_chance` | 50% | Chance for each anomaly to leave a Djinn's Cache |

## Works with

LocalExile 0.8.0-beta with the instance copy hand-over, Path of Exile 3.29.3c and 3.29.3d. No client mod is needed:
the 3.29 client already has Faridun's objects, monsters, chests and wish window.
