# Mod Finder

Pick the stats you want, and the magic and rare gear in your inventory and stash that has them gets a border.

It is a client mod: it needs [LECE](https://github.com/LocalExile/LocalExile-ClientExtender) 1.7.0 or later. Without LECE
the game is unchanged.

## How to use it

Open the inventory and press **Mod Finder** above your items. The window opens between the stash and the inventory.

- **Add Stat** lists 45 stats by category, with a search box. Flat and % damage are separate stats for each damage type.
- **`<` and `>`** on a pick set the lowest tier that counts, from any to T1.
- **Show items with at least** sets how many of your picks an item needs.
- **Five tabs** keep five sets of picks. Right-click a tab to rename it or change its color.
- **Dim Others** shades the magic and rare gear that does not match. **Finder** turns everything off and on.
- The last button switches the window between English, Russian and Simplified Chinese.

| On an item | Means |
|---|---|
| Gold border | it has all of your picks (two or more) |
| Green border | it has enough of them |
| Green line on its tooltip | one of your picks, with its tier behind it |
| Orange line | one of your picks, but the tier is too low |

Implicit mods and enchantments count only with **Implicits** on. Unidentified items, uniques, flasks and worn gear get no border.

## Chat command

- `/modfinder`: where the button is.

## Good to know

- Tiers are the ones the game shows with Alt held. A roll above its own tier's range (Exciting Items can do that) counts as
  the tier it reaches, shown as `(T8 > T1)`. Crafted and essence mods count as the tier their roll reaches.
- Normal, premium and quad stash tabs are covered. Guild tabs and special tabs are not read.
- On 16:10 and narrower screens the window overlaps the edges of the stash and the inventory.
- Your picks are kept in `Client/Mods/.data/modfinder/choices.txt`. The mod changes nothing on the server or on your items.
- When something looks wrong, put an empty `trace.txt` beside that file and reload the mod: LECE's log then says what it saw.

`Client/mods.tsv` lists which stats each mod counts for and its tier per item class. It is made from the game's `Mods`,
`Stats`, `Tags` and `BaseItemTypes` tables; a game version with other mods needs a new one.

Works with: 1.0.0 works with LocalExile v0.9.1-beta.
