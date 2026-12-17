# Phrecia ascendancies

Legacy of Phrecia's alternate ascendancy classes (3.25), and the Phrecia league. The league is Standard's, with these
classes and the [Idols](../idols/).

It was LocalExile's Legacy module `PhreciaAscendancies` and its league `Phrecia`, and is the same code. Path of Exile
3.29 has no Phrecia classes, so they live here now. The engines the classes use (Ward, Rampage, Recoup, link skills and
the rest) stay in LocalExile, where ordinary classes and items use them too.

## Turning it on

Install this mod and [idols](../idols/), then restart the servers. The Phrecia league comes with this mod
(`Leagues/Phrecia/`), and lists both: without the Idols the league does not load, and its characters are listed but
cannot be entered. It is a league's mod (`"leagues": "listed"`), so it runs only in the leagues that list it; for
another league, tick **Phrecia ascendancies** in its list in Waypoint's Leagues section, or add it in
`data/league-modules.json` of your LocalExile:

```json
{ "Standard": { "add": ["phreciaascendancies"] } }
```

A league that listed the old module (`Legacy/PhreciaAscendancies` or `PhreciaAscendancies`) lists this mod: the id is
the same in any case. A Phrecia character keeps its class and progress: the save names the family, not the module.

## The classes

All 19 classes are available as the league's normal ascendancy choices: after beating Izaro in a Labyrinth, use the
Altar in the Ascendancy Chamber (or the Ascendancy Chamber's font) and the native class selector shows the Phrecia
names, passives and class art. After the first choice, the same Altar offers the three Phrecia classes again once the
main ascendancy nodes are refunded. The character sheet, passive tree and saves keep the Phrecia family.

| Base class | Phrecia classes |
|---|---|
| Marauder | Ancestral Commander, Behemoth, Antiquarian |
| Ranger | Wildspeaker, Whisperer, Daughter of Oshabi |
| Witch | Harbinger, Herald, Bog Shaman |
| Duelist | Aristocrat, Gambler, Paladin |
| Templar | Architect of Chaos, Puppeteer, Polytheist |
| Shadow | Servant of Arakaali, Blind Prophet, Surfcaster |
| Scion | Scavenger |

Each class's checklist and limits are in LocalExile's
[Agents/docs/game/](https://github.com/LocalExile/LocalExile/tree/main/Agents/docs/game) (`ascendancies.md`,
`phrecia-modules.md` and one file per class).

Scavenger's Tabula Rasa has no stats in the client data and does nothing. Surfcaster's fishing lines have no effect in
3.29. Ancestral Commander, Paladin, Polytheist and Harbinger have the narrower mechanics and engine boundaries listed in
their LocalExile class notes.

## Client graph support (LECE)

The 3.29 client's stock alternate passive graph is an older ordinary tree with the Phrecia ascendancies beside it (it
omits 29 current ordinary nodes). This mod ships its client half for
[LECE](https://github.com/LocalExile/LocalExile-ClientExtender) 1.7.0+:

- `client-assets/Metadata/AlternateSkillGraphs/CustomAscendancyPassiveSkillGraph.psg` is the combined 3.29.3c graph
  (ordinary tree with the Phrecia ascendancies), declared in `mod.json` as a replaced stock client path.
- LECE serves that file through its read-only file overlay; neither LocalExile nor this mod writes `Content.ggpk` or
  `Bundles2`. The overlay is only selected when the server enables alternate ascendancies (stat 21146), so ordinary
  leagues and characters keep the stock graph.
- Waypoint installs the client half with the mod. Without it, Phrecia ascendancies still load on the stock client graph,
  but the ordinary tree is missing those 29 nodes; install the LECE client half for the full combined tree.
- Changing the client files takes effect after restarting the game. Remove the mod's `Client/Mods/phreciaascendancies`
  folder (or the mod in Waypoint) and restart the game to return to the stock graph.

The server half also verifies the installed ordinary and alternate graph bytes read-only on class admission.

## Chat commands

This mod adds no chat commands. The optional `gm-commands` mod's development command `/ascendancy phrecia <Class>` can
still choose a class directly, and `/ascendancy_points all` grants the Labyrinth tiers' points for testing.

## LocalExile versions

Native Labyrinth selection needs LocalExile's Phrecia selector support
([LocalExile #2403](https://github.com/LocalExile/LocalExile/pull/2403)), and the client half needs LECE
`>=1.7.0 <2.0.0` for Path of Exile 3.29.3c or 3.29.3d. It works with LocalExile
v0.7.0-beta, v0.7.1-beta, v0.7.2-beta, v0.7.3-beta, v0.8.0-beta, v0.9.0-beta and v0.9.1-beta; 1.0.0 works with v0.6.1-beta. While a LocalExile
still has the Legacy module, that module runs and this mod waits ("LocalExile has a module of that id"), and
LocalExile's own Phrecia league is the one used.

`tests/` holds the tests that came with the mod; they need LocalExile's test project and do not run in this repository.
