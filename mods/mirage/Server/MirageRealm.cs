using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.Mirage;

/// <summary>Inside a mirage: the Astral Chain and its wardens, Zarokh's anomalies, the caches and the way back.</summary>
static class MirageRealm
{
    const int RealmSalt = 0x67650010;

    // ContentState keys of the mirage instance.
    const string KeyChain = "mirage.chain";           // "x,y"
    const string KeyAnomalies = "mirage.anomalies";   // "x,y;x,y;…"
    const string KeyJewel = "mirage.jewel";           // "x,y"
    const string KeyBuilt = "mirage.built";
    const string KeyDone = "mirage.done";

    // The anchors around the chain (R15: (0,-20), (17,10), (-17,10)) and their wardens a few cells further out.
    static readonly (int X, int Y)[] AnchorOffsets = [(0, -20), (17, 10), (-17, 10)];

    sealed class State
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public bool Built;
        public SharedObject? Exit;
        public SharedObject? Chain;
        public readonly List<SharedObject> Anchors = [];
        public readonly Dictionary<uint, int> Wardens = [];   // object id → anchor index
        public readonly List<(SharedObject Cache, string Kind, int Tier)> Caches = [];
        public bool Complete;
    }

    static readonly ConditionalWeakTable<InstanceState, State> States = new();

    static (int X, int Y)? Cell(string text)
    {
        var parts = text.Split(',');
        return parts.Length == 2 && int.TryParse(parts[0], out int x) && int.TryParse(parts[1], out int y) ? (x, y) : null;
    }

    static string Text((int X, int Y) at) => $"{at.X},{at.Y}";

    static int Stat(InstanceState instance, uint stat) => instance.KeptAreaStats?.GetValueOrDefault(stat) ?? 0;

    /// <summary>The wish the mirage was made with (its FaridunWishes row), from the copy's logging stat.</summary>
    static int WishRow(InstanceState instance) => Stat(instance, MirageData.StatWishIndex) - 1;

    // ── A new mirage instance: where things go ─────────────────────────────────────────────────────────────────

    public static void Populated(AreaPopulated area)
    {
        var player = area.Player;
        if (player.Instance is not { } instance || !MirageSource.IsMirage(player) || instance.ContentState.ContainsKey(KeyChain)) return;
        var rng = new Random(area.Seed ^ RealmSalt);
        var taken = new List<(int X, int Y)>(area.Taken);
        (int X, int Y)? Spot()
        {
            var spot = AreaPopulation.EncounterSpot(area, taken, rng);
            if (spot is { } s) taken.Add(s);
            return spot;
        }
        if (Spot() is { } chain) instance.ContentState[KeyChain] = Text(chain);
        int anomalies = MirageMod.Settings.zarokh_anomalies + Stat(instance, MirageData.StatZarokhPacks);
        var spots = new List<string>();
        for (int i = 0; i < anomalies; i++)
            if (Spot() is { } s) spots.Add(Text(s));
        instance.ContentState[KeyAnomalies] = string.Join(';', spots);
        if (JewelTier(instance) > 0 && Spot() is { } jewel) instance.ContentState[KeyJewel] = Text(jewel);
        MirageMod.Log($"{CharacterName(player)}: a Mirage of {player.Layout.Id}: chain at "
            + $"{instance.ContentState.GetValueOrDefault(KeyChain) ?? "nowhere"}, {spots.Count} anomalies, wish row {WishRow(instance)}");
    }

    static int JewelTier(InstanceState instance) =>
        Stat(instance, MirageData.StatJewelGold) > 0 ? 3
        : Stat(instance, MirageData.StatJewelSilver) > 0 ? 2
        : Stat(instance, MirageData.StatJewelBronze) > 0 ? 1 : 0;

    // ── Building (once per instance) and each arrival ──────────────────────────────────────────────────────────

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
        foreach (var obj in new[] { state.Exit, state.Chain }.Concat(state.Anchors))
            if (obj is not null) MirageObjects.Block(player, obj);
        foreach (var (cache, _, _) in state.Caches) MirageObjects.Block(player, cache);
    }

    static async Task<State> Build(Player player, InstanceState instance)
    {
        var state = States.GetValue(instance, _ => new State());
        await state.Gate.WaitAsync();
        try
        {
            if (state.Built || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return state;
            state.Built = true;
            bool first = instance.SetState(KeyBuilt);
            state.Complete = instance.ContentState.GetValueOrDefault(KeyDone) == "1";
            byte level = MirageSource.Level(player);
            var rng = new Random(AreaPopulation.PopulationSeed(player.Layout.Hash, player.Seed) ^ RealmSalt ^ 1);

            // The way out: a Djinn portal a few cells from the arrival.
            var exitAt = MirageObjects.Walkable(player, (player.Layout.SpawnX + 10, player.Layout.SpawnY + 10));
            if (MirageObjects.Describe(MirageData.Portal, exitAt.X, exitAt.Y, clickable: true, ("ready", 1)) is { } exit
                && await MirageObjects.Create(player, exit, $"Mirage: the way back at ({exitAt.X}, {exitAt.Y})"))
                state.Exit = exit;

            if (!state.Complete && Cell(instance.ContentState.GetValueOrDefault(KeyChain) ?? "") is { } chainAt)
                await BuildChain(player, state, chainAt, level, spawn: first);

            if (!first) return state;   // after a reload: the monsters live on; the caches are not made twice

            foreach (var text in (instance.ContentState.GetValueOrDefault(KeyAnomalies) ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                if (Cell(text) is not { } at) continue;
                await MirageSource.SpawnPack(player, MirageData.ZarokhPacks[rng.Next(MirageData.ZarokhPacks.Length)], at, level, rng);
                if (rng.Next(100) < MirageMod.Settings.cache_chance)
                {
                    var (chest, kind, tier) = MirageCaches.Minor(rng);
                    await AddCache(player, state, chest, kind, tier, MirageObjects.Walkable(player, (at.X + 4, at.Y + 4)));
                }
            }
            if (JewelTier(instance) is > 0 and var jewelTier && Cell(instance.ContentState.GetValueOrDefault(KeyJewel) ?? "") is { } jewelAt)
            {
                string chest = jewelTier switch { 1 => MirageData.JewelCacheBronze, 2 => MirageData.JewelCacheSilver, _ => MirageData.JewelCacheGold };
                await AddCache(player, state, chest, "Jewel", jewelTier, jewelAt);
            }
            return state;
        }
        finally { state.Gate.Release(); }
    }

    static async Task BuildChain(Player player, State state, (int X, int Y) at, byte level, bool spawn)
    {
        if (MirageObjects.Describe(MirageData.Chain, at.X, at.Y, clickable: false) is { } chain
            && chain.States?.Names is { Count: > 0 } names)
        {
            // R15: the first state counts the wardens left (3 → 0).
            var described = MirageObjects.Describe(MirageData.Chain, at.X, at.Y, clickable: false, (names[0], AnchorOffsets.Length));
            if (described is not null && await MirageObjects.Create(player, described, $"Mirage: the Astral Chain at ({at.X}, {at.Y})"))
                state.Chain = described;
        }
        var guard = Monsters.Find(MirageData.ChainGuard) is { Supported: true } g ? g : null;
        for (int i = 0; i < AnchorOffsets.Length; i++)
        {
            var (dx, dy) = AnchorOffsets[i];
            var anchorAt = MirageObjects.Walkable(player, (at.X + dx, at.Y + dy));
            if (MirageObjects.Describe(MirageData.Anchor, anchorAt.X, anchorAt.Y, clickable: false,
                    ("connect_chain", 1), ("anomaly_broken", 1)) is { } anchor
                && await MirageObjects.Create(player, anchor, $"Mirage: an Astral Chain anchor at ({anchorAt.X}, {anchorAt.Y})"))
                state.Anchors.Add(anchor);
            if (!spawn || guard is null) continue;
            double length = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
            var wardenAt = MirageObjects.Walkable(player,
                (anchorAt.X + (int)Math.Round(dx / length * 6), anchorAt.Y + (int)Math.Round(dy / length * 6)));
            uint id = await SpawnMonster(player, guard, level, MonsterRarity.Rare, wardenAt.X, wardenAt.Y, alone: false,
                placement: MonsterPlacement.Established, instanceOwned: true);
            if (id != 0) lock (state.Wardens) state.Wardens[id] = state.Anchors.Count - 1;
        }
        if (spawn && state.Wardens.Count == 0)
            MirageMod.Log($"{CharacterName(player)}: no Astral Wardens could be spawned; the chain breaks when entered");
    }

    static async Task AddCache(Player player, State state, string chest, string kind, int tier, (int X, int Y) at)
    {
        if (MirageObjects.DescribeChest(chest, at.X, at.Y) is not { } cache) return;
        if (await MirageObjects.Create(player, cache, $"Mirage: {chest} at ({at.X}, {at.Y})"))
            lock (state.Caches) state.Caches.Add((cache, kind, tier));
    }

    // ── The wardens die: the chain breaks ──────────────────────────────────────────────────────────────────────

    public static async Task Killed(MonsterKill kill)
    {
        var player = kill.Player;
        if (player.Instance is not { } instance || !States.TryGetValue(instance, out var state)) return;
        int anchor, left;
        lock (state.Wardens)
        {
            if (!state.Wardens.Remove(kill.Monster.ObjectId, out anchor)) return;
            left = state.Wardens.Count;
        }
        if (anchor >= 0 && anchor < state.Anchors.Count)
            await MirageObjects.SetStates(player, state.Anchors[anchor], ("connect_chain", 1), ("anomaly_broken", 2));
        if (state.Chain is { States.Names: { Count: > 0 } names } chain)
            await MirageObjects.SetStates(player, chain, (names[0], left));
        if (left == 0) await Complete(player, instance, state);
    }

    static async Task Complete(Player player, InstanceState instance, State state)
    {
        lock (state)
        {
            if (state.Complete) return;
            state.Complete = true;
        }
        instance.ContentState[KeyDone] = "1";
        if (MirageSource.Links.TryGetValue(player.InstanceNumber, out var link) && link.Source.TryGetTarget(out var source))
            source.ContentState[MirageSource.KeyComplete] = "1";
        MirageMod.Log($"{CharacterName(player)}: MIRAGE COMPLETE in {player.Layout.Id}");
        await MirageObjects.Broadcast(player, InstanceRulesets.Data(MirageData.RulesetRow, [MirageData.OpComplete]),
            "0x2c9 FaridunRules op 2: mirage complete");
        if (state.Chain is not { } chain) return;
        await AreaDelay(player, 0.3);
        var cacheAt = MirageObjects.Walkable(player, (chain.X + 8, chain.Y + 8));
        await AddCache(player, state, MirageData.ChainCache, "Currency", 2, cacheAt);
        await AreaDelay(player, 1.7);
        MirageObjects.Remove(instance, chain);
    }

    // ── Clicks: the caches and the way back ────────────────────────────────────────────────────────────────────

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance || !States.TryGetValue(instance, out var state)) return false;
        if (state.Exit is { } exit && exit.Id == use.TargetId)
        {
            if (await MirageCaches.WalkUp(player, use, requestedAt, exit)) await Leave(player);
            return true;
        }
        (SharedObject Cache, string Kind, int Tier)? hit = null;
        lock (state.Caches)
            foreach (var entry in state.Caches)
                if (entry.Cache.Id == use.TargetId) { hit = entry; break; }
        if (hit is not { } found) return false;
        if (await MirageCaches.WalkUp(player, use, requestedAt, found.Cache))
            await MirageCaches.Open(player, found.Cache, found.Kind, found.Tier);
        return true;
    }

    public static async Task Leave(Player player)
    {
        PendingTransfer transfer;
        if (MirageSource.Links.TryGetValue(player.InstanceNumber, out var link)
            && !await AreaInstances.Gone(player, link.Area, link.Instance))
            transfer = new PendingTransfer(link.Area, link.Instance, false, ArriveAt: (link.X, link.Y));
        else transfer = ExpiredMapFallbackTransfer(player);
        MirageMod.Log($"{CharacterName(player)}: leaves the Mirage");
        await ChangeArea(player, transfer, "leaves the Mirage");
    }

    // ── Unload ─────────────────────────────────────────────────────────────────────────────────────────────────

    public static void Clear()
    {
        foreach (var (instance, state) in States)
        {
            foreach (var obj in new[] { state.Exit, state.Chain }.Concat(state.Anchors).Concat(state.Caches.Select(c => c.Cache)))
                if (obj is not null) MirageObjects.Remove(instance, obj);
        }
        States.Clear();
    }
}
