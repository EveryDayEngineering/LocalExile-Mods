using System.Globalization;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.Mirage;

/// <summary>Inside a mirage: the Astral Chain and its wardens, Zarokh's anomalies, the caches and the way back.</summary>
static class MirageRealm
{
    const int RealmSalt = 0x67650010;

    // ContentState keys of the mirage instance (they outlive a reload of the mod).
    const string KeyChain = "mirage.chain";           // "x,y"
    const string KeyChainAt = "mirage.chainat";       // "x,y": where the broken anchors pulled the chain (R15)
    const string KeyAnomalies = "mirage.anomalies";   // "x,y;x,y;…"
    const string KeyTriggered = "mirage.triggered";   // the anomalies woken: "0,3"
    const string KeyWakes = "mirage.wakes";           // its anomalies wake on approach (a Mirage made before spawned them all)
    const string KeyZarokh = "mirage.zarokh";         // Zarokh spoke at the first anomaly
    const string KeyJewel = "mirage.jewel";           // "x,y"
    const string KeyReturn = "mirage.return";         // ReturnLink
    const string KeyBuilt = "mirage.built";           // the monsters and caches were made
    const string KeyWardens = "mirage.wardens";       // Astral Wardens alive
    const string KeyBroken = "mirage.broken";         // the anchors whose warden died: "0,2"
    const string KeyCaches = "mirage.caches";         // "chest|kind|tier|x|y|opened;…"
    const string KeyDone = "mirage.done";
    const string KeyRewards = "mirage.rewards";       // chain caches, counted when the Mirage was made (a reload keeps it)

    // The anchors around the chain (R15: (0,-20), (17,10), (-17,10)) and their wardens a few cells further out.
    static readonly (int X, int Y)[] AnchorOffsets = [(0, -20), (17, 10), (-17, 10)];

    /// <summary>How often a player's distance to the anomalies is checked (seconds of the area's clock).</summary>
    const double WatchSeconds = 0.25;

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

    /// <summary>One of Zarokh's anomalies: it wakes when a player comes near, with a pack and maybe a cache.</summary>
    sealed class Anomaly(int index, (int X, int Y) at, bool triggered)
    {
        public int Index { get; } = index;
        public (int X, int Y) At { get; } = at;
        public bool Triggered { get; set; } = triggered;
        public SharedObject? Object { get; set; }
    }

    sealed class State
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public bool Built;
        public SharedObject? Exit;
        public SharedObject? Chain;
        public readonly SharedObject?[] Anchors = new SharedObject?[AnchorOffsets.Length];
        public readonly SharedObject?[] Beams = new SharedObject?[AnchorOffsets.Length];   // anchor → chain, while it holds
        public readonly Dictionary<uint, int> Wardens = [];   // object id → anchor index
        public readonly HashSet<uint> Seen = [];               // warden kills counted by variety (after a reload)
        public readonly List<Cache> Caches = [];
        public readonly List<Anomaly> Anomalies = [];
        public bool Complete;
        /// <summary>Where the chain was pulled to as its anchors broke (null: where it was made).</summary>
        public (int X, int Y)? ChainAt;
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

    static HashSet<int> Indices(InstanceState instance, string key) =>
        [.. Get(instance, key).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => int.TryParse(s, out int v) ? v : -1)];

    static HashSet<int> Broken(InstanceState instance) => Indices(instance, KeyBroken);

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
        // Made again after its instance closed, its chain broken before: the map's layout and monsters, the chain's anchors
        // standing broken, and nothing more to win (no wardens, anomalies or caches).
        var source = MirageSource.SourceOf(player.InstanceNumber);
        bool done = source is not null && MirageSource.Completed(source);
        var tuning = MirageTuning.WithSigils(MirageTuning.For(instance.KeptAreaStats), source is null ? [] : MirageSource.Chosen(source));
        int anomalies = done ? 0 : tuning.Anomalies(MirageMod.Settings.zarokh_anomalies + Stat(instance, MirageData.StatZarokhPacks));
        // Inside the region (the client blocks the ground outside it): the chain far along the walk from the captive,
        // the rest spread out. Without a walk map, anywhere. A Jewels wish's cache comes with the chain's reward.
        var region = ReturnLink.Parse(Get(instance, KeyReturn))?.Entry is { } entry ? MirageRegion.Of(player, instance, entry) : null;
        int wished = done ? 0 : MirageWishes.SpotsWanted(instance);
        var planned = region is null ? null : MirageRegion.Spots(player, region, 1 + anomalies + wished, rng);
        int next = 0;
        // The chain always stands somewhere (a Mirage without it could not be completed): a region too small for a spot
        // places it like any encounter. Anomalies only go inside the region.
        (int X, int Y)? Spot(bool anywhere = false)
        {
            if (planned is not null && next < planned.Count) return planned[next++];
            if (planned is not null && !anywhere) return null;
            var spot = AreaPopulation.EncounterSpot(area, taken, rng);
            if (spot is { } s) taken.Add(s);
            return spot;
        }
        instance.ContentState[KeyChain] = Spot(anywhere: true) is { } chain ? Text(chain) : "";
        if (done)
        {
            instance.ContentState[KeyDone] = "1";
            instance.ContentState[KeyRewards] = "0";
            MirageWishes.Spent(instance);
            MirageMod.Log($"{CharacterName(player)}: a Mirage of {player.Layout.Id} made again; its chain is broken already");
            return;
        }
        var spots = new List<string>();
        for (int i = 0; i < anomalies; i++)
            if (Spot() is { } s) spots.Add(Text(s));
        instance.ContentState[KeyAnomalies] = string.Join(';', spots);
        // The wishes' additions (oases, monsters, the fountain) take the spots after the anomalies'.
        var wishSpots = new List<(int X, int Y)>();
        for (int i = 0; i < wished; i++)
            if (Spot() is { } s) wishSpots.Add(s);
        MirageWishes.Plan(player, instance, wishSpots);
        // A region too small for every spot leaves the last of them out (the Afarud packs first, then the wishes').
        if (spots.Count < anomalies || wishSpots.Count < wished)
            MirageMod.Log($"{CharacterName(player)}: the Mirage of {player.Layout.Id} had room for {spots.Count}/{anomalies} anomalies "
                + $"and {wishSpots.Count}/{wished} of the wishes' and Afarud's spots");
        instance.ContentState[KeyWakes] = "1";
        instance.ContentState[KeyRewards] = tuning.ChainCaches.ToString(CultureInfo.InvariantCulture);
        MirageMod.Log($"{CharacterName(player)}: a Mirage of {player.Layout.Id}: chain at "
            + $"{(Get(instance, KeyChain) is { Length: > 0 } c ? c : "nowhere")}, {spots.Count} anomalies, wish row {WishRow(instance)}; {tuning}");
    }

    static int JewelTier(InstanceState instance) =>
        Stat(instance, MirageData.StatJewelGold) > 0 ? 3
        : Stat(instance, MirageData.StatJewelSilver) > 0 ? 2
        : Stat(instance, MirageData.StatJewelBronze) > 0 ? 1 : 0;

    static string JewelCache(int tier) =>
        tier switch { 1 => MirageData.JewelCacheBronze, 2 => MirageData.JewelCacheSilver, _ => MirageData.JewelCacheGold };

    // ── Building (once per instance and load of the mod) and each arrival ──────────────────────────────────────

    public static async Task Generated(Player player)
    {
        if (player.Instance is not { } instance || !MirageSource.IsMirage(player)) return;
        await Build(player, instance);
    }

    /// <param name="arrival">False when the mod builds again for a player already in the area (after a reload).</param>
    public static async Task Entered(Player player, bool arrival = true)
    {
        if (player.Instance is not { } instance || !MirageSource.IsMirage(player)) return;
        long generation = MirageMod.Generation;
        // The region (op 0): the client draws its border and blocks the ground outside, and the server's walk is kept
        // inside it too, before the player moves. Whatever the Mirage placed (an older Mirage placed it anywhere) is
        // joined to it.
        byte[]? region = null;
        if (ReturnLink.Parse(Get(instance, KeyReturn)) is { Entry: { } entry } link)
        {
            var placed = new List<(int X, int Y)>();
            if (link.Exit is { } way) placed.Add(way);
            foreach (string key in new[] { KeyChain, KeyJewel })
                if (Cell(Get(instance, key)) is { } at) placed.Add(at);
            foreach (string spot in Get(instance, KeyAnomalies).Split(';', StringSplitOptions.RemoveEmptyEntries))
                if (Cell(spot) is { } at) placed.Add(at);
            var message = MirageRegion.Message(player, instance, entry, placed);
            if (message is not null) MirageRegion.Confine(player, instance);
            if (arrival) region = message;
        }
        await AreaEnvironments.Set(player, "mirage", MirageData.MirageEnvironment, 0f, "0x1cb Mirage environment");
        if (!MirageMod.IsCurrent(generation) || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return;
        if (region is not null)
            await MirageSource.Quietly(() => Send(player, region, "0x02c9 FaridunRules: the Mirage's region"));
        if (!MirageMod.IsCurrent(generation) || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return;
        var state = await Build(player, instance);
        if (!MirageMod.IsCurrent(generation) || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return;
        if (!state.Complete) await Resync(player, instance, state);
        if (!MirageMod.IsCurrent(generation) || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return;
        List<SharedObject> objects;
        lock (state.Caches)
            objects = [.. new[] { state.Exit, state.Chain }.Concat(state.Anchors).Concat(state.Caches.Select(c => c.Object))
                .OfType<SharedObject>()];
        if (MirageWishes.FountainOf(instance) is { Removed: false } fountain) objects.Add(fountain);
        foreach (var obj in objects) MirageObjects.Block(player, obj);
        // The way out is drawn for whoever its list reaches (a portal never listed is not drawn).
        if (state.Exit is { Removed: false } exit) ListExit(player, instance, exit);
        // What an earlier player could not finish (it left midway): a cache not made yet, the chain's removal.
        await MakeCaches(player, instance, state);
        if (!MirageMod.IsCurrent(generation)) return;
        if (state.Complete && state.Chain is { Removed: false } chain) MirageObjects.Remove(instance, chain);
        // A wished boss that never came to the broken chain (everyone left as it broke, a restart): it comes now.
        if (state.Complete && (Cell(Get(instance, KeyChainAt)) ?? Cell(Get(instance, KeyChain))) is { } brokenAt)
            _ = MirageSource.Settle(AreaFrames.Start(() => MirageMod.IsCurrent(generation)
                ? MirageWishes.ChainBroken(player, instance, brokenAt) : Task.CompletedTask));
        if (arrival)
        {
            MirageWishes.Arrived(player, instance);
            MirageShockwave.Arm(player, instance);
        }
    }

    /// <summary>
    /// A Mirage copies no way into another area (wiki: no Vaal side areas, trials, Abyssal Depths, safehouses or other
    /// doors): a transfer from one is refused unless it goes back to the map's area (the way out, a party's), to a town or
    /// a hideout, or the player is dead. A resurrection is revived before its transfer, so the map's checkpoint exit
    /// (where the map was entered from) is let through as well.
    /// </summary>
    public static string? Refusal(Player player, PendingTransfer transfer)
    {
        if (player.Instance is null || player.PlayerLife == 0 || !MirageSource.IsMirage(player)) return null;
        if (transfer.Area == player.Layout.Hash || TownsAndHideouts.Value.Contains(transfer.Area)) return null;
        if (MapCheckpointExit(player) is { } checkpoint && checkpoint.Area == transfer.Area) return null;
        MirageMod.Log($"{CharacterName(player)}: a way to area 0x{transfer.Area:x4} from the Mirage of {player.Layout.Id} refused");
        return "The Mirage holds no way into another area.";
    }

    static readonly Lazy<HashSet<ushort>> TownsAndHideouts = new(() =>
        [.. ClientTables.TableOrEmpty("WorldAreas")
            .Where(r => r.IntOrNull("IsTown") is > 0 || r.IntOrNull("IsHideout") is > 0)
            .Select(r => (ushort)(r.IntOrNull("HASH16") ?? 0))]);

    static async Task<State> Build(Player player, InstanceState instance)
    {
        var state = States.GetValue(instance, _ => new State());
        bool breakNow = false;
        long generation = MirageMod.Generation;
        await state.Gate.WaitAsync();
        try
        {
            if (state.Built || !MirageMod.IsCurrent(generation) || player.Closed || player.LeavingArea
                || !ReferenceEquals(player.Instance, instance)) return state;
            bool first = instance.SetState(KeyBuilt);
            state.Complete = Get(instance, KeyDone) == "1";
            byte level = MirageSource.Level(player);

            await MakeExit(player, instance, state);

            if (Cell(Get(instance, KeyChain)) is { } chainAt)
                breakNow = await BuildChain(player, instance, state, chainAt, level, spawn: first && !state.Complete, complete: state.Complete);
            else if (first && !state.Complete)
                breakNow = true;   // no spot for the chain: nothing to break

            if (first)
            {
                var caches = new List<Cache>();
                // Only a Mirage made by an older version placed the Jewels wish's cache at the start (now it comes at the chain).
                if (JewelTier(instance) is > 0 and var jewelTier && Cell(Get(instance, KeyJewel)) is { } jewelAt)
                    caches.Add(new(JewelCache(jewelTier), "Jewel", jewelTier, jewelAt, false));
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
            if (!MirageMod.IsCurrent(generation)) return state;
            await MakeAnomalies(player, instance, state);
            if (!MirageMod.IsCurrent(generation)) return state;
            await MirageWishes.Build(player, instance, state.Complete);
            if (MirageMod.IsCurrent(generation)) state.Built = true;
        }
        catch (Exception e) when (e is not (IOException or ObjectDisposedException or OperationCanceledException))
        {
            state.Built = false;
            MirageMod.Log($"{CharacterName(player)}: the Mirage could not be built: {e}");
        }
        finally { state.Gate.Release(); }
        if (breakNow && MirageMod.IsCurrent(generation)) _ = MirageSource.Settle(Complete(player, instance, state));
        return state;
    }

    /// <summary>
    /// The way out (3.30): a portal labelled with the map's name, where the map's Djinn portal stands (beside the arrival
    /// for a mirage made before the link kept that cell). The mirage has the map's area, so the 0x8f entry's area is the
    /// map's and the portal reads its name.
    /// </summary>
    static async Task MakeExit(Player player, InstanceState instance, State state)
    {
        var link = ReturnLink.Parse(Get(instance, KeyReturn));
        var at = MirageObjects.Walkable(player, link?.Exit ?? (player.Layout.SpawnX + 10, player.Layout.SpawnY + 10));
        var exit = new SharedObject(MapPortalObject.MetadataPath, at.X, at.Y, [], null, AreaTransitionObjectSize, blocking: false)
        {
            Clickable = true,
        };
        exit.Id = player.TakeObjectId();
        // Listed before its create, it stands idle as a portal there already does (21-hideouts.md §5).
        await Send(player, ExitList(player, exit), $"0x008f Mirage: the way back 0x{exit.Id:x} before its create");
        var body = new MapPortalObject(at.X, at.Y, -1, MapPortalType, Open: 1).Blob();
        if (await MirageObjects.Create(player, exit, $"Mirage: the way back to {player.Layout.Id} at ({at.X}, {at.Y})", body))
            state.Exit = exit;
    }

    static byte[] ExitList(Player player, SharedObject exit) =>
        InstanceMapDevice.Portals(0, [new InstanceMapDevice.Portal(exit.Id, player.Layout.Hash, CharacterName(player),
            Variation: MirageData.ExitPortalVariation)]);

    /// <summary>
    /// The way out's list for one player on arrival: after the client's world has built the portal (a list before that is
    /// lost; core lists a standing portal after MapPortalEntryMs), and once more.
    /// </summary>
    static void ListExit(Player player, InstanceState instance, SharedObject exit) =>
        _ = MirageSource.Settle(Task.Run(async () =>
        {
            foreach (int ms in new[] { MapPortalEntryMs, MapPortalRelistMs })
            {
                await AreaDelay(player, ms / 1000.0);
                if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance) || exit.Removed) return;
                await Send(player, ExitList(player, exit), $"0x008f Mirage: the way back 0x{exit.Id:x} to {player.Layout.Id}");
            }
        }));

    /// <summary>
    /// The chain, its anchors (as broken as they are), its beams and, the first time, its wardens; true when none could be
    /// spawned. <paramref name="complete"/>: the anchors alone, broken (3.30 leaves them when the chain goes).
    /// </summary>
    static async Task<bool> BuildChain(Player player, InstanceState instance, State state, (int X, int Y) at, byte level, bool spawn,
        bool complete)
    {
        var broken = complete ? Enumerable.Range(0, AnchorOffsets.Length).ToHashSet() : Broken(instance);
        int alive = complete ? 0 : spawn ? AnchorOffsets.Length : int.TryParse(Get(instance, KeyWardens), out int w) ? w : 0;
        // Made again (a reload, the instance reopened): where its broken anchors had pulled it.
        var pulled = Cell(Get(instance, KeyChainAt));
        var chainAt = pulled ?? at;
        if (!complete && MirageObjects.Describe(MirageData.Chain, chainAt.X, chainAt.Y, clickable: false) is { States.Names: { Count: > 0 } names })
        {
            // R15: the first state counts the wardens left (3 → 0).
            var chain = MirageObjects.Describe(MirageData.Chain, chainAt.X, chainAt.Y, clickable: false, (names[0], alive));
            if (chain is not null && await MirageObjects.Create(player, chain, $"Mirage: the Astral Chain at ({chainAt.X}, {chainAt.Y})"))
            {
                state.Chain = chain;
                lock (state) state.ChainAt = pulled;
            }
        }
        var guard = Monsters.Find(MirageData.ChainGuard) is { Supported: true } g ? g : null;
        var anchorCells = new (int X, int Y)[AnchorOffsets.Length];
        try
        {
            for (int i = 0; i < AnchorOffsets.Length; i++)
            {
                var (dx, dy) = AnchorOffsets[i];
                var anchorAt = MirageObjects.Walkable(player, (at.X + dx, at.Y + dy));
                anchorCells[i] = anchorAt;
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
            // A reload keeps KeyBuilt; find the wardens still standing in the area so their deaths still break the
            // chain (Resync then handles any already dead). Nearest unbroken anchor gives its index as on first spawn.
            if (!spawn && guard is not null && !complete && alive > 0)
            {
                var area = player.Area;
                lock (area.Monsters)
                    foreach (var (id, m) in area.Monsters)
                    {
                        if (m.Dead || m.Life == 0 || m.Variety?.Id != guard.Id) continue;
                        var pos = m.Walk.Position(AreaTime(player));
                        int best = -1;
                        double bestDistance = double.MaxValue;
                        for (int i = 0; i < AnchorOffsets.Length; i++)
                        {
                            if (broken.Contains(i)) continue;
                            double distance = MirageObjects.Distance(pos, anchorCells[i]);
                            if (distance < bestDistance) (bestDistance, best) = (distance, i);
                        }
                        if (best >= 0) lock (state.Wardens) state.Wardens[id] = best;
                    }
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
            await PullChain(player, instance, state);
        }
        if (complete) return false;
        await MakeBeams(player, instance, state);
        if (alive > 0) return false;
        MirageMod.Log($"{CharacterName(player)}: no Astral Wardens live; the chain breaks");
        return true;
    }

    // ── The chain's beams ──────────────────────────────────────────────────────────────────────────────────────

    /// <summary>MiscBeams FaridunAstralChainLarge (null when the client data lacks it).</summary>
    static readonly Lazy<ushort?> BeamRow = new(() =>
    {
        var row = ClientTables.TableOrEmpty("MiscBeams").FirstOrDefault(r => r.TextOrNull("Id") == MirageData.ChainBeam);
        return row.Table is not null && row.Index is >= 0 and < ushort.MaxValue ? (ushort)row.Index : null;
    });

    /// <summary>A beam from each anchor whose warden lives to the chain (made again after a reload: the ids are new).</summary>
    static async Task MakeBeams(Player player, InstanceState instance, State state)
    {
        if (state.Chain is not { Removed: false } chain || BeamRow.Value is not ushort row) return;
        for (int i = 0; i < AnchorOffsets.Length; i++)
        {
            if (Broken(instance).Contains(i) || state.Anchors[i] is not { Removed: false } anchor) continue;
            lock (state.Beams)
                if (state.Beams[i] is not null) continue;
            var beam = new SharedObject(BeamEffectObject.TypePath, anchor.X, anchor.Y, [], null, 1, blocking: false);
            if (!await MirageObjects.Create(player, beam, $"Mirage: the chain's beam from anchor {i}", BeamBody(row, anchor, chain))) continue;
            lock (state.Beams) state.Beams[i] = beam;
            // Its warden died meanwhile: the kill found no beam to take.
            if (Broken(instance).Contains(i)) RemoveBeam(instance, state, i);
        }
    }

    /// <summary>
    /// <c>Metadata/Effects/ServerBeamEffect</c> as <see cref="BeamEffectObject"/> writes it, but held at both ends as
    /// 3.30's chain beams are: from the anchor to the chain's bone (Beam flag 0x1000: after the end object, the bone's name,
    /// a u32 length then its bytes). The positions are snapshots in world units (250/23 per cell); the client follows the
    /// two objects.
    /// </summary>
    static byte[] BeamBody(ushort row, SharedObject from, SharedObject to)
    {
        const float World = 250f / 23f;
        byte[] bone = System.Text.Encoding.ASCII.GetBytes(MirageData.ChainBone);
        var w = new BlobWriter();
        w.U8(0).U8(0);                                              // object flags, base data entries
        w.I32(from.X).I32(from.Y).F32(0).U16(0).U8(0).U8(0);         // Positioned
        w.U8(0);                                                    // Animated: the beam row's art
        w.U16((ushort)(row + 1)).U8(0x97).U8(0x1C).U8(0x00)          // Beam: row + 1, flags 0x1C97
            .F32(from.X * World).F32(from.Y * World).U32(from.Id).U32(0)
            .F32(to.X * World).F32(to.Y * World).U32(to.Id).U32((uint)bone.Length).Bytes(bone);
        w.U8(0);                                                    // tasks
        return w.ToArray();
    }

    static void RemoveBeam(InstanceState instance, State state, int index, bool destroy = false)
    {
        SharedObject? beam;
        lock (state.Beams)
        {
            beam = state.Beams[index];
            state.Beams[index] = null;
        }
        if (beam is not null) MirageObjects.Remove(instance, beam, destroy);
    }

    /// <summary>
    /// R15 (3.30 capture): as a warden dies its beam plays clip 0 (the chain rig's "break", S→C 0x1b2 kind 0, speed 1)
    /// and is destroyed (0x1a8 + 0x2bd) about 0.4 s later.
    /// </summary>
    static async Task BreakBeam(Player player, InstanceState instance, State state, int index)
    {
        long generation = MirageMod.Generation;
        SharedObject? beam;
        lock (state.Beams) beam = state.Beams[index];
        if (beam is not { Removed: false }) return;
        foreach (var member in MirageObjects.Members(player).ToList())
        {
            if (!MirageMod.IsCurrent(generation)) return;
            await MirageSource.Animate(member, beam.Id, "Astral Chain beam", (0, MirageData.ChainBreakClip));
        }
        if (!MirageMod.IsCurrent(generation)) return;
        _ = MirageSource.Settle(AreaFrames.Start(async () =>
        {
            if (!MirageMod.IsCurrent(generation)) return;
            if (await Present(player, instance, BeamBreakSeconds) is null) return;
            if (!MirageMod.IsCurrent(generation)) return;
            lock (state.Beams)
                if (!ReferenceEquals(state.Beams[index], beam)) return;
            RemoveBeam(instance, state, index, destroy: true);
        }));
    }

    const double BeamBreakSeconds = 0.4, ChainPullSeconds = 0.3;

    /// <summary>
    /// R15: each broken anchor lets the chain be pulled, in 0.3 s (S→C 0x1ba), to the middle of the anchors that still hold
    /// it (3.30: (1187,462) → (1187,472) between the two left → (1204,472) at the last one). With none left it stays; the
    /// reward cache appears where it ended. The height follows the terrain (3.30 sent its own markers, 75 and 76).
    /// </summary>
    static async Task PullChain(Player player, InstanceState instance, State state)
    {
        long generation = MirageMod.Generation;
        if (!MirageMod.IsCurrent(generation) || state.Chain is not { Removed: false } chain) return;
        var broken = Broken(instance);
        var holding = Enumerable.Range(0, AnchorOffsets.Length)
            .Where(i => !broken.Contains(i) && state.Anchors[i] is { Removed: false })
            .Select(i => state.Anchors[i]!).ToList();
        if (holding.Count == 0) return;
        var to = ((int)Math.Round(holding.Average(a => a.X)), (int)Math.Round(holding.Average(a => a.Y)));
        lock (state)
        {
            if (state.ChainAt == to) return;
            state.ChainAt = to;
        }
        instance.ContentState[KeyChainAt] = $"{to.Item1},{to.Item2}";
        // One record for the shared object, like SetStates: the area replays it to the others.
        if (!MirageMod.IsCurrent(generation)) return;
        await MirageSource.Quietly(() => SendWorldRecord(player, chain.Id,
            InstanceProtocol.MoveTo(chain.Id, to.Item1, to.Item2, (float)ChainPullSeconds, InstanceProtocol.FollowTerrain),
            $"0x01ba Astral Chain 0x{chain.Id:x} pulled to ({to.Item1}, {to.Item2})"));
    }

    // ── Zarokh's anomalies ─────────────────────────────────────────────────────────────────────────────────────

    static bool _noAnomalyObject;

    /// <summary>The anomalies where Populated put them; the ones not woken yet stand (after a reload too).</summary>
    static async Task MakeAnomalies(Player player, InstanceState instance, State state)
    {
        long generation = MirageMod.Generation;
        if (!MirageMod.IsCurrent(generation) || Get(instance, KeyWakes) != "1") return;   // made by an older version: its packs came with the Mirage
        var woken = Indices(instance, KeyTriggered);
        var spots = Get(instance, KeyAnomalies).Split(';', StringSplitOptions.RemoveEmptyEntries);
        var anomalies = new List<Anomaly>();
        for (int i = 0; i < spots.Length; i++)
            if (Cell(spots[i]) is { } at) anomalies.Add(new Anomaly(i, at, woken.Contains(i)));
        lock (state.Anomalies)
        {
            state.Anomalies.Clear();
            state.Anomalies.AddRange(anomalies);
        }
        foreach (var anomaly in anomalies)
        {
            if (!MirageMod.IsCurrent(generation)) return;
            if (anomaly.Triggered) continue;
            // Without the object (client data lacks it) the anomaly still wakes: its pack and cache come all the same.
            if (MirageObjects.Describe(MirageData.ZarokhSpawner, anomaly.At.X, anomaly.At.Y, clickable: false) is not { } obj)
            {
                if (!_noAnomalyObject) MirageMod.Log("Zarokh's anomalies have no object (ZarokhSpawner cannot be described)");
                _noAnomalyObject = true;
                continue;
            }
            if (!await MirageObjects.Create(player, obj, $"Mirage: Zarokh's anomaly {anomaly.Index} at ({anomaly.At.X}, {anomaly.At.Y})"))
                continue;
            if (!MirageMod.IsCurrent(generation)) return;
            bool late;
            lock (state.Anomalies)
            {
                anomaly.Object = obj;
                late = anomaly.Triggered;
            }
            // Woken before its object was made: it bursts now.
            if (late) await MirageObjects.SetStates(player, obj, ("activated", 2));
        }
    }

    /// <summary>AreaTick in a mirage: a player near an anomaly wakes it (checked every quarter second of the area's clock).</summary>
    public static Func<Player, double, Task>? Watch(Player player)
    {
        if (!MirageSource.IsMirage(player)) return null;
        long generation = MirageMod.Generation;
        double wait = 0;
        return (p, seconds) =>
        {
            if (!MirageMod.IsCurrent(generation)) return Task.CompletedTask;
            if ((wait -= seconds) > 0) return Task.CompletedTask;
            wait = WatchSeconds;
            if (p.Closed || p.LeavingArea || p.Instance is not { } instance) return Task.CompletedTask;
            var here = p.Walk.Position(AreaTime(p));
            MirageShockwave.Check(p, here);
            if (!States.TryGetValue(instance, out var state)) return Task.CompletedTask;
            Anomaly? woke = null;
            lock (state.Anomalies)
                foreach (var anomaly in state.Anomalies)
                {
                    if (anomaly.Triggered || MirageObjects.Distance(here, anomaly.At) > MirageData.AnomalyRadius) continue;
                    anomaly.Triggered = true;
                    instance.ContentState[KeyTriggered] = string.Join(',', state.Anomalies.Where(a => a.Triggered).Select(a => a.Index));
                    woke = anomaly;
                    break;
                }
            // In the area's frame (its pack changes the area's state), after this tick.
            if (woke is not null) _ = MirageSource.Settle(AreaFrames.Start(() => MirageMod.IsCurrent(generation)
                ? Wake(p, instance, state, woke) : Task.CompletedTask));
            return Task.CompletedTask;
        };
    }

    /// <summary>
    /// An anomaly wakes (3.30: its state to 2, the burst, and in the same tick its pack of Zarokh's monsters and maybe a
    /// cache beside it); Zarokh speaks from the first one.
    /// </summary>
    static async Task Wake(Player waker, InstanceState instance, State state, Anomaly anomaly)
    {
        long generation = MirageMod.Generation;
        if (!MirageMod.IsCurrent(generation)) return;
        // The pack comes through a player in the instance: the one who woke it, or another if it left meanwhile. With none
        // left the anomaly sleeps again, for whoever comes next.
        var player = !waker.Closed && !waker.LeavingArea && ReferenceEquals(waker.Instance, instance)
            ? waker : instance.InGamePlayers().FirstOrDefault();
        if (player is null)
        {
            lock (state.Anomalies)
            {
                anomaly.Triggered = false;
                instance.ContentState[KeyTriggered] = string.Join(',', state.Anomalies.Where(a => a.Triggered).Select(a => a.Index));
            }
            return;
        }
        SharedObject? obj;
        lock (state.Anomalies) obj = anomaly.Object;
        if (obj is not null)
        {
            await MirageObjects.SetStates(player, obj, ("activated", 2));
            if (!MirageMod.IsCurrent(generation)) return;
            if (instance.SetState(KeyZarokh))
                foreach (var member in MirageObjects.Members(player).ToList())
                {
                    if (!MirageMod.IsCurrent(generation)) return;
                    await MirageSource.Quietly(() => Send(member, InstanceNpcs.TextAudio(obj.Id, MirageData.ZarokhRow, MirageData.AudioZarokhAnomaly),
                        "0x01d4 Zarokh: an anomaly wakes"));
                }
        }
        if (!MirageMod.IsCurrent(generation) || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return;
        var tuning = MirageTuning.WithSigils(MirageTuning.For(instance.KeptAreaStats),
            MirageSource.SourceOf(player.InstanceNumber) is { } source ? MirageSource.Chosen(source) : []);
        var rng = new Random(AreaPopulation.PopulationSeed(player.Layout.Hash, player.Seed) ^ RealmSalt ^ (0x100 + anomaly.Index));
        int spawned = await MirageSource.SpawnPack(player, MirageData.ZarokhPacks[rng.Next(MirageData.ZarokhPacks.Length)], anomaly.At,
            MirageSource.Level(player), rng, tuning.AnomalyRarity, MirageWishes.AnomalyIds(instance));
        if (!MirageMod.IsCurrent(generation)) return;
        // Kept: a Kelari sigil's gold and the Restored Maraketh uniques know the Astral monsters by their ids.
        if (spawned > 0) MirageWishes.KeepAnomalies(instance);
        string? chest = null;
        if (rng.Next(100) < tuning.CacheChance)
        {
            var (minor, kind, tier) = MirageCaches.Minor(rng);
            chest = minor;
            lock (state.Caches)
            {
                state.Caches.Add(new(minor, kind, tier, MirageObjects.Walkable(player, (anomaly.At.X + 3, anomaly.At.Y + 3)), false));
                Save(instance, state);
            }
            await MakeCaches(player, instance, state);
        }
        if (!MirageMod.IsCurrent(generation)) return;
        MirageMod.Log($"{CharacterName(player)}: Zarokh's anomaly {anomaly.Index} wakes at ({anomaly.At.X}, {anomaly.At.Y}): "
            + $"{spawned} monsters{(chest is null ? "" : $", {chest[(chest.LastIndexOf('/') + 1)..]}")}");
    }

    static void Save(InstanceState instance, State state) =>
        instance.ContentState[KeyCaches] = string.Join(';', state.Caches.Select(c => c.ToString()));

    /// <summary>Makes the caches that have no object yet (unopened ones; after a reload too).</summary>
    static async Task MakeCaches(Player player, InstanceState instance, State state)
    {
        long generation = MirageMod.Generation;
        List<Cache> pending;
        lock (state.Caches) pending = [.. state.Caches.Where(c => c.Object is null && !c.Opened)];
        foreach (var cache in pending)
        {
            if (!MirageMod.IsCurrent(generation)) return;
            if (MirageObjects.DescribeChest(cache.Chest, cache.At.X, cache.At.Y) is not { } obj) continue;
            lock (state.Caches)
            {
                if (cache.Object is not null) continue;
                cache.Object = obj;
            }
            if (!await MirageObjects.Create(player, obj, $"Mirage: {cache.Chest} at ({cache.At.X}, {cache.At.Y})"))
                lock (state.Caches) cache.Object = null;
            if (!MirageMod.IsCurrent(generation))
            {
                lock (state.Caches) cache.Object = null;
                return;
            }
        }
    }

    // ── The wardens die: the chain breaks ──────────────────────────────────────────────────────────────────────

    public static async Task Killed(MonsterKill kill)
    {
        var player = kill.Player;
        if (player.Instance is not { } instance || !MirageSource.IsMirage(player) || !States.TryGetValue(instance, out var state)) return;
        await WardenDied(player, instance, state, kill.Monster.ObjectId, kill.Monster.VarietyId);
    }

    /// <summary>
    /// Wardens whose deaths the mod did not hear die for the chain when someone comes in: a minion's or a damage over
    /// time kill is handed over after the kill, and dropped when its owner leaves at once. Without it the chain could not
    /// break. Only for a Mirage built before this arrival (its wardens are in the area by then).
    /// </summary>
    static async Task Resync(Player player, InstanceState instance, State state)
    {
        if (state.Complete) return;
        var area = player.Area;
        var dead = new List<uint>();
        try
        {
            lock (area.Monsters)
            lock (state.Wardens)
                foreach (uint id in state.Wardens.Keys)
                    if (!((area.Monsters.TryGetValue(id, out var m) || area.DormantMonsters.TryGetValue(id, out m)) && MonsterLiving(m)))
                        dead.Add(id);
        }
        catch (Exception)
        {
            return;   // the area's tables changed under the walk: the next arrival looks again
        }
        foreach (uint id in dead)
        {
            MirageMod.Log($"{CharacterName(player)}: Astral Warden 0x{id:x} died unheard; its anchor breaks");
            await WardenDied(player, instance, state, id, null);
        }
        // After a reload, a warden killed while KeyBuilt was set was never given a new id in state.Wardens: its anchor
        // has no living warden mapped to it, so break that anchor through the by-variety fallback.
        int missing;
        lock (state.Wardens)
        {
            var broken = Broken(instance);
            missing = Enumerable.Range(0, AnchorOffsets.Length).Count(i => !broken.Contains(i) && !state.Wardens.Values.Contains(i));
        }
        string? guardVariety = Monsters.Find(MirageData.ChainGuard)?.Id;
        int alive = int.TryParse(Get(instance, KeyWardens), out int left) ? left : 0;
        for (int i = 0; i < missing && alive > 0 && guardVariety is not null; i++)
        {
            MirageMod.Log($"{CharacterName(player)}: an Astral Warden died unheard; its anchor breaks");
            await WardenDied(player, instance, state, 0, guardVariety);
        }
    }

    static async Task WardenDied(Player player, InstanceState instance, State state, uint id, string? variety)
    {
        long generation = MirageMod.Generation;
        int anchor, left;
        lock (state.Wardens)
        {
            int alive = int.TryParse(Get(instance, KeyWardens), out int w) ? w : 0;
            var broken = Broken(instance);
            if (id != 0 && state.Wardens.Remove(id, out anchor)) { }
            // After a reload the ids are gone: a warden still alive is known by its variety, and breaks the next anchor
            // that has no living warden mapped to it.
            else if (alive > 0 && variety is not null && variety == Monsters.Find(MirageData.ChainGuard)?.Id
                     && (id == 0 || state.Seen.Add(id)))
                anchor = Enumerable.Range(0, AnchorOffsets.Length).FirstOrDefault(i => !broken.Contains(i) && !state.Wardens.ContainsValue(i), -1);
            else return;
            left = Math.Max(0, alive - 1);
            instance.ContentState[KeyWardens] = left.ToString();
            if (anchor >= 0) broken.Add(anchor);
            instance.ContentState[KeyBroken] = string.Join(',', broken.Where(i => i >= 0).Order());
        }
        // R15: the anchor's beam lets go of the chain as its warden dies: it plays its break and goes 0.4 s later, and the
        // chain is pulled toward the anchors that still hold it.
        if (anchor >= 0 && anchor < state.Beams.Length) await BreakBeam(player, instance, state, anchor);
        if (!MirageMod.IsCurrent(generation)) return;
        if (anchor >= 0 && anchor < state.Anchors.Length && state.Anchors[anchor] is { } broke)
            await MirageObjects.SetStates(player, broke, ("connect_chain", 1), ("anomaly_broken", 2));
        if (!MirageMod.IsCurrent(generation)) return;
        await PullChain(player, instance, state);
        if (!MirageMod.IsCurrent(generation)) return;
        if (state.Chain is { States.Names: { Count: > 0 } names } chain)
            await MirageObjects.SetStates(player, chain, (names[0], left));
        if (!MirageMod.IsCurrent(generation)) return;
        // In the background: the reward waits on the area clock, and the kill path must not.
        if (left == 0) _ = MirageSource.Settle(Complete(player, instance, state));
    }

    static async Task Complete(Player player, InstanceState instance, State state)
    {
        long generation = MirageMod.Generation;
        if (!MirageMod.IsCurrent(generation)) return;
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
        // Where the chain ended up (3.30: the cache at (1203,472), the chain pulled to (1204,472)).
        (int, int)? pulledTo;
        lock (state) pulledTo = state.ChainAt;
        var at = pulledTo ?? (state.Chain is { } chain ? (chain.X, chain.Y) : Cell(Get(instance, KeyChain)) ?? (player.Layout.SpawnX, player.Layout.SpawnY));
        // The first at the chain as in 3.30; more (the setting, a map's stat) in a ring around it. Wiki: "Wishes that spawn
        // an Astral Cache will do so near the Astral Chain's location after completing the mirage; otherwise, it will
        // spawn a Bronze, Silver, or Gold Djinn's Cache containing random items." So a Jewels wish's cache takes the
        // first place, and the rest are Djinn's caches of a random metal and kind.
        int count = int.TryParse(Get(instance, KeyRewards), NumberStyles.Integer, CultureInfo.InvariantCulture, out var kept)
            ? Math.Clamp(kept, 0, MirageTuning.MaxChainCaches)
            : MirageTuning.For(instance.KeptAreaStats).ChainCaches;
        int jewel = Cell(Get(instance, KeyJewel)) is null ? JewelTier(instance) : 0;   // an older Mirage placed it already
        if (jewel > 0) count = Math.Max(1, count);
        var rewards = new List<Cache>();
        for (int i = 0; i < count; i++)
        {
            double angle = Math.PI / 4 + Math.PI * 2 * (i - 1) / Math.Max(1, count - 1);
            var cell = i == 0 ? MirageObjects.Walkable(player, at)
                : MirageObjects.Walkable(player, (at.Item1 + (int)Math.Round(Math.Cos(angle) * 11), at.Item2 + (int)Math.Round(Math.Sin(angle) * 11)));
            if (i == 0 && jewel > 0)
            {
                rewards.Add(new Cache(JewelCache(jewel), "Jewel", jewel, cell, false));
                continue;
            }
            var (chest, kind, tier) = MirageCaches.Minor(Random.Shared);
            rewards.Add(new Cache(chest, kind, tier, cell, false));
        }
        // The wishes' Astral caches (Fortune, Augury, Eminence, the coins, ...) in an inner ring.
        var wished = MirageWishes.ChainCaches(player, instance);
        for (int i = 0; i < wished.Count; i++)
        {
            double angle = Math.PI * 2 * i / wished.Count;
            var cell = MirageObjects.Walkable(player, (at.Item1 + (int)Math.Round(Math.Cos(angle) * 6), at.Item2 + (int)Math.Round(Math.Sin(angle) * 6)));
            rewards.Add(new Cache(wished[i].Chest, wished[i].Kind, 3, cell, false));
        }
        lock (state.Caches)
        {
            state.Caches.AddRange(rewards);
            Save(instance, state);
        }
        foreach (var member in MirageObjects.Members(player).ToList())
        {
            if (!MirageMod.IsCurrent(generation)) return;
            await MirageSource.Quietly(() => Send(member, InstanceRulesets.Data(MirageData.RulesetRow, [MirageData.OpComplete]),
                "0x2c9 FaridunRules op 2: mirage complete"));
        }
        if (!MirageMod.IsCurrent(generation)) return;
        // Each beam broke with its warden (BreakBeam); one left here (a warden counted by variety after a reload) goes
        // the same way. The chain dissolves from its broken 0 state (its .ot's chain_dissolve effect pack).
        for (int i = 0; i < state.Beams.Length; i++)
        {
            if (!MirageMod.IsCurrent(generation)) return;
            await BreakBeam(player, instance, state, i);
        }

        if (!MirageMod.IsCurrent(generation) || await Present(player, instance, 0.3) is not { } maker) return;
        if (!MirageMod.IsCurrent(generation)) return;
        await MakeCaches(maker, instance, state);
        if (!MirageMod.IsCurrent(generation)) return;
        // Rust's Ridan and Terror's pinnacle boss come to the broken chain.
        _ = MirageSource.Settle(AreaFrames.Start(() => MirageMod.IsCurrent(generation)
            ? MirageWishes.ChainBroken(maker, instance, (at.Item1, at.Item2)) : Task.CompletedTask));
        // R15: the chain is destroyed (0x1a8 + 0x2bd) about 2 s after the last warden.
        if (!MirageMod.IsCurrent(generation) || await Present(maker, instance, 1.7) is null) return;
        if (!MirageMod.IsCurrent(generation)) return;
        if (state.Chain is { } gone) MirageObjects.Remove(instance, gone, destroy: true);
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
        // Kept opened as soon as its items are on the ground (before the show, which may fail), so it is never made again.
        await MirageCaches.Open(player, obj, hit.Kind, hit.Tier, () =>
        {
            lock (state.Caches)
            {
                hit.Opened = true;
                Save(instance, state);
            }
        });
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
    /// F7: a one-second cast on the spot (a move or a hit cancels it), then a fade to the entrance, where the players
    /// arrived (3.30: the server's 0xcb fade to the arrival point half a second after the cast).
    /// </summary>
    static async Task ReturnToEntrance(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        var instance = player.Instance;
        long generation = MirageMod.Generation;
        if (!MirageMod.IsCurrent(generation)) return;
        // F7 (or the HUD button) pressed again during the cast: the client sends every press, and each is a new action.
        // The cast already under way goes on; only a move or another skill stops it.
        lock (Returning)
            if (Returning.TryGetValue(player, out var going) && ReferenceEquals(going.Instance, instance))
            {
                going.Action = player.ActionCount;
                return;
            }
        var here = player.Walk.Position(AreaTime(player));
        if (!TryBeginObjectWalk(player, requestedAt, here.X, here.Y, 1000, out var walk))
        {
            // Refused (dead, frozen, leaving): end a cast the client already shows.
            if (use.Started) await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
            return;
        }
        var (action, _, from, _, _) = walk;
        var cast = new ReturnCast(instance) { Action = action };
        lock (Returning) Returning.AddOrUpdate(player, cast);
        try
        {
            if (!use.Started)
                await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, from.X, from.Y, from.X, from.Y,
                    use.SkillId, use.Sequence, use.Flags, targetObjectId: player.Id), "0x01ab Return to Mirage Portal",
                    still: () => PlayerActionCurrent(player, cast.Action));
            await AreaDelay(player, MirageData.ReturnCastSeconds);
            if (!MirageMod.IsCurrent(generation) || !PlayerActionCurrent(player, cast.Action) || !ReferenceEquals(player.Instance, instance))
            {
                MirageMod.Log($"{CharacterName(player)}: the return to the Mirage's entrance was cancelled");
                return;
            }
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
            if (!MirageMod.IsCurrent(generation)) return;
            (int X, int Y) to = ReturnLink.Parse(instance?.ContentState.GetValueOrDefault(KeyReturn))?.Entry is { } entry
                ? MirageObjects.Walkable(player, entry)
                : instance is not null && States.TryGetValue(instance, out var state) && state.Exit is { } exit
                    ? MirageObjects.Walkable(player, (exit.X - 6, exit.Y - 6))
                    : (player.Layout.SpawnX, player.Layout.SpawnY);
            if (await FadeTeleportPlayer(player, to, "Return to Mirage Portal",
                    still: () => MirageMod.IsCurrent(generation) && ReferenceEquals(player.Instance, instance) && player.ActionCount == cast.Action))
                MirageMod.Log($"{CharacterName(player)}: returns to the Mirage's entrance ({to.X}, {to.Y})");
        }
        finally
        {
            lock (Returning)
                if (Returning.TryGetValue(player, out var current) && ReferenceEquals(current, cast)) Returning.Remove(player);
        }
    }

    /// <summary>A return cast under way; Action follows the player's newest press of the same skill.</summary>
    sealed class ReturnCast(InstanceState? instance)
    {
        public InstanceState? Instance { get; } = instance;
        public volatile int Action;
    }

    static readonly ConditionalWeakTable<Player, ReturnCast> Returning = new();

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
            lock (state.Beams) objects.AddRange(state.Beams.OfType<SharedObject>());
            lock (state.Anomalies) objects.AddRange(state.Anomalies.Select(a => a.Object).OfType<SharedObject>());
            foreach (var obj in objects) MirageObjects.Remove(instance, obj);
        }
        States.Clear();
        lock (Returning) Returning.Clear();
        ReturnSkills.Clear();
    }
}
