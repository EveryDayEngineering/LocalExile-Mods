using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand: the /strand dev command.
public sealed partial class EndlessStrandMod
{
    void HookDev(string id)
    {
        GameEvents.Command(id, "strand", "/strand [reroll | next | endless [stop]] (Endless Strand status and travel)", async (Player player, string[] args) =>
        {
            if (await LangCommand(player, args)) return;   // any player: the HUD language (Lang)
            if (await DevOnly(player, "strand", args)) return;   // beta: dev commands off
            if (args.Length == 0)
            {
                var progress = Of(player);
                await Say(player, $"Strand depth {progress.Depth + 1}, best {progress.Best}.{Records(progress)}");
                return;
            }
            string areaId = args[0];
            args = args.Select(a => a.ToLowerInvariant()).ToArray();
            if (args is ["prestige", ..]) { await PrestigeDev(player, args.Skip(1).ToArray()); return; }
            if (args is ["tree", ..]) { await TreeDev(player, args.Skip(1).ToArray()); return; }
            if (args is ["depth", var n, ..] && int.TryParse(n, out int set))
            {
                // Dev: jump Depth (and best) to test milestones; the next boss kill is a new height at set + 1.
                var pd = Of(player);
                pd.Depth = pd.Best = Math.Max(0, set);
                Save();
                _mod.Log($"endlessstrand {Name(player)}: /strand depth {pd.Depth}");
                await Say(player, $"Endless Strand (dev): Depth set to {pd.Depth}. Next boss kill = Depth {pd.Depth + 1}.");
                return;
            }
            if (args is ["acts", var na, ..] && int.TryParse(na, out int upto))
            {
                // Dev: mark act bosses 1..n beaten (0: none). Kitava's flags are not touched.
                var pa = Of(player);
                pa.Acts.Clear();
                for (int a = 1; a <= Math.Clamp(upto, 0, ActBosses.Length); a++) pa.Acts.Add(a);
                Save();
                _mod.Log($"endlessstrand {Name(player)}: /strand acts {upto}");
                var nextAct = ActBosses.FirstOrDefault(b => !pa.Acts.Contains(b.Act));
                await Say(player, $"Endless Strand (dev): act bosses 1-{Math.Clamp(upto, 0, ActBosses.Length)} beaten. Next: {(nextAct is null ? "none" : $"act {nextAct.Act} {nextAct.Title} at zone level {nextAct.Level}")}.");
                return;
            }
            if (args is ["champion", ..])
            {
                // Dev: a champion and its pack beside you at this area's level (no Depth, no chest outside a Champion Strand).
                var (cx0, cy0) = Program.PlayerOf(player).Position;
                var at0 = player.Layout.Near((cx0 + 15, cy0));
                uint? made0 = await SpawnChampion(player, at0.X, at0.Y, RepeatChampion);
                await Say(player, $"Endless Strand (dev): champion {(made0 is > 0 ? "spawned" : "failed")}.");
                return;
            }
            if (args is ["boss", var query, ..])
            {
                // Dev probe (Phase 6b too): a boss variety as a unique beside you at this area's level.
                var (bx, by) = Program.PlayerOf(player).Position;
                var at = player.Layout.Near((bx + 12, by));
                uint? spawned = await Program.WorldOf(player).SpawnMonsterAsync(query, at.X, at.Y, new MonsterSpawnOptions(Level: (byte)AreaLevel(player), Rarity: MonsterRarity.Unique));
                _mod.Log($"endlessstrand {Name(player)}: /strand boss {query} at ({at.X}, {at.Y}) level {AreaLevel(player)}: {(spawned is > 0 ? $"id {spawned}" : "failed")}");
                await Say(player, $"Endless Strand (dev): {query} {(spawned is > 0 ? "spawned" : "failed")}.");
                return;
            }
            if (args is ["pinnacle", ..]) { await PinnacleDev(player, args.Skip(1).ToArray()); return; }   // dev: portal to a pinnacle arena (Pinnacles.cs)
            if (args is ["reroll", ..]) { await Reroll(player); return; }
            if (args is ["uniques", ..]) { await EndlessUniquesDev(player); return; }   // dev: one of each Endless unique into the stash
            if (args is ["endless", "banner", ..]) { await Lece(player, "EndlessBanner", "{\"text\":\"Check Your Stash For Your Endless Loot!\",\"seconds\":5}"); return; }   // dev: the loot banner
            if (args is ["endless", "stop", ..]) { await EndlessHome(player); return; }
            if (args is ["endless", "unclaim", ..]) { await EndlessUnclaimDev(player); return; }   // dev (v40): clear your Endless reward claims
            if (args is ["endless", "best", var eb, ..] && int.TryParse(eb, out int setBest))   // dev (v40): set your Endless best to test the Rewards tab; changes Endless tree points too
            {
                string bn = CharacterKey(player); setBest = Math.Clamp(setBest, 0, 100);
                lock (_endlessBest) { if (setBest > 0) { _endlessBest[bn] = setBest; _endlessWho[bn] = (player.Pools.Level, EndlessAscName(player)); } else _endlessBest.Remove(bn); }
                SaveEndless();
                _mod.Log($"endlessstrand {bn}: DEV endless best set to {setBest}");
                await Say(player, $"Endless best set to zone {setBest} (dev).", "Endless");
                await PushState(player);
                return;
            }
            if (args is ["endless", "zone", var ez, ..] && int.TryParse(ez, out int testZone)) { await EndlessTest(player, testZone); return; }   // dev: straight to zone N, no records
            if (args is ["endless", ..]) { await EndlessStart(player); return; }
            if (args is ["next", ..] && InEndless(player)) { await EndlessNext(player); return; }
            if (args is ["next", ..]) { if (Game.OwnHideout(player)) await OpenNext(player); else await PortalNext(player); return; }   // chat stand-in for the LECE pop-up's "Portal to next"
            if (!DevCommands) return;
            if (StrandArea(player, areaId) is not { } area) { await player.Commands!.Reply($"Endless Strand: unknown area {areaId}"); return; }
            var run = new MapDevice.Run(Name(player), area, StrandMods(area.Level)) { Atlas = false };
            _mod.Log($"endlessstrand {Name(player)}: /strand -> {areaId} at level {area.Level}");
            await Game.ChangeArea(player, new PendingTransfer(area.Hash16, 0, true, AtSpawn: true)
            {
                Map = run,
                TransitionType = InstanceTransfer.TransitionMapPortal,
            }, "Endless Strand");
        });
    }
}
