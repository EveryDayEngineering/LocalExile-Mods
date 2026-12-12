# Endless Strand

A custom league for LocalExile: no campaign, one map (the Strand) from level 1 to 100. Every boss takes you one Depth
deeper; deeper Strands hit harder and drop more. Picks (a boon for you, a curse for the monsters) stack until you die,
every 5th pick is a Pact that brings a league mechanic (Breach, Ritual, Delirium...) into every Strand, the Strand Forge
trades currency for one-Strand boosts, Endless runs chain zone after zone for a bank you lose on death, and Prestige
starts you over at level 1 for a tree of permanent bonuses.

It brings its own league, **Endless Strand** (own characters and stash). Make a new character there.

## Needs
- LocalExile with the `InstancePacks` hook and the league rules `GemVendorsFollowLevel`, `QuestRewardsAtAnyNpc`,
  `AscendancyChoiceInHideout` (LocalExile pull request #2181), and the Smuggler's Cache fix (#2182).
- LocalExile-ClientExtender (LECE) **1.6.0 or newer** for the windows (HUD, picks, Forge, Prestige, Endless, help).
  Waypoint builds the client part with the mod. Without it the league still runs but you won't see them.

## Install
1. Install Endless Strand from Waypoint's Browse panel.
2. Restart the servers (a mod that brings a league needs a full restart).
3. Create a character in the Endless Strand league. A help window opens the first time; it stays on the `?` square.

## Commands
`/strand` (status), `/strand next`, `/strand reroll`, `/strand endless`, `/strand endless stop`, `/forge`, `/pact`,
`/rogue`. Dev commands are off unless `DevCommands` is set to `true` in `EndlessStrand.cs`.

## Saves
`data/mods/endlessstrand/endlessstrand*.txt` (older installs: copied over once from `ModSaves/`).

## Bugs and feedback
Post in the Endless Strand forum thread with `logs/live-gateway.log`, your Depth, level and what you were doing.
