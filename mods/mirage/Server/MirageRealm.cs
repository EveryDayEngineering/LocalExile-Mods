using System.Globalization;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.Mirage;

/// <summary>Inside a mirage: the Astral Chain and its wardens, Zarokh's anomalies, the caches and the way back.</summary>
static class MirageRealm
{
    const int RealmSalt = 0x67650010;

    // ContentState keys of the mirage instance (they outlive a reload of the mod).
    const string KeyChain = "mirage.chain";           // "x,y"
    const string KeyAnomalies = "mirage.anomalies";   // "x,y;x,y;…"
    const string KeyJewel = "mirage.jewel";           // "x,y"
    const string KeyReturn = "mirage.return";         // ReturnLink: "area,instance,x,y"
    const string KeyBuilt = "mirage.built";           // the monsters and caches were made
    const string KeyWardens = "mirage.wardens";       // Astral Wardens alive
    const string KeyBroken = "mirage.broken";         // the anchors whose warden died: "0,2"
    const string KeyCaches = "mirage.caches";         // "chest|kind|tier|x|y|opened;…"
    const string KeyDone = "mirage.done";
    const string KeyRewards = "mirage.rewards";       // chain caches, counted when the Mirage was made (a reload keeps it)

    // The anchors around the chain (R15: (0,-20), (17,10), (-17,10)) and their wardens a few cells further out.
    static readonly (int X, int Y)[] AnchorOffsets = [(0, -20), (17, 10), (-17, 10)];

    sealed class Cache(string chest, string kind, int tier, (int X, int Y) at, bool opened)
    {
        public string Chest { get; } = chest;
        public string Kind { get; } = kind;
        public int Tier { get; } = tier;
        public (int X, int Y) At { get; } = at;
        public bool Opened { get; set; } = opened;
        public SharedObject? Object { get; set; }

        public override string ToString() => $"{Chest}|{Kind}|{Tier}|{At.X}|{At.Y}|{(Opened ? 1 : 0)}";

        public static Cache? Parse(string text)
        {
            var p = text.Split('|');
            return p.Length == 6 && int.TryParse(p[2], out int tier) && int.TryParse(p[3], out int x) && int.TryParse(p[4], out int y)
                ? new(p[0], p[1], tier, (x, y), p[5] == "1") : null;
        }
    }

    sealed class State
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public bool Built;
        public SharedObject? Exit;
        public SharedObject? Chain;
        public readonly SharedObject?[] Anchors = new SharedObject?[AnchorOffsets.Length];
        public readonly Dictionary<uint, int> Wardens = [];   // object id → anchor index
        public readonly HashSet<uint> Seen = [];               // warden kills counted by variety (after a reload)
        public readonly List<Cache> Caches = [];
        public bool Complete;
    }

    static readonly ConditionalWeakTable<InstanceState, State> States = new();

    static (int X, int Y)? Cell(string? text)
    {
        var parts = (text ?? "").Split(',');
        return parts.Length == 2 && int.TryParse(parts[0], out int x) && int.TryParse(parts[1], out int y) ? (x, y) : null;
    }

    static string Text((int X, int Y) at) => $"{at.X},{at.Y}";

    static string Get(InstanceState instance, string key) => instance.ContentState.GetValueOrDefault(key) ?? "";

    static int Stat(InstanceState instance, uint stat) => instance.KeptAreaStats?.GetValueOrDefault(stat) ?? 0;

    /// <summary>The wish the mirage was made with (its FaridunWishes row), from the copy's logging stat.</summary>
    static int WishRow(InstanceState instance) => Stat(instance, MirageData.StatWishIndex) - 1;

    static HashSet<int> Broken(InstanceState instance) =>
        [.. Get(instance, KeyBroken).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => int.TryParse(s, out int v) ? v : -1)];

    /// <summary>The player's mirage has objects this load of the mod has not made yet (after a reload).</summary>
    public static bool NeedsBuild(Player player) =>
        player.Instance is { } instance && MirageSource.IsMirage(player) && (!States.TryGetValue(instance, out var state) || !state.Built);

    // ── A new mirage instance: where things go ─────────────────────────────────────────────────────────────────

    public static void Populated(AreaPopulated area)
    {
        var player = area.Player;
        if (player.Instance is not { } instance || !MirageSource.IsMirage(player) || instance.ContentState.ContainsKey(KeyChain)) return;
        if (MirageSource.TakeLink(player.InstanceNumber) is { } link) instance.ContentState[KeyReturn] = link.ToString();
        var rng = new Random(area.Seed ^ RealmSalt);
        var taken = new List<(int X, int Y)>(area.Taken);
        (int X, int Y)? Spot()
        {
            var spot = AreaPopulation.EncounterSpot(area, taken, rng);
            if (spot is { } s) taken.Add(s);
            return spot;
        }
        instance.ContentState[KeyChain] = Spot() is { } chain ? Text(chain) : "";
        var tuning = MirageTuning.For(instance.KeptAreaStats);
        int anomalies = tuning.Anomalies(MirageMod.Settings.zarokh_anomalies + Stat(instance, MirageData.StatZarokhPacks));
        var spots = new List<string>();
        for (int i = 0; i < anomalies; i++)
            if (Spot() is { } s) spots.Add(Text(s));
        instance.ContentState[KeyAnomalies] = string.Join(';', spots);
        if (JewelTier(instance) > 0 && Spot() is { } jewel) instance.ContentState[KeyJewel] = Text(jewel);
        instance.ContentState[KeyRewards] = tuning.ChainCaches.ToString(CultureInfo.InvariantCulture);
        MirageMod.Log($"{CharacterName(player)}: a Mirage of {player.Layout.Id}: chain at "
            + $"{(Get(instance, KeyChain) is { Length: > 0 } c ? c : "nowhere")}, {spots.Count} anomalies, wish row {WishRow(instance)}; {tuning}");
    }

    static int JewelTier(InstanceState instance) =>
        Stat(instance, MirageData.StatJewelGold) > 0 ? 3
        : Stat(instance, MirageData.StatJewelSilver) > 0 ? 2
        : Stat(instance, MirageData.StatJewelBronze) > 0 ? 1 : 0;

    // ── Building (once per instance and load of the mod) and each arrival ──────────────────────────────────────

    public static async Task Generated(Player player)
    {
        if (player.Instance is not { } instance || !MirageSource.IsMirage(player)) return;
        await Build(player, instance);
    }

    public static async Task Entered(Player player)
    {
        if (player.Instance is not { } instance || !MirageSource.IsMirage(player)) return;
        await AreaEnvironments.Set(player, "mirage", MirageData.MirageEnvironment, 0f, "0x1cb Mirage environment");
        var state = await Build(player, instance);
        List<SharedObject> objects;
        lock (state.Caches)
            objects = [.. new[] { state.Exit, state.Chain }.Concat(state.Anchors).Concat(state.Caches.Select(c => c.Object))
                .OfType<SharedObject>()];
        foreach (var obj in objects) MirageObjects.Block(player, obj);
        // What an earlier player could not finish (it left during the chain's break): the reward cache, the chain's removal.
        if (state.Complete)
        {
            await MakeCaches(player, instance, state);
            if (state.Chain is { Removed: false } chain) MirageObjects.Remove(instance, chain);
        }
    }

    static async Task<State> Build(Player player, InstanceState instance)
    {
        var state = States.GetValue(instance, _ => new State());
        bool breakNow = false;
        await state.Gate.WaitAsync();
        try
        {
            if (state.Built || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return state;
            state.Built = true;
            bool first = instance.SetState(KeyBuilt);
            state.Complete = Get(instance, KeyDone) == "1";
            byte level = MirageSource.Level(player);
            var rng = new Random(AreaPopulation.PopulationSeed(player.Layout.Hash, player.Seed) ^ RealmSalt ^ 1);

            // The way out: a Djinn portal a few cells from the arrival.
            var exitAt = MirageObjects.Walkable(player, (player.Layout.SpawnX + 10, player.Layout.SpawnY + 10));
            if (MirageObjects.Describe(MirageData.Portal, exitAt.X, exitAt.Y, clickable: true, ("ready", 1)) is { } exit
                && await MirageObjects.Create(player, exit, $"Mirage: the way back at ({exitAt.X}, {exitAt.Y})"))
                state.Exit = exit;

            if (!state.Complete && Cell(Get(instance, KeyChain)) is { } chainAt)
                breakNow = await BuildChain(player, instance, state, chainAt, level, spawn: first);
            else if (first && !state.Complete)
                breakNow = true;   // no spot for the chain: nothing to break

            if (first)
            {
                var tuning = MirageTuning.For(instance.KeptAreaStats);
                var caches = new List<Cache>();
                foreach (var text in Get(instance, KeyAnomalies).Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (Cell(text) is not { } at) continue;
                    await MirageSource.SpawnPack(player, MirageData.ZarokhPacks[rng.Next(MirageData.ZarokhPacks.Length)], at, level, rng,
                        tuning.AnomalyRarity);
                    if (rng.Next(100) < tuning.CacheChance)
                    {
                        var (chest, kind, tier) = MirageCaches.Minor(rng);
                        caches.Add(new(chest, kind, tier, MirageObjects.Walkable(player, (at.X + 4, at.Y + 4)), false));
                    }
                }
                if (JewelTier(instance) is > 0 and var jewelTier && Cell(Get(instance, KeyJewel)) is { } jewelAt)
                {
                    string chest = jewelTier switch { 1 => MirageData.JewelCacheBronze, 2 => MirageData.JewelCacheSilver, _ => MirageData.JewelCacheGold };
                    caches.Add(new(chest, "Jewel", jewelTier, jewelAt, false));
                }
                lock (state.Caches)
                {
                    state.Caches.AddRange(caches);
                    Save(instance, state);
                }
            }
            else
                lock (state.Caches)
                    state.Caches.AddRange(Get(instance, KeyCaches).Split(';', StringSplitOptions.RemoveEmptyEntries)
                        .Select(Cache.Parse).OfType<Cache>());
            await MakeCaches(player, instance, state);
        }
        catch (Exception e) when (e is not (IOException or ObjectDisposedException or OperationCanceledException))
        {
            MirageMod.Log($"{CharacterName(player)}: the Mirage could not be built: {e}");
        }
        finally { state.Gate.Release(); }
        if (breakNow) _ = MirageSource.Settle(Complete(player, instance, state));
        return state;
    }

    /// <summary>The chain, its anchors (as broken as they are) and, the first time, its wardens; true when none could be spawned.</summary>
    static async Task<bool> BuildChain(Player player, InstanceState instance, State state, (int X, int Y) at, byte level, bool spawn)
    {
        var broken = Broken(instance);
        int alive = spawn ? AnchorOffsets.Length : int.TryParse(Get(instance, KeyWardens), out int w) ? w : 0;
        if (MirageObjects.Describe(MirageData.Chain, at.X, at.Y, clickable: false) is { States.Names: { Count: > 0 } names })
        {
            // R15: the first state counts the wardens left (3 → 0).
            var chain = MirageObjects.Describe(MirageData.Chain, at.X, at.Y, clickable: false, (names[0], alive));
            if (chain is not null && await MirageObjects.Create(player, chain, $"Mirage: the Astral Chain at ({at.X}, {at.Y})"))
                state.Chain = chain;
        }
        var guard = Monsters.Find(MirageData.ChainGuard) is { Supported: true } g ? g : null;
        try
        {
            for (int i = 0; i < AnchorOffsets.Length; i++)
            {
                var (dx, dy) = AnchorOffsets[i];
                var anchorAt = MirageObjects.Walkable(player, (at.X + dx, at.Y + dy));
                if (MirageObjects.Describe(MirageData.Anchor, anchorAt.X, anchorAt.Y, clickable: false,
                        ("connect_chain", 1), ("anomaly_broken", broken.Contains(i) ? 2 : 1)) is { } anchor
                    && await MirageObjects.Create(player, anchor, $"Mirage: an Astral Chain anchor at ({anchorAt.X}, {anchorAt.Y})"))
                    state.Anchors[i] = anchor;
                if (!spawn || guard is null) continue;
                double length = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
                var wardenAt = MirageObjects.Walkable(player,
                    (anchorAt.X + (int)Math.Round(dx / length * 6), anchorAt.Y + (int)Math.Round(dy / length * 6)));
                uint id = await SpawnMonster(player, guard, level, MonsterRarity.Rare, wardenAt.X, wardenAt.Y, alone: false,
                    placement: MonsterPlacement.Established, instanceOwned: true);
                if (id != 0) lock (state.Wardens) state.Wardens[id] = i;
            }
        }
        finally
        {
            if (spawn)
                lock (state.Wardens)
                {
                    alive = state.Wardens.Count;
                    instance.ContentState[KeyWardens] = alive.ToString();
                    // An anchor without its warden is broken already.
                    var guarded = state.Wardens.Values.ToHashSet();
                    instance.ContentState[KeyBroken] = string.Join(',', Enumerable.Range(0, AnchorOffsets.Length).Where(i => !guarded.Contains(i)));
                }
        }
        if (spawn && alive < AnchorOffsets.Length)
        {
            var guarded = Broken(instance);
            for (int i = 0; i < AnchorOffsets.Length; i++)
                if (guarded.Contains(i) && state.Anchors[i] is { } anchor) await MirageObjects.SetStates(player, anchor, ("anomaly_broken", 2));
            if (state.Chain is { States.Names: { Count: > 0 } names2 } chain) await MirageObjects.SetStates(player, chain, (names2[0], alive));
        }
        if (alive > 0) return false;
        MirageMod.Log($"{CharacterName(player)}: no Astral Wardens live; the chain breaks");
        return true;
    }

    static void Save(InstanceState instance, State state) =>
        instance.ContentState[KeyCaches] = string.Join(';', state.Caches.Select(c => c.ToString()));

    /// <summary>Makes the caches that have no object yet (unopened ones; after a reload too).</summary>
    static async Task MakeCaches(Player player, InstanceState instance, State state)
    {
        List<Cache> pending;
        lock (state.Caches) pending = [.. state.Caches.Where(c => c.Object is null && !c.Opened)];
        foreach (var cache in pending)
        {
            if (MirageObjects.DescribeChest(cache.Chest, cache.At.X, cache.At.Y) is not { } obj) continue;
            lock (state.Caches)
            {
                if (cache.Object is not null) continue;
                cache.Object = obj;
            }
            if (!await MirageObjects.Create(player, obj, $"Mirage: {cache.Chest} at ({cache.At.X}, {cache.At.Y})"))
                lock (state.Caches) cache.Object = null;
        }
    }

    // ── The wardens die: the chain breaks ──────────────────────────────────────────────────────────────────────

    public static async Task Killed(MonsterKill kill)
    {
        var player = kill.Player;
        if (player.Instance is not { } instance || !MirageSource.IsMirage(player) || !States.TryGetValue(instance, out var state)) return;
        int anchor, left;
        lock (state.Wardens)
        {
            uint id = kill.Monster.ObjectId;
            int alive = int.TryParse(Get(instance, KeyWardens), out int w) ? w : 0;
            var broken = Broken(instance);
            if (id != 0 && state.Wardens.Remove(id, out anchor)) { }
            // After a reload the ids are gone: a warden still alive is known by its variety, and breaks the next anchor.
            else if (state.Wardens.Count == 0 && alive > 0 && kill.Monster.VarietyId == Monsters.Find(MirageData.ChainGuard)?.Id
                     && (id == 0 || state.Seen.Add(id)))
                anchor = Enumerable.Range(0, AnchorOffsets.Length).FirstOrDefault(i => !broken.Contains(i), -1);
            else return;
            left = Math.Max(0, alive - 1);
            instance.ContentState[KeyWardens] = left.ToString();
            if (anchor >= 0) broken.Add(anchor);
            instance.ContentState[KeyBroken] = string.Join(',', broken.Where(i => i >= 0).Order());
        }
        if (anchor >= 0 && anchor < state.Anchors.Length && state.Anchors[anchor] is { } broke)
            await MirageObjects.SetStates(player, broke, ("connect_chain", 1), ("anomaly_broken", 2));
        if (state.Chain is { States.Names: { Count: > 0 } names } chain)
            await MirageObjects.SetStates(player, chain, (names[0], left));
        // In the background: the reward waits on the area clock, and the kill path must not.
        if (left == 0) _ = MirageSource.Settle(Complete(player, instance, state));
    }

    static async Task Complete(Player player, InstanceState instance, State state)
    {
        lock (state)
        {
            if (state.Complete) return;
            state.Complete = true;
        }
        instance.ContentState[KeyDone] = "1";
        if (MirageSource.SourceOf(player.InstanceNumber) is { } source) source.ContentState[MirageSource.KeyComplete] = "1";
        MirageMod.Log($"{CharacterName(player)}: MIRAGE COMPLETE in {player.Layout.Id}");
        // R15: the reward cache appears at the chain a moment later, and the chain goes ~2 s after that. The cache is kept
        // first, so whoever enters next gets it if nobody is here to see it made.
        var at = state.Chain is { } chain ? (chain.X, chain.Y) : Cell(Get(instance, KeyChain)) ?? (player.Layout.SpawnX, player.Layout.SpawnY);
        // The first beside the chain as in 3.30; more (the setting, a map's stat) in a ring around it.
        int count = int.TryParse(Get(instance, KeyRewards), NumberStyles.Integer, CultureInfo.InvariantCulture, out var kept)
            ? Math.Clamp(kept, 0, MirageTuning.MaxChainCaches)
            : MirageTuning.For(instance.KeptAreaStats).ChainCaches;
        var rewards = new List<Cache>();
        for (int i = 0; i < count; i++)
        {
            double angle = Math.PI / 4 + Math.PI * 2 * i / Math.Max(1, count);
            var cell = MirageObjects.Walkable(player, (at.Item1 + (int)Math.Round(Math.Cos(angle) * 11), at.Item2 + (int)Math.Round(Math.Sin(angle) * 11)));
            rewards.Add(new Cache(MirageData.ChainCache, "Currency", 2, cell, false));
        }
        lock (state.Caches)
        {
            state.Caches.AddRange(rewards);
            Save(instance, state);
        }
        foreach (var member in MirageObjects.Members(player).ToList())
            await MirageSource.Quietly(() => Send(member, InstanceRulesets.Data(MirageData.RulesetRow, [MirageData.OpComplete]),
                "0x2c9 FaridunRules op 2: mirage complete"));

        if (await Present(player, instance, 0.3) is not { } maker) return;
        await MakeCaches(maker, instance, state);
        if (await Present(maker, instance, 1.7) is null) return;
        if (state.Chain is { } gone) MirageObjects.Remove(instance, gone);
    }

    /// <summary>Waits on a player of the instance, then gives one still in it (null when none is).</summary>
    static async Task<Player?> Present(Player player, InstanceState instance, double seconds)
    {
        if (!player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance)) await AreaDelay(player, seconds);
        if (!player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance)) return player;
        return instance.InGamePlayers().FirstOrDefault();
    }

    // ── Clicks: the caches and the way back ────────────────────────────────────────────────────────────────────

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (use.SkillId == MirageData.ReturnSkill)
        {
            if (use.TargetId == player.Id && MirageSource.IsMirage(player)) await ReturnToEntrance(player, use, requestedAt);
            return true;
        }
        if (player.Instance is not { } instance || !States.TryGetValue(instance, out var state)) return false;
        if (state.Exit is { } exit && exit.Id == use.TargetId)
        {
            if (await MirageCaches.WalkUp(player, use, requestedAt, exit)) await Leave(player);
            return true;
        }
        Cache? hit;
        lock (state.Caches) hit = state.Caches.FirstOrDefault(c => c.Object is { } o && o.Id == use.TargetId);
        if (hit is not { Object: { } obj }) return false;
        if (!await MirageCaches.WalkUp(player, use, requestedAt, obj)) return true;
        if (await MirageCaches.Open(player, obj, hit.Kind, hit.Tier))
            lock (state.Caches)
            {
                hit.Opened = true;
                Save(instance, state);
            }
        return true;
    }

    public static async Task Leave(Player player)
    {
        var instance = player.Instance;
        var link = ReturnLink.Parse(instance?.ContentState.GetValueOrDefault(KeyReturn)) ?? MirageSource.TakeLink(player.InstanceNumber);
        bool back = link is not null && !await AreaInstances.Gone(player, link.Area, link.Instance);
        PendingTransfer transfer = back
            ? new PendingTransfer(link!.Area, link.Instance, false, ArriveAt: (link.X, link.Y))
            : ExpiredMapFallbackTransfer(player);
        MirageMod.Log($"{CharacterName(player)}: leaves the Mirage{(back ? " for its map" : "; its map is gone")}");
        await ChangeArea(player, transfer, "leaves the Mirage");
    }

    // ── F7: Return to Mirage Portal ────────────────────────────────────────────────────────────────────────────

    /// <summary>The skill in every mirage (GameEvents.GrantedSkills: the skill list is built once per area).</summary>
    /// The handler runs on every skill list and stat refresh: the skill is made once per catalog.
    public static IReadOnlyList<GrantedSkill> Skills(Player player) =>
        MirageSource.IsMirage(player)
            ? ReturnSkills.GetValue(SkillsFor(player), c => c.Find(MirageData.ReturnSkill, MirageData.ReturnEffect, 1) is { } s ? [s] : [])
            : [];

    static readonly ConditionalWeakTable<SkillCatalog, GrantedSkill[]> ReturnSkills = new();

    /// <summary>
    /// F7: a one-second cast on the spot (a move or a hit cancels it), then a fade to the entrance, beside the way back
    /// (3.30: the server's 0xcb fade to the arrival point half a second after the cast).
    /// </summary>
    static async Task ReturnToEntrance(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        var instance = player.Instance;
        var here = player.Walk.Position(AreaTime(player));
        if (!TryBeginObjectWalk(player, requestedAt, here.X, here.Y, 1000, out var walk))
        {
            // Refused (dead, frozen, leaving): end a cast the client already shows.
            if (use.Started) await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
            return;
        }
        var (action, _, from, _, _) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, from.X, from.Y, from.X, from.Y,
                use.SkillId, use.Sequence, use.Flags, targetObjectId: player.Id), "0x01ab Return to Mirage Portal",
                still: () => PlayerActionCurrent(player, action));
        await AreaDelay(player, MirageData.ReturnCastSeconds);
        if (!PlayerActionCurrent(player, action) || !ReferenceEquals(player.Instance, instance)) return;
        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
        (int X, int Y) to = States.TryGetValue(instance, out var state) && state.Exit is { } exit
            ? MirageObjects.Walkable(player, (exit.X - 6, exit.Y - 6))
            : (player.Layout.SpawnX, player.Layout.SpawnY);
        // A newer cast (F7 again during the fade) takes over: this one does not move the player again.
        if (await FadeTeleportPlayer(player, to, "Return to Mirage Portal",
                still: () => ReferenceEquals(player.Instance, instance) && player.ActionCount == action))
            MirageMod.Log($"{CharacterName(player)}: returns to the Mirage's entrance ({to.X}, {to.Y})");
    }

    // ── Unload ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Removes the objects; the next load makes them again from the instances' ContentState.</summary>
    public static void Clear()
    {
        foreach (var (instance, state) in States)
        {
            List<SharedObject> objects;
            lock (state.Caches)
                objects = [.. new[] { state.Exit, state.Chain }.Concat(state.Anchors).Concat(state.Caches.Select(c => c.Object))
                    .OfType<SharedObject>()];
            foreach (var obj in objects) MirageObjects.Remove(instance, obj);
        }
        States.Clear();
    }
}
