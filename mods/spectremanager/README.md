# Spectre Manager

Remembers every monster type you raise as a spectre, corpse-item spectres (Perfect Hydra and the like) included, with no
limit, and spawns a spectral corpse of any of them at your feet to raise again with your own Raise Spectre gem. The gem's
level, spectre count and replacement rules stay the game's.

Corpse-item spectres keep the item's cost: raising one from its item stores that item in the library, and each stored
item gives one spectre at a time. Spawning it puts the item in use; it is free again once that spectre is gone, or once its
corpse is used otherwise or left unraised in another area. The list shows them as `(item, free/stored)`; forgetting one
discards its stored items. Saved spectres on other characters still reserve borrowed items after logout or a scope change. You may have up to 32 unconsumed library corpses in an area at once.

| Command | |
|---|---|
| `/spectres` | lists the library, newest first |
| `/spectres <filter>` | lists the ones whose name matches; a filter that matches one spawns it |
| `/spectres <number>` | spawns that spectre's corpse at your feet (outside town, at the area's level) |
| `/spectres forget <number>` | removes it from the library |
| `/spectres fav <number>` | marks it as a favorite, listed first (again to unmark) |
| `/spectres scope character\|account` | this character's library, or the one its account shares in this league (alone: shows which) |
| `/spectres panel` | opens the library window (needs the client half, see below) |

With the [LocalExile Client Extender](https://github.com/LocalExile/LocalExile-ClientExtender) (1.6.11 or newer) and the
mod's client half in `Client\Mods\spectremanager\`, **Alt+L** or the **Spectre Manager** entry of the game's menu (the
one with Inventory, Passive Skills and the rest; when the mod is turned on in game, the entry appears after the next
character select) opens a window (only in game, and not while the game's pause menu is shown) in the middle of the screen (drag its title to move it) with three tabs of animated cards, twelve at a time: ordinary spectres, corpse-item spectres and the
spectres summoned now. Library cards have a favorite star, a **Raise** button (casts your Raise Spectre gem on a corpse
spawned at your feet; greyed out without the gem or in town) and a **Forget** button (asks for a second click); a filter
box filters them (Enter or Apply, regex). At your spectre limit, Raise asks which summoned spectre to replace (or
Cancel). The **Settings** button chooses the library (see below). Summoned cards have a favorite star and an **Unsummon** button. Every card has an info
button: a popup with the spectre's **Stats** (Base: the monster at its level; Summoned: with your gem, supports, passives,
gear and auras), **Skills** and **Modifiers**. Without it the chat commands do everything except raising and unsummoning.

| Setting | Default | |
|---|---|---|
| `scope` | `character` | `character`: each character has its own library; `account`: one library for the account's characters in the same league. A character's own choice (window Settings or `/spectres scope`) wins over it; each library keeps its spectres when switching, and a character's stored corpse items are shared while it uses the account library, then go back with it to its own |

The first time a character uses the library, the spectres the game already remembers for it (its last 16, without
corpse-item spectres) are added; with `account`, that character's own library is added too.

The server saves libraries under `data/mods/spectremanager/`, separated by account and league.
The client reads stock models and textures through LECE and renders previews in memory for the current page.
Install the client half with Waypoint and restart the game to load the custom menu icon. A manual copy may leave
the icon blank. Alt+L still opens the window. The mod never writes to the game archives.

Requires LocalExile 0.8.0-beta, 0.9.0-beta or 0.9.1-beta (LocalExile#1937). The optional client needs LECE 1.6.11 or newer and client 3.29.3d.

## Credits

- [bcdec](https://github.com/iOrange/bcdec) (MIT / Unlicense): BC7 decoding in `Client/Preview/Bc7*.cs`.
- [poe_data_tools](https://github.com/adamthedash/poe_data_tools) (Apache 2.0): `.smd` and `.ast` layouts in
  `Client/Preview/Formats.cs`.
- The deathrecap mod in this repository: `Server/NativeBridgeProtocol.cs` and `Client/SpectreManager.Client.csproj`
  are adapted from it.
- Monster previews are rendered on your machine from your own game files; no game
  files are included.
