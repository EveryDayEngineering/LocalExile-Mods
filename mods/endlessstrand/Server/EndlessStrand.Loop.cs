using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Portals, Strand entry, boss clears, rerolls and campaign monsters by level.
public sealed partial class EndlessStrandMod
{
    static readonly string[] StrandBosses = ["MapBanditLeaderKraityn", "MapBanditBossHeavyStrike"];

    // Early bosses (the ones that come to you below level 10): bigger and on the minimap.
    const int EarlyBossScale = 40;       // base_actor_scale_+%

    const int EarlyBossIcon = 582;       // monster_minimap_icon = MinimapIcons row + 1 (581 ExpeditionBoss)

    // The boss comes to you: it spawns this far along the route (35% at level 1, the whole map by level 60, then the real boss room).
    const double BossNearFraction = 0.35;

    const int BossFullLevel = 11;   // zone level (character 10): from here the boss stays in its own room at the end

    // Smaller packs early: -50% pack size at level 1, normal by level 60 (the map's own pack size stat).
    const int PackSizeAtLevel1 = -50;

    const int PackFullLevel = 60;

    // The open Strand, in memory only: a logout or restart drops it, so the next click opens the same Depth with no penalty.
    sealed class Run { public int Entries; public bool Cleared; public DateTime ConfirmUntil; public ActBoss? Boss; }

    const int RerollCost = 1, LostCost = 3;

    static readonly TimeSpan RerollCooldown = TimeSpan.FromSeconds(3);

    readonly Dictionary<string, DateTime> _lastReroll = new(StringComparer.Ordinal);

    readonly Dictionary<string, Run> _runs = new(StringComparer.Ordinal);

    readonly HashSet<ulong> _bossPlaced = [];

    readonly HashSet<string> _goNext = new(StringComparer.Ordinal);    // "Portal to next": home, open, straight in

    // Dec 13 (design): no exit portal on a clear (it sat in the loot); the cleared card (Next Strand / Hideout) or your own portal.
    static readonly bool ExitPortalEnabled = false;

    bool InClearedStrand(Player player) => IsStrand(player) && !InEndless(player) && Of(player).ClearedInstance == player.InstanceNumber;

    async Task SendStrandCleared(Player player, int delayMs)
    {
        try
        {
            if (delayMs > 0) await Task.Delay(delayMs, _stopping);   // after the boss kill's pick (Rogue grants it 0.5 s after the kill)
            if (player.Closed || player.LeavingArea || !InClearedStrand(player) || !KnownLece(player)) return;
            await PushState(player);
            await Lece(player, "StrandCleared", $"{{\"depth\":{Of(player).Depth},\"home\":true,\"strand\":true}}");
            _mod.Log($"endlessstrand {Name(player)}: cleared card sent (depth {Of(player).Depth}, picks waiting {RogueWaiting(player)})");
        }
        catch (Exception e) { _mod.Log($"endlessstrand: cleared card failed: {e.GetBaseException().Message}"); }
    }

    // On a clear: a portal home (the player's hideout) next to the player, through the mod API's custom portals.

    async Task ExitPortal(Player player)
    {
        try
        {
            await Task.Delay(1200, _stopping);   // after the boss chest
            if (player.Closed || player.LeavingArea || !IsStrand(player)) return;
            var (px, py) = Program.PlayerOf(player).Position;
            (int X, int Y) at = (px + 25, py);   // 25 cells: outside the plugin pop-up's portal guard (~16)
            if (player.Layout.Walkable is { } walk && !walk(at.X, at.Y)) at = player.Layout.Near(at);
            if (Game.HomeHideout(player) is not { } home) { _mod.Log($"endlessstrand {Name(player)}: no hideout, no exit portal"); return; }
            uint? id = await Program.WorldOf(player).SpawnPortalAsync(at.X, at.Y, home.AreaId, new PortalOptions(NewInstance: false, UsesLeft: 1));
            _mod.Log($"endlessstrand {Name(player)}: exit portal 0x{id ?? 0:x} to {home.AreaId} at ({at.X}, {at.Y})");
        }
        catch (Exception e) { _mod.Log($"endlessstrand: exit portal failed: {e.GetBaseException().Message}"); }
    }

    // Entering the hideout with no Strand open (or the last one cleared or lost): the next Strand's 6 portals open by themselves.
    async Task AutoOpen(Player player)
    {
        try
        {
            await Task.Delay(700, _stopping);   // the hideout's device is created on entry
            bool go;
            lock (_goNext) go = _goNext.Remove(CharacterKey(player));
            if (player.Closed || player.LeavingArea || !Game.OwnHideout(player)) return;
            Run? current;
            lock (_runs) current = _runs.GetValueOrDefault(CharacterKey(player));
            if (current is { Cleared: false }) return;   // its portals still stand
            // Dec 7: a cleared Strand keeps its portals (loot to stash); the next one opens on request: the tracker's Next Strand
            // button, Activate on the device, /strand next ("Portal to next" from the map still goes straight in).
            if (current is { Cleared: true } && !go)
            {
                _ = PushState(player);
                await Say(player, "Strand cleared: its portals stay for your loot. Next Strand: the tracker button, Activate on the map device, or /strand next.");
                return;
            }
            if (StrandArea(player, StrandMapFor(player)) is not { } area || MapDevice.OpenPortalsFromDevice is not { } open) return;
            var p = Of(player);
            var map = await open(player, area, StrandOpeningMods(player, StrandMods(area.Level), p.Depth + 1), new Dictionary<string, string> { ["endlessstrand.depth"] = (p.Depth + 1).ToString() }, MapDevice.PortalCount);
            if (map is null) { _mod.Log($"endlessstrand {Name(player)}: auto-open refused (no device here?)"); return; }
            lock (_runs) _runs[CharacterKey(player)] = new Run { Boss = BossStrandOf(player, area.Level) };
            _mod.Log($"endlessstrand {Name(player)}: auto-opened Strand depth {p.Depth + 1} level {area.Level}");
            _ = PushState(player);
            if (go) await EnterMap(player, map);
            else await Say(player, $"Strand {p.Depth + 1} is open (level {area.Level}): 6 portals at your map device.{(BossStrandOf(player, area.Level) is { } bs ? $" BOSS STRAND: {bs.Title}." : ChampionOf(player, area.Level) is not null ? " CHAMPION STRAND." : "")}");
        }
        catch (Exception e) { _mod.Log($"endlessstrand: auto-open failed: {e.GetBaseException().Message}"); }
    }

    static MapMods StrandMods(int level)
    {
        int size = (int)Math.Round(PackSizeAtLevel1 * (1 - Math.Clamp((level - 1) / (double)(PackFullLevel - 1), 0, 1)));
        return size < 0 ? new MapMods(new Dictionary<uint, int> { [Stat.MapPackSizePlusPct] = size }) : MapMods.None;
    }

    static bool IsStrandBoss(string variety) => StrandBosses.Any(b => variety.EndsWith(b, StringComparison.Ordinal));

    // One clear per Strand instance (its boss, or the act boss's whole family): Depth +1, chest milestones, exit portal home.
    async Task ClearRun(Player player, Progress p, string bossName, ActBoss? act)
    {
        lock (_runs)
        {
            if (p.ClearedInstance == player.InstanceNumber) return;
            p.ClearedInstance = player.InstanceNumber;
            if (_runs.GetValueOrDefault(CharacterKey(player)) is { } run) run.Cleared = true;
        }
        int oldBest = p.Best;
        p.Depth++;
        p.Best = Math.Max(p.Best, p.Depth);
        if (act is { Act: > 0 }) p.Acts.Add(act.Act);
        Save();
        _mod.Log($"endlessstrand {Name(player)}: boss {bossName} killed, depth {p.Depth} (best {p.Best}){(act is null ? "" : $", act {act.Act} boss beaten")}");
        if (act is not null)
        {
            if (act.Flag is { } flag)
            {
                await Program.WorldOf(player).SetQuestFlagsAsync([flag]);
                _mod.Log($"endlessstrand {Name(player)}: act {act.Act} flag {flag} set (Kitava's -30% resistances)");
            }
            if (ChampionHere(player) is not null) await Say(player, $"Champion Strand cleared!{(act.Flag is null ? "" : " Kitava's curse: -30% to all resistances.")}", "Champion Strand", "Success");
            else if (act.Endgame) await Say(player, $"Boss Strand down: {act.Title}!", "Boss Strand", "Success");
            else await Say(player, $"Act {act.Act} boss down: {act.Title}!{(act.Flag is null ? "" : " Kitava's curse: -30% to all resistances.")}", "Boss Strand", "Success");
        }
        _ = BossRewards(player, p, newHeight: p.Depth > oldBest);
        // home: the boss was at the end of the map (character 10+), so the pop-up offers Portal Home instead of Keep Going.
        // Dec 7: no Strand Cleared pop-up (it missed under Delirium and flashed in the hideout); the exit portal is the way on.
        if (KnownLece(player)) _ = PushState(player);
        await Say(player, $"Strand cleared! Depth {p.Depth}. Next Strand or Hideout: the card at the top of your screen (or your own portal).");
        if (ExitPortalEnabled) _ = ExitPortal(player);
        _ = SendStrandCleared(player, 1500);   // Dec 13: the cleared card instead of a portal
    }

    // Cleared: the run says so, or (the mod reloaded and forgot the run) no Strand boss is left alive in this instance.
    bool ClearedHere(Player player, Run? run)
    {
        if (run is not null) return run.Cleared;
        lock (player.Area.Monsters)
        {
            var bosses = Game.InstanceMonsters(player).Where(m => m.Variety is { } v && (IsStrandBoss(v.Id) || IsOurExileId(player, m.ObjectId))).ToList();
            return bosses.Count > 0 && bosses.All(m => m.Dead || m.Life <= 0);
        }
    }

    // Spawns a Strand boss on the walkable route from the arrival point, a level-scaled share of the farthest reach.
    // The walkable route from the player: cells about fraction of the way to the farthest reachable cell (PlaceBoss, champions).
    (int W, int Far, int Target, List<int> Spots)? RouteSpots(Player player, double fraction)
    {
        var layout = player.Layout;
        if (layout.Walkable is not { } walk || layout.GridW <= 0 || layout.GridH <= 0) return null;
        int w = layout.GridW, h = layout.GridH;
        var (px, py) = Program.PlayerOf(player).Position;
        var s = walk(px, py) ? (X: px, Y: py) : layout.Near((px, py));
        if (s.X < 0 || s.Y < 0 || s.X >= w || s.Y >= h) return null;
        var dist = new int[w * h];
        Array.Fill(dist, -1);
        var queue = new Queue<int>();
        dist[s.Y * w + s.X] = 0;
        queue.Enqueue(s.Y * w + s.X);
        int far = 0;
        while (queue.Count > 0)
        {
            int c = queue.Dequeue(), x = c % w, y = c / w, d = dist[c];
            far = Math.Max(far, d);
            foreach (var (nx, ny) in new[] { (x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1) })
            {
                if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                int n = ny * w + nx;
                if (dist[n] >= 0 || !walk(nx, ny)) continue;
                dist[n] = d + 1;
                queue.Enqueue(n);
            }
        }
        int target = (int)(far * fraction);
        var spots = Enumerable.Range(0, w * h).Where(c => dist[c] >= target - 3 && dist[c] <= target + 3).ToList();
        return spots.Count == 0 ? null : (w, far, target, spots);
    }

    async Task PlaceBoss(Player player)
    {
        try
        {
            int level = AreaLevel(player);
            if (ExileZone(player) || level >= BossFullLevel || BossStrandHere(player) is not null) return;   // the real boss room is the finish
            await Task.Delay(1500, _stopping);
            double fraction = BossNearFraction + (1 - BossNearFraction) * Math.Clamp((level - 1) / (double)(BossFullLevel - 1), 0, 1);
            if (RouteSpots(player, fraction) is not { } route) { _mod.Log("endlessstrand: no walkable route, boss stays at the end"); return; }
            var (w, far, target, spots) = route;
            int spot = spots[Random.Shared.Next(spots.Count)];
            string bossId = Random.Shared.Next(2) == 0 ? "Metadata/Monsters/BanditLeaderDexInt/MapBanditLeaderKraityn" : "Metadata/Monsters/Bandits/MapBanditBossHeavyStrike";
            if (Game.Monsters.Find(bossId) is not { } variety) { _mod.Log($"endlessstrand: {bossId} not found"); return; }
            uint? made = await Program.WorldOf(player).SpawnMonsterAsync(bossId, spot % w, spot / w, new MonsterSpawnOptions(Level: (byte)level, Rarity: MonsterRarity.Unique,
                ExtraMods: new MonsterModSet([], [], new MonsterModEffects(new Dictionary<uint, int> { [Stat.BaseActorScalePlusPct] = EarlyBossScale })),
                ExtraStats: [(Stat.MonsterMinimapIcon, EarlyBossIcon)]));
            _mod.Log($"endlessstrand {Name(player)}: boss {variety.Name} placed {fraction:P0} along the route ({target}/{far} cells) at ({spot % w}, {spot / w}), size +{EarlyBossScale}%, icon {EarlyBossIcon}: {(made is > 0 ? "ok" : "failed")}");
        }
        catch (Exception e) { _mod.Log($"endlessstrand: boss placement failed: {e.GetBaseException().Message}"); }
    }

    // All 6 portals used on an uncleared Strand (died or left on the last one): the Strand is lost, Depth -3.
    async Task CheckLost(Player player)
    {
        Run? run;
        lock (_runs) run = _runs.GetValueOrDefault(CharacterKey(player));
        if (run is not { Cleared: false } || run.Entries < MapDevice.PortalCount) return;
        lock (_runs) _runs.Remove(CharacterKey(player));
        var p = Of(player);
        p.Depth = Math.Max(0, p.Depth - LostCost);
        Save();
        _mod.Log($"endlessstrand {Name(player)}: Strand lost (out of portals), depth now {p.Depth}");
        await Say(player, $"Out of portals: the Strand is lost. Depth -{LostCost} (now {p.Depth}). A fresh Strand opens at your map device.", "Strand lost", "Warning");
    }

    // Campaign monsters on the Strand map: the zone level picks the act (each act's top campaign area level from
    // WorldAreas: 13, 23, 33, 40, 45, 50, 55, 60, 64, 67) and its areas' scattered packs; 68+ keeps the map's own packs.
    static (int Top, List<(PackCatalog.Pack Pack, int Weight)> Packs)[]? _acts;

    static readonly object _actsLock = new();

    static (int Top, List<(PackCatalog.Pack Pack, int Weight)> Packs)[] Acts()
    {
        lock (_actsLock)
        {
            if (_acts is { } done) return done;
            var acts = Enumerable.Range(0, 10).Select(_ => (Top: 0, Packs: new List<(PackCatalog.Pack Pack, int Weight)>())).ToArray();
            var byRow = new Dictionary<int, (PackCatalog.Pack Pack, int Weight, int Act)>();
            foreach (var r in ClientTables.Table("WorldAreas"))
            {
                string areaId = r.Text("Id") ?? "";
                if (!System.Text.RegularExpressions.Regex.IsMatch(areaId, @"^[12]_\d+_\d")) continue;
                if (Game.Packs.For(areaId) is not { Act: >= 1 and <= 10 } a || a.Scattered.Count == 0) continue;
                acts[a.Act - 1].Top = Math.Max(acts[a.Act - 1].Top, a.AreaLevel);
                foreach (var (pack, weight) in a.Scattered)
                {
                    var key = (a.Act - 1) * 100000 + pack.Row;
                    if (!byRow.TryGetValue(key, out var have) || have.Weight < weight) byRow[key] = (pack, weight, a.Act - 1);
                }
            }
            foreach (var e in byRow.Values) acts[e.Act].Packs.Add((e.Pack, e.Weight));
            return _acts = acts;
        }
    }

    // Re-roll the open Strand (HUD button or /strand reroll): -1 Depth, fresh portals. Hideout only.
    async Task Reroll(Player player)
    {
        if (!Game.OwnHideout(player)) { await Say(player, "Endless Strand: re-roll from your hideout."); return; }
        // One re-roll at a time, at most one per RerollCooldown: repeated clicks are dropped, not queued (each costs a Depth).
        lock (_lastReroll)
        {
            if (_lastReroll.TryGetValue(CharacterKey(player), out var last) && DateTime.UtcNow - last < RerollCooldown)
            {
                _mod.Log($"endlessstrand {Name(player)}: re-roll ignored ({(DateTime.UtcNow - last).TotalSeconds:0.0} s after the last)");
                return;
            }
            _lastReroll[CharacterKey(player)] = DateTime.UtcNow;
        }
        Run? open;
        lock (_runs) open = _runs.GetValueOrDefault(CharacterKey(player));
        if (open is { Cleared: false })
        {
            var pr = Of(player);
            pr.Depth = Math.Max(0, pr.Depth - RerollCost);
            if (open.Boss is { Skippable: true } sk)
            {
                lock (_skip) _skip[CharacterKey(player)] = pr.Depth + 1;
                _mod.Log($"endlessstrand {Name(player)}: re-roll skips {sk.Title} for Depth {pr.Depth + 1}");
            }
            Save();
            _mod.Log($"endlessstrand {Name(player)}: re-roll, depth now {pr.Depth}");
            await Say(player, $"Strand re-rolled: Depth -{RerollCost} (now {pr.Depth}).", "Re-roll", "Warning");
        }
        lock (_runs) _runs.Remove(CharacterKey(player));
        await AutoOpen(player);
    }

    // In the hideout, after a clear: open the next Strand (free; an uncleared one needs the re-roll).
    async Task OpenNext(Player player)
    {
        Run? run;
        lock (_runs) run = _runs.GetValueOrDefault(CharacterKey(player));
        if (run is { Cleared: false }) { await Say(player, "Endless Strand: this Strand is still open (re-roll it for 1 Depth)."); return; }
        lock (_runs) _runs.Remove(CharacterKey(player));
        _mod.Log($"endlessstrand {Name(player)}: next Strand requested");
        await AutoOpen(player);
    }

    // "Portal to next" on the cleared pop-up: home (the hideout opens the next Strand), then straight through one portal.
    async Task PortalNext(Player player)
    {
        Run? run;
        lock (_runs) run = _runs.GetValueOrDefault(CharacterKey(player));
        if (!IsStrand(player) || !ClearedHere(player, run)) { await Say(player, "Endless Strand: clear the Strand first."); return; }
        if (RogueWaiting(player) > 0)   // Dec 13: the pick first (it would be lost in the next Strand); the card turns into Next Strand
        {
            string? why = await OpenRogueOffer(player);
            _mod.Log($"endlessstrand {Name(player)}: next with a pick waiting: {why ?? "window opened"}");
            return;
        }
        lock (_goNext) _goNext.Add(CharacterKey(player));
        _mod.Log($"endlessstrand {Name(player)}: portal to next");
        await Game.WarpToHideout(player, "Endless Strand: next Strand");
    }

    // "Portal Home" on the cleared pop-up (boss at the end of the map): back to the hideout, where the next Strand opens.
    async Task PortalHome(Player player)
    {
        Run? run;
        lock (_runs) run = _runs.GetValueOrDefault(CharacterKey(player));
        if (!IsStrand(player) || !ClearedHere(player, run)) { await Say(player, "Endless Strand: clear the Strand first."); return; }
        _mod.Log($"endlessstrand {Name(player)}: portal home");
        await Game.WarpToHideout(player, "Endless Strand: home");
    }

    async Task EnterMap(Player player, MapDevice.OpenMap map)
    {
        await Task.Delay(400, _stopping);
        if (player.Closed || player.LeavingArea || map.Left.Count == 0) return;
        string who = map.Owner is { Length: > 0 } o ? o : Name(player);
        if (MapDevice.TakePortal(who, map.Left[0], map.Run) is not var (taken, left)) { _mod.Log($"endlessstrand {Name(player)}: next portal not taken"); return; }
        _mod.Log($"endlessstrand {Name(player)}: straight into the next Strand ({left} portals left)");
        await Game.ChangeArea(player, new PendingTransfer(taken.Area.Hash16, taken.Instance, taken.Instance == 0, AtSpawn: true)
        {
            TransitionType = InstanceTransfer.TransitionMapPortal,
            Map = MapDevice.Run.Of(who, taken),
            Done = r => { if (r.Ok) MapDevice.Entered(taken, r.Instance); },
        }, "Endless Strand: next Strand");
    }

    void HookLoop(string id)
    {
        GameEvents.PlayerEntered.Add(id, async player =>
        {
            await EnsureHideout(player);     // first: everything below (and the warp home) needs it
            await GrantMilestones(player);   // catch-up: old characters, a login mid-run, /strand depth tests
            if (Game.OwnHideout(player))
            {
                _ = OfferAscendancy(player, 1500);
                await CheckLost(player);
                if (!player.Character.LeagueQuestFlags.Contains(Quests.League.UnlockedMapDevice))
                {
                    // Saves the flags and sends them: the device's Targetable needs UnlockedMapDevice on the client.
                    await Game.SetLeagueQuestFlags(player, [Quests.League.UnlockedMapDevice, Quests.League.UsedMapDevice]);
                    _mod.Log($"endlessstrand {Name(player)}: map device unlocked");
                    await Game.SpawnHideoutDevice(player);
                }
                if (!player.Character.LeagueQuestFlags.Contains(Quests.League.LillyHideoutUnlocked))
                {
                    // Hideout Lilly sells gems from level 1 here (her stock follows the level: see the league rules above).
                    await Game.SetLeagueQuestFlags(player, [Quests.League.LillyHideoutUnlocked]);
                    _mod.Log($"endlessstrand {Name(player)}: hideout Lilly unlocked");
                }
                int waitingNow = WaitingRewards(player).Count;
                if (waitingNow > 0 && KnownLece(player)) _ = Say(player, $"{waitingNow} quest reward{(waitingNow > 1 ? "s" : "")} waiting at Lilly.", "Lilly");
                _ = PushState(player);
                _ = AutoOpen(player);
                return;
            }
            if (IsStrand(player))
            {
                if (InEndless(player)) return;   // Endless mode runs its own zones (Zones), Dec 9 okay
                var p = Of(player);
                Run? run;
                lock (_runs) run = _runs.GetValueOrDefault(CharacterKey(player));
                if (run is { Cleared: false }) run.Entries++;
                string left = run is { Cleared: false } ? $" Portals left: {MapDevice.PortalCount - run.Entries}." : "";
                string bossLine = BossStrandHere(player) is { } bs ? $" BOSS STRAND: {bs.Title} waits in the fort at the end." : ChampionHere(player) is not null ? " CHAMPION STRAND" : "";
                await Say(player, $"Endless Strand: Depth {p.Depth + 1} (level {AreaLevel(player)}). Best: {p.Best}.{left}{bossLine} Next milestone: {NextMilestone(player)}.{Records(p)}");
                _ = PushState(player);
                if (p.Started == 0) { p.Started = DateTime.UtcNow.Ticks; Save(); }
                if (!p.Kit)
                {
                    p.Kit = true;
                    Save();
                    _ = StartingChest(player);
                }
                bool place;
                lock (_bossPlaced) place = _bossPlaced.Add(player.InstanceNumber);
                if (place) { _ = PlaceBoss(player); _ = PlaceChampion(player); }
                return;
            }
            if (InPinnacle(player)) return;   // pinnacle arenas (Pinnacles.cs) stay in the league
            if (HideoutCatalog.ByArea(player.Layout.Hash) is null)
            {
                _mod.Log($"endlessstrand {Name(player)}: {player.Layout.Id} is not part of the league, sending to the hideout");
                await Game.WarpToHideout(player, "Endless Strand: home is the hideout");
            }
        });

        // The device window (it always opens: the Portals module owns device clicks) is for re-rolling: Activate with any item in it
        // asks once, a second Activate within 5 s re-rolls the open Strand for 1 Depth. With no Strand open it opens the next.
        GameEvents.MapOpening.Add(id, request =>
        {
            if (request.Campaign) return;   // any item works as the key: the client shows Activate only with something in the device; nothing is used up
            var player = request.Player;
            if (StrandArea(player, StrandMap) is not { } area) return;
            var p = Of(player);
            Run? current;
            lock (_runs) current = _runs.GetValueOrDefault(CharacterKey(player));
            if (current is { Cleared: false })
            {
                if (DateTime.UtcNow > current.ConfirmUntil)
                {
                    current.ConfirmUntil = DateTime.UtcNow.AddSeconds(5);
                    request.Opening = null;
                    request.Reason = $"Strand {p.Depth + 1} is still open ({MapDevice.PortalCount - current.Entries} portals left). Press Activate again within 5 s to re-roll it for {RerollCost} Depth.";
                    return;
                }
                p.Depth = Math.Max(0, p.Depth - RerollCost);
                Save();
                _mod.Log($"endlessstrand {Name(player)}: re-rolled, depth now {p.Depth}");
            }
            area = StrandArea(player, StrandMapFor(player))!;   // favorite map (MapPick)
            lock (_runs) _runs[CharacterKey(player)] = new Run();
            request.Opening = new MapDevice.Opening(area, StrandMods(area.Level)) { ContentData = new Dictionary<string, string> { ["endlessstrand.depth"] = (p.Depth + 1).ToString() } };
            request.ConsumeSlots = [];
            request.Reason = "";
            _mod.Log($"endlessstrand {Name(player)}: device window -> Strand depth {p.Depth + 1} level {area.Level}");
        });

        // The Strand's boss: Depth +1, once per Strand instance.
        // A Boss Strand clears when the act boss's whole family is dead (the fort's Kraityn, if a pack brings him, doesn't count).
        GameEvents.MonsterKilled.Add(id, async kill =>
        {
            var player = kill.Player;
            if (!IsStrand(player) || InEndless(player)) return;   // Endless: Zones clears its zones
            var p = Of(player);
            if (p.ClearedInstance == player.InstanceNumber) return;
            if (ChampionHere(player) is { } champ)
            {
                if (!IsRunBoss(kill.Player, kill.Monster)) return;   // champions are extra rares; the fort boss is the finish
                await ClearRun(player, p, kill.Monster.Name, champ);
                return;
            }
            if (BossStrandHere(player) is { } act)
            {
                if (!InFamily(act, kill.Monster.VarietyId)) return;
                await Task.Delay(ActCheckMs, _stopping);
                if (player.Closed || p.ClearedInstance == player.InstanceNumber) return;
                List<string> alive;
                lock (player.Area.Monsters) alive = Game.InstanceMonsters(player).Where(m => !m.Dead && m.Life > 0 && m.Variety is { } v && InFamily(act, v.Id)).Select(m => m.Variety!.Id.Split('/')[^1]).ToList();
                if (alive.Count > 0) { _mod.Log($"endlessstrand {Name(player)}: act {act.Act} {kill.Monster.Name} killed, still alive: {string.Join(", ", alive)}"); return; }
                await ClearRun(player, p, kill.Monster.Name, act);
                return;
            }
            if (!IsRunBoss(kill.Player, kill.Monster)) return;
            await ClearRun(player, p, kill.Monster.Name, null);
        });

        // Fix (Dec 7): a boss killed without a player kill (a minion's hit, ...) fires no MonsterKilled, only its drop roll: if the
        // kill event hasn't cleared the Strand 1.5 s after the boss's drops, the drops clear it (Depth +1, exit portal).
        GameEvents.Drops.Add(id, drops =>
        {
            var player = drops.Player;
            if (!IsStrand(player) || InEndless(player) || !IsRunBoss(drops.Player, drops.Monster) || BossStrandHere(player) is not null) return;
            ulong here = player.InstanceNumber;
            string boss = drops.Monster.Name;
            _ = Task.Run(async () =>
            {
                await Task.Delay(1500, _stopping);
                var p = Of(player);
                if (player.Closed || player.InstanceNumber != here || p.ClearedInstance == here || !IsStrand(player)) return;
                _mod.Log($"endlessstrand {Name(player)}: boss {boss} died without a kill event: cleared from its drops");
                await ClearRun(player, p, boss, ChampionHere(player));
            });
        });

        // Waypoints are closed in the league: travel is the hideout and the Strand's portals.
        GameEvents.TravelRefusal.Add(id, (player, t) =>
            t.Map is null && t.TransitionType == InstanceTransfer.TransitionWaypoint && HideoutCatalog.ByArea(t.Area) is null
                ? "Endless Strand: waypoints are closed. Use your map device."
                : null);

        // The map is always the Strand; below level 68 its monsters are the campaign act's for the zone level, with the
        // campaign's magic/rare chances (core GameEvents.InstancePacks + AreaPacks.MapRarity).
        GameEvents.InstancePacks.Add(id, (player, area) =>
        {
            if ((area.AreaId != StrandMap && (InEndless(player) || !MapPicks.Any(m => m.Id == area.AreaId))) || !IsStrand(player)) return area;   // + a picked map (MapPick)
            int level = Game.MapRunOf(player)?.Area.Level ?? 0;
            var picked = BossStrandOf(player, level);
            lock (_here) _here[CharacterKey(player)] = picked;
            var champion = ChampionOf(player, level);
            lock (_champHere) _champHere[CharacterKey(player)] = champion;
            if (champion is not null)
                _mod.Log($"endlessstrand {Name(player)}: Champion Strand at level {level} ({(champion.Act > 0 ? $"act {champion.Act} ladder" : "repeat")})");
            if (picked is { } boss)
            {
                var rows = boss.Spawn.Select(s => Game.Monsters.Find(s)?.Row ?? -1).Where(r => r >= 0).ToList();
                if (rows.Count == boss.Spawn.Length) area = area with { Bosses = rows, Absent = new HashSet<int>() };
                _mod.Log($"endlessstrand {Name(player)}: Boss Strand act {boss.Act} ({boss.Title}) at level {level}: {(rows.Count == boss.Spawn.Length ? "fort boss replaced" : "variety missing, fort boss kept")}");
            }
            var acts = Acts();
            int i = Array.FindIndex(acts, a => level <= a.Top);
            if (level <= 0 || i < 0 || acts[i].Packs.Count == 0) return area;
            _mod.Log($"endlessstrand {Name(player)}: level {level} Strand uses Act {i + 1} monsters ({acts[i].Packs.Count} packs), campaign rarity");
            return area with { Scattered = acts[i].Packs, Pool = [], MapRarity = false };
        });
    }
}
