using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.Mirage;

/// <summary>
/// Where the mirage returns its players: the map instance and a cell beside its Djinn portal. <see cref="Entry"/> is the
/// mirage's entrance (the captive's cell, where 3.30 puts the players and F7 takes them) and <see cref="Exit"/> the way
/// out's cell (the map's Djinn portal's, as in 3.30); a link kept before they existed has neither.
/// </summary>
sealed record ReturnLink(ushort Area, ulong Instance, int X, int Y)
{
    public (int X, int Y)? Entry { get; init; }
    public (int X, int Y)? Exit { get; init; }

    /// <summary>"area,instance,x,y" then, when either is known, "entryX,entryY,exitX,exitY" (empty for an unknown cell).</summary>
    public override string ToString() =>
        Entry is null && Exit is null
            ? $"{Area},{Instance},{X},{Y}"
            : $"{Area},{Instance},{X},{Y},{Entry?.X},{Entry?.Y},{Exit?.X},{Exit?.Y}";

    public static ReturnLink? Parse(string? text)
    {
        var parts = (text ?? "").Split(',');
        if (parts.Length is not (4 or 8) || !ushort.TryParse(parts[0], out ushort area) || !ulong.TryParse(parts[1], out ulong instance)
            || !int.TryParse(parts[2], out int x) || !int.TryParse(parts[3], out int y))
            return null;
        (int X, int Y)? Cell(int at) =>
            parts.Length > at + 1 && int.TryParse(parts[at], out int cx) && int.TryParse(parts[at + 1], out int cy) ? (cx, cy) : null;
        return new ReturnLink(area, instance, x, y) { Entry = Cell(4), Exit = Cell(6) };
    }
}

/// <summary>The captive djinn in a map: its guards, Varashta, the wish and the portal into the mirage.</summary>
static class MirageSource
{
    const int RollSalt = 0x4d697261;     // "Mira"
    const int SpotSalt = 0x67650001;
    const int OfferSalt = 0x67650002;

    /// <summary>How long a click on the portal waits for another player's mirage to be made.</summary>
    static readonly TimeSpan EnterWait = TimeSpan.FromSeconds(30);

    // ContentState keys of the map instance (they outlive a reload of the mod).
    const string KeyPlaced = "mirage.source";     // "1" placed, "0" rolled against or no spot
    const string KeyAt = "mirage.at";             // the Initiator's "x,y"
    const string KeyGuards = "mirage.guards";     // guards alive
    const string KeySpawned = "mirage.spawned";   // "1" once the guards were spawned
    const string KeyOffer = "mirage.offer";       // the open window's FaridunWishes rows
    const string KeyShown = "mirage.shown";       // every row a window of this captive showed
    const string KeyWish = "mirage.wish";         // the chosen rows, in order
    const string KeyRounds = "mirage.rounds";     // how many wishes this captive grants
    const string KeyChoices = "mirage.choices";   // cards in each of its windows
    const string KeySeed = "mirage.seed";         // its windows' seed
    public const string KeyMirage = "mirage.instance";   // the mirage's instance id
    public const string KeyComplete = "mirage.complete";
    const string KeyTold = "mirage.told";         // "1" once the Initiator said "The Astral Chain is broken."

    sealed class State
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public bool Built;
        public SharedObject? Initiator;
        public SharedObject? Portal;
        public readonly HashSet<uint> Guards = [];
        public readonly HashSet<uint> Seen = [];        // guard kills counted by variety (after a reload)
        public readonly HashSet<string> Greeted = [];   // characters Varashta greeted here
        public readonly Dictionary<string, object> Telling = [];   // each character's newest wait near Varashta for the chain's line
        // The wish window each character was shown (under Gate): a pick counts only against its own, current window.
        public readonly Dictionary<string, (int Round, int[] Rows)> Windows = new(StringComparer.OrdinalIgnoreCase);
        public TaskCompletionSource<ulong>? Entering;
    }

    static readonly ConditionalWeakTable<InstanceState, State> States = new();

    /// <summary>A new mirage's way back, from the transfer's answer until the mirage keeps it (<see cref="MirageRealm"/>).</summary>
    static readonly ConcurrentDictionary<ulong, (ReturnLink Link, DateTime At)> Handover = new();

    public static ReturnLink? TakeLink(ulong mirage) => Handover.TryRemove(mirage, out var entry) ? entry.Link : null;

    static string Get(InstanceState instance, string key) => instance.ContentState.GetValueOrDefault(key) ?? "";
    static int GetInt(InstanceState instance, string key) => int.TryParse(Get(instance, key), out int v) ? v : 0;
    static bool Placed(InstanceState instance) => Get(instance, KeyPlaced) == "1";
    static bool Freed(InstanceState instance) => Get(instance, KeySpawned) == "1" && GetInt(instance, KeyGuards) <= 0;
    /// <summary>The chain of this map's mirage is broken (a mirage made again is made broken).</summary>
    public static bool Completed(InstanceState instance) => Get(instance, KeyComplete) == "1";

    /// <summary>The wishes chosen so far, in order.</summary>
    /// <summary>The FaridunWishes rows chosen at this captive, in order.</summary>
    public static int[] Chosen(InstanceState instance) => Rows(instance, KeyWish);

    /// <summary>How many wishes the captive grants (one before the setting existed).</summary>
    static int Rounds(InstanceState instance) => Math.Max(1, GetInt(instance, KeyRounds));

    /// <summary>Every wish is chosen: the portal is open.</summary>
    static bool Granted(InstanceState instance) => Chosen(instance).Length >= Rounds(instance);

    static int[] Rows(InstanceState instance, string key) =>
        [.. Get(instance, key).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => int.TryParse(s, out int v) ? v : -1)
            .Where(v => v >= 0)];

    static (int X, int Y)? At(InstanceState instance)
    {
        var parts = Get(instance, KeyAt).Split(',');
        return parts.Length == 2 && int.TryParse(parts[0], out int x) && int.TryParse(parts[1], out int y) ? (x, y) : null;
    }

    static int[] Offer(InstanceState instance) => Rows(instance, KeyOffer);

    public static bool IsMirage(Player player) =>
        player.Instance?.KeptAreaStats is { } stats && stats.GetValueOrDefault(MirageData.StatRecreated) > 0;

    /// <summary>A map instance holding a captive djinn.</summary>
    public static bool Holds(Player player) => player.Instance is { } instance && !IsMirage(player) && Placed(instance);

    /// <summary>The player's map holds a captive whose objects this load of the mod has not made yet (after a reload).</summary>
    public static bool NeedsBuild(Player player) =>
        Holds(player) && (!States.TryGetValue(player.Instance, out var state) || !state.Built);

    /// <summary>The map instance whose mirage this is, while it lives.</summary>
    public static InstanceState? SourceOf(ulong mirage)
    {
        string id = mirage.ToString();
        foreach (var instance in global::Program.Instances.Snapshot())
            if (instance.ContentState.GetValueOrDefault(KeyMirage) == id && Placed(instance)) return instance;
        return null;
    }

    static IReadOnlyDictionary<uint, int> MapStats(Player player) => player.Instance.KeptAreaStats ?? AreaLeagueStats(player);

    static int MapStat(Player player, string name) => MapStats(player).GetValueOrDefault(global::Stat.Of(name));

    /// <summary>A map that may hold a captive: maps only, not a mirage, not a no-extra-content map.</summary>
    static bool CanHost(Player player) =>
        player.Instance is not null && !IsMirage(player) && MapDevices.IsMapArea(player.Layout.Hash)
        && MapStat(player, "map_nuke_everything") == 0 && MapStat(player, "atlas_keystone_no_extra_content") == 0
        && AllowsRandomLeagueEncounters(player);

    /// <summary>
    /// The roll for a captive; the chance is the game's for the map (or the setting's) increased by the map's stat (the
    /// Atlas's).
    /// </summary>
    static bool Rolls(Player player, int populationSeed, MirageTuning tuning) =>
        new Random(populationSeed ^ RollSalt).Next(100) < tuning.ChanceIn(MirageChance.Of(player.Layout.Id, LeagueFor(player).HardMode));

    // ── The area's ruleset: FaridunRules where a captive is (or will be) and in every mirage ─────────────────────

    public static (byte Row, byte? PreloadGroup)? Ruleset(Player player)
    {
        if (player.Instance is not { } instance) return null;
        if (IsMirage(player)) return (MirageData.RulesetRow, null);
        string placed = Get(instance, KeyPlaced);
        if (placed == "1") return (MirageData.RulesetRow, null);
        if (placed == "0" || !CanHost(player)) return null;
        return Rolls(player, AreaPopulation.PopulationSeed(player.Layout.Hash, player.Seed), MirageTuning.For(MapStats(player)))
            ? (MirageData.RulesetRow, null) : null;
    }

    // ── A new map instance: the roll and the captive's spot ─────────────────────────────────────────────────────

    public static void Populated(AreaPopulated area)
    {
        var player = area.Player;
        var instance = player.Instance;
        if (instance is null || IsMirage(player) || instance.ContentState.ContainsKey(KeyPlaced)) return;
        var tuning = CanHost(player) ? MirageTuning.For(MapStats(player)) : null;
        if (tuning is null || !Rolls(player, area.Seed, tuning))
        {
            instance.ContentState[KeyPlaced] = "0";
            return;
        }
        var spot = AreaPopulation.EncounterSpot(area, area.Taken, new Random(area.Seed ^ SpotSalt));
        if (spot is not { } at)
        {
            instance.ContentState[KeyPlaced] = "0";
            MirageMod.Log($"{CharacterName(player)}: no spot for a captive djinn in {player.Layout.Id}");
            return;
        }
        int seed = area.Seed ^ OfferSalt;
        var offer = MirageData.Offer(seed, tuning.WishChoices, [], [], Level(player));
        instance.ContentState[KeyAt] = $"{at.X},{at.Y}";
        instance.ContentState[KeyGuards] = MirageData.CaptiveGuards.ToString();
        instance.ContentState[KeySeed] = seed.ToString();
        instance.ContentState[KeyRounds] = tuning.WishRounds.ToString();
        instance.ContentState[KeyChoices] = tuning.WishChoices.ToString();
        instance.ContentState[KeyOffer] = instance.ContentState[KeyShown] = string.Join(',', offer.Select(w => w.Row));
        instance.ContentState[KeyPlaced] = "1";
        MirageMod.Log($"{CharacterName(player)}: a captive djinn in {player.Layout.Id} at ({at.X}, {at.Y}); "
            + $"wishes {string.Join(", ", offer.Select(w => $"{w.Name} ({w.Row})"))}; {tuning}"
            // The map's mods come with a map run: a map entered without the Map Device (a dev teleport) has none, so the
            // wishes that act through them (monster drops, monster and player modifiers) do nothing there; the mod's own
            // (spawns, caches, buffs) still work.
            + (MapRunOf(player) is null
                ? "; no map run (not opened with the Map Device): the wishes that act through the map's modifiers will have no effect"
                : ""));
    }

    // ── Building the shared objects (once per instance and load of the mod) and each player's view ─────────────

    public static async Task Generated(Player player)
    {
        if (!Holds(player)) return;
        await Build(player, player.Instance);
    }

    /// <param name="arrival">False when the mod builds again for a player already in the area (after a reload): the
    /// client keeps the region it was sent on arrival.</param>
    public static async Task Entered(Player player, bool arrival = true)
    {
        if (!Holds(player)) return;
        var instance = player.Instance;
        var state = await Build(player, instance);
        if (state is null) return;
        if (state.Initiator is { } initiator) MirageObjects.Block(player, initiator);
        if (state.Portal is { } portal) MirageObjects.Block(player, portal);
        // The region (op 0): the djinn at the captive's point; the same mask its Mirage gets.
        if (arrival && Entrance(player, instance) is { } point
            && MirageRegion.Message(player, instance, point, state.Portal is { } door ? [(door.X, door.Y)] : []) is { } region)
            await Quietly(() => Send(player, region, "0x02c9 FaridunRules: the Mirage's region"));
        // A guard whose death the mod did not hear (it died while the mod was reloading) must not keep her bound.
        if (!Freed(instance) && Get(instance, KeySpawned) == "1")
        {
            int before = GetInt(instance, KeyGuards);
            int left = Recount(player, instance, state);
            if (left != before)
            {
                await GuardsLeft(player, instance, state, left);
                if (left == 0) return;
            }
        }
        if (Freed(instance)) await ShowVarashta(player, instance, state, greet: true);
        if (Completed(instance) && Get(instance, KeyTold) != "1") _ = Settle(ChainBrokenLine(player, instance, state));
    }

    static async Task<State?> Build(Player player, InstanceState instance)
    {
        var state = States.GetValue(instance, _ => new State());
        long generation = MirageMod.Generation;
        await state.Gate.WaitAsync();
        try
        {
            if (state.Built || !MirageMod.IsCurrent(generation) || player.Closed || player.LeavingArea
                || !ReferenceEquals(player.Instance, instance)) return state;
            if (At(instance) is not { } at) return null;

            int stage = Completed(instance) ? Get(instance, KeyTold) == "1" ? 3 : 2 : Granted(instance) ? 1 : 0;
            int warlock = Freed(instance) ? 4 : GetInt(instance, KeyGuards);
            if (MirageObjects.Describe(MirageData.Initiator, at.X, at.Y, clickable: true,
                    ("activated", stage), ("warlock", warlock)) is { } initiator
                && await MirageObjects.Create(player, initiator, $"Mirage: the captive djinn at ({at.X}, {at.Y})"))
                state.Initiator = initiator;
            if (!MirageMod.IsCurrent(generation)) return state;
            // 3.30 makes the portal with the captive, closed (not targetable); the wish opens it.
            await CreatePortal(player, state, at, Granted(instance));
            if (!MirageMod.IsCurrent(generation)) return state;

            if (Get(instance, KeySpawned) != "1")
            {
                instance.ContentState[KeySpawned] = "1";
                await SpawnGuards(player, instance, state, at);
            }
            if (MirageMod.IsCurrent(generation) && state.Initiator is not null && state.Portal is not null)
                state.Built = true;
            return state;
        }
        catch (Exception e) when (e is not (IOException or ObjectDisposedException or OperationCanceledException))
        {
            state.Built = false;
            MirageMod.Log($"{CharacterName(player)}: the captive djinn could not be built: {e}");
            return state;
        }
        finally { state.Gate.Release(); }
    }

    static async Task SpawnGuards(Player player, InstanceState instance, State state, (int X, int Y) at)
    {
        byte level = Level(player);
        var rng = new Random(AreaPopulation.PopulationSeed(player.Layout.Hash, player.Seed) ^ SpotSalt);
        try
        {
            if (Monsters.Find(MirageData.CaptiveGuard) is { Supported: true } guard)
                for (int i = 0; i < MirageData.CaptiveGuards; i++)
                {
                    double angle = Math.PI * 2 * i / MirageData.CaptiveGuards + rng.NextDouble() * 0.5;
                    var cell = MirageObjects.Walkable(player, (at.X + (int)Math.Round(Math.Cos(angle) * 9), at.Y + (int)Math.Round(Math.Sin(angle) * 9)));
                    uint id = await SpawnMonster(player, guard, level, MonsterRarity.Rare, cell.X, cell.Y, alone: false,
                        placement: MonsterPlacement.Established, instanceOwned: true);
                    if (id != 0) lock (state.Guards) state.Guards.Add(id);
                }
        }
        finally
        {
            // The count is what really lives: no guards (or none left after an error) frees the captive at once.
            lock (state.Guards) instance.ContentState[KeyGuards] = state.Guards.Count.ToString();
        }
        if (state.Guards.Count == 0) MirageMod.Log($"{CharacterName(player)}: the captive's guards could not be spawned; she is free");
        else if (state.Initiator is { } initiator && state.Guards.Count != MirageData.CaptiveGuards)
            await MirageObjects.SetStates(player, initiator, ("warlock", state.Guards.Count));
        await SpawnPack(player, MirageData.CaptivePack, at, level, rng);
    }

    /// <summary>A MonsterPacks row around a cell, monsters of the area level and at least <paramref name="atLeast"/>.</summary>
    /// <param name="ids">Gets the object ids of the monsters spawned, when given.</param>
    public static async Task<int> SpawnPack(Player player, string packId, (int X, int Y) at, byte level, Random rng,
        MonsterRarity atLeast = MonsterRarity.Normal, ICollection<uint>? ids = null)
    {
        if (Packs.Find(packId) is not { } pack) return 0;
        var layout = player.Layout;
        var members = AreaPopulation.AtPacks([(pack, at.X, at.Y, MonsterRarity.Normal)], (x, y) => layout.WalkableFor(x, y, 1),
            v => Monsters.Find(v.ToString()) is { Supported: true }, rng.Next());
        int spawned = 0;
        foreach (var m in members)
        {
            if (player.Closed || player.LeavingArea) break;
            if (Monsters.Find(m.Variety.ToString()) is not { Supported: true } variety) continue;
            // An Opulent Volatile runs from the player instead of fighting (MirageVolatiles).
            uint id = MirageVolatiles.Is(variety)
                ? await MirageVolatiles.Spawn(player, variety, level, (m.X, m.Y))
                : await SpawnMonster(player, variety, level, m.Rarity < atLeast ? atLeast : m.Rarity, m.X, m.Y, log: false,
                    alone: false, placement: MonsterPlacement.Established, instanceOwned: true);
            if (id == 0) continue;
            spawned++;
            if (ids is not null) lock (ids) ids.Add(id);
        }
        return spawned;
    }

    public static byte Level(Player player)
    {
        if (MapRunOf(player) is { Area.Level: > 0 } run) return (byte)Math.Clamp(run.Area.Level, 1, 100);
        var area = ClientTables.TableOrEmpty("WorldAreas").FirstOrDefault(r => r.Text("Id") == player.Layout.Id);
        return (byte)Math.Clamp(area.Table is not null ? area.Int("AreaLevel") : 1, 1, 100);
    }

    // ── The guards die: Varashta appears ───────────────────────────────────────────────────────────────────────

    public static async Task Killed(MonsterKill kill)
    {
        var player = kill.Player;
        if (!Holds(player) || !States.TryGetValue(player.Instance, out var state)) return;
        var instance = player.Instance;
        int left;
        lock (state.Guards)
        {
            uint id = kill.Monster.ObjectId;
            int alive = GetInt(instance, KeyGuards);
            // Party members each hear the kill: a guard counts once, by its object id. After a reload the ids are gone and
            // the guards still alive are known by their variety.
            bool mine = id != 0 && state.Guards.Remove(id)
                || state.Guards.Count == 0 && alive > 0 && kill.Monster.VarietyId == GuardVariety() && (id == 0 || state.Seen.Add(id));
            if (!mine) return;
            left = Math.Max(0, alive - 1);
            instance.ContentState[KeyGuards] = left.ToString();
        }
        await GuardsLeft(player, instance, state, left);
    }

    /// <summary>The Initiator shows the guards left; with none left Varashta is free for every member.</summary>
    static async Task GuardsLeft(Player player, InstanceState instance, State state, int left)
    {
        if (state.Initiator is { } initiator)
            await MirageObjects.SetStates(player, initiator, ("warlock", left > 0 ? left : 4));
        if (left > 0) return;
        MirageMod.Log($"{CharacterName(player)}: the captive djinn's guards are dead; Varashta is free");
        foreach (var member in MirageObjects.Members(player).ToList())
            await ShowVarashta(member, instance, state, greet: true);
    }

    /// <summary>
    /// The guards still alive in the area, kept in the state and ContentState. Known guards count by their object id; after
    /// a reload (no ids) the area's living monsters of the guard's variety count.
    /// </summary>
    static int Recount(Player player, InstanceState instance, State state)
    {
        string? variety = GuardVariety();
        var area = player.Area;
        try
        {
            lock (area.Monsters)
            lock (state.Guards)
            {
                bool Living(uint id) => (area.Monsters.TryGetValue(id, out var m) || area.DormantMonsters.TryGetValue(id, out m))
                    && MonsterLiving(m);
                int left;
                if (state.Guards.Count > 0)
                {
                    state.Guards.RemoveWhere(id => !Living(id));
                    left = state.Guards.Count;
                }
                else
                {
                    if (variety is null) return GetInt(instance, KeyGuards);
                    foreach (var (id, m) in area.Monsters.Concat(area.DormantMonsters))
                        if (m.Variety?.Id == variety && MonsterLiving(m)) state.Guards.Add(id);
                    left = state.Guards.Count;
                }
                left = Math.Min(left, GetInt(instance, KeyGuards));
                instance.ContentState[KeyGuards] = left.ToString();
                return left;
            }
        }
        catch (Exception)
        {
            // The table changed under the walk (an arrival is not in the area's frame): the count stays as it was.
            return GetInt(instance, KeyGuards);
        }
    }

    static string? GuardVariety() => Monsters.Find(MirageData.CaptiveGuard)?.Id;

    static string[]? guardIds;

    /// <summary>The varieties whose deaths the mod counts (the captive's and the chain's guards); cheap, for every kill.</summary>
    public static bool IsGuard(string? variety)
    {
        if (variety is null) return false;
        var ids = guardIds;
        if (ids is null)
        {
            ids = [.. new[] { GuardVariety(), Monsters.Find(MirageData.ChainGuard)?.Id }.OfType<string>()];
            if (ids.Length == 2) guardIds = ids;   // kept once both are known (the catalogue may not be loaded yet)
        }
        foreach (var id in ids)
            if (string.Equals(id, variety, StringComparison.Ordinal)) return true;
        return false;
    }

    static async Task ShowVarashta(Player player, InstanceState instance, State state, bool greet)
    {
        if (At(instance) is not { } at || Npcs.Find(MirageData.VarashtaNpc) is not { Supported: true } npc) return;
        long generation = MirageMod.Generation;
        if (!MirageMod.IsCurrent(generation)) return;
        uint npcId;
        lock (player.Npcs) npcId = player.Npcs.FirstOrDefault(n => n.Value.Npc.Id == npc.Id).Key;
        bool first;
        lock (state.Greeted) first = state.Greeted.Add(CharacterName(player));
        bool emerge = false;
        if (npcId == 0)
        {
            // Varashta.ot: emerge 0 hides her (no rendering, not targetable), 1 plays her emerging, 2 makes her
            // targetable, 3 is her idle after the portal. A first meeting plays the emergence; a return shows her idle.
            emerge = greet && first && Chosen(instance).Length == 0;
            var shown = npc.StateMachine is { } machine ? npc with { StateMachine = machine.Set("emerge", emerge ? 0 : 3) } : npc;
            var cell = MirageObjects.Walkable(player, (at.X - 30, at.Y + 2));
            npcId = await SpawnNpc(player, shown, cell.X, cell.Y, 0f);
            if (!MirageMod.IsCurrent(generation)) return;
        }
        // "Make a Wish" stays offered until this map's wishes are chosen (the flag is a character's).
        await SetQuestFlags(player, [MirageData.WishSelectedFlag], on: Granted(instance));
        if (!MirageMod.IsCurrent(generation)) return;
        await SendPlayerQuestFlags(player);
        if (!MirageMod.IsCurrent(generation) || npcId == 0) return;
        bool intro = greet && first && Chosen(instance).Length == 0;
        if (emerge)
        {
            // Her rig plays nothing until told: the 3.30 server starts emerge_01 right after her create, then emerge 1
            // (capture 2026-12-13 part4 seq 329764). Without it she stays unseen.
            await Animate(player, npcId, (0, MirageData.VarashtaEmergeClip));
            if (!MirageMod.IsCurrent(generation)) return;
            await SetEmerge(player, 1);
            // In the background: the caller may be the kill or message path, which must not wait. Her first line waits
            // a moment too: SpawnNpc hands back her id before her create is sent, and a line for an object the client
            // does not have yet is lost.
            _ = Settle(Task.Run(async () =>
            {
                await AreaDelay(player, 0.3);
                if (!MirageMod.IsCurrent(generation) || player.Closed || player.LeavingArea) return;
                if (intro && !player.Closed && !player.LeavingArea)
                    await Quietly(() => Send(player, InstanceNpcs.TextAudio(npcId, MirageData.VarashtaRow, MirageData.AudioIntro),
                        "0x01d4 Varashta: intro"));
                await AreaDelay(player, 1.2);
                if (!MirageMod.IsCurrent(generation) || player.Closed || player.LeavingArea) return;
                await Animate(player, npcId, (0, MirageData.VarashtaIdleClip));
                await SetEmerge(player, 2);
            }));
        }
        else
        {
            if (intro)
                await Send(player, InstanceNpcs.TextAudio(npcId, MirageData.VarashtaRow, MirageData.AudioIntro), "0x01d4 Varashta: intro");
            // Made again already emerged: her rig's clip 0 is emerge_01 (rig.amd), which leaves her unseen; the 3.30 server
            // creates her with Animated's clip 1, idle_01 (capture 2026-12-14 seq 123962). After her create, like the line.
            _ = Settle(Task.Run(async () =>
            {
                await AreaDelay(player, 0.3);
                if (!MirageMod.IsCurrent(generation) || player.Closed || player.LeavingArea) return;
                await Animate(player, npcId, (0, MirageData.VarashtaIdleClip));
            }));
        }
    }

    /// <summary>Plays clips on Varashta's rig for the player's own view of her: each pair is (kind, rig.amd clip), kind 0
    /// playing at once and kind 1 queued after it, as the 3.30 server sends them.</summary>
    static Task Animate(Player player, uint npcId, params (byte Kind, uint Clip)[] clips) =>
        Animate(player, npcId, "Varashta", clips);

    /// <summary>Plays clips on an object's rig (Varashta's, the Astral Chain's) for the player's own view.</summary>
    internal static async Task Animate(Player player, uint npcId, string what, params (byte Kind, uint Clip)[] clips)
    {
        if (npcId == 0 || player.Closed || player.LeavingArea) return;
        var previous = global::Program.ViewOf.Value;
        global::Program.ViewOf.Value = player;
        try
        {
            foreach (var (kind, clip) in clips)
                await Quietly(() => SendWorldRecord(player, npcId, InstanceProtocol.AnimationUpdate(npcId, kind, clip, 1f),
                    $"0x01b2 {what} 0x{npcId:x} clip {kind}/{clip}"));
        }
        finally { global::Program.ViewOf.Value = previous; }
    }

    static uint VarashtaId(Player player)
    {
        if (Npcs.Find(MirageData.VarashtaNpc) is not { } npc) return 0;
        lock (player.Npcs) return player.Npcs.FirstOrDefault(n => n.Value.Npc.Id == npc.Id).Key;
    }

    /// <summary>Varashta's <c>emerge</c> state, for the player's own view of her (an NPC is private to its player).</summary>
    static async Task SetEmerge(Player player, int value)
    {
        if (player.Closed || player.LeavingArea) return;
        if (Npcs.Find(MirageData.VarashtaNpc) is not { StateMachine: { } machine, Components: { } components } npc) return;
        int index = components.ToList().IndexOf("StateMachine");
        if (index < 0) return;
        uint npcId;
        lock (player.Npcs) npcId = player.Npcs.FirstOrDefault(n => n.Value.Npc.Id == npc.Id).Key;
        if (npcId == 0) return;
        var previous = global::Program.ViewOf.Value;
        global::Program.ViewOf.Value = player;
        try
        {
            // Only her look: a member leaving meanwhile must not stop the wish or the other members.
            await Quietly(() => SendWorldRecord(player, npcId, InstanceEntities.StateMachineUpdate(npcId, (byte)index, machine.Set("emerge", value)),
                $"0x02bc Varashta 0x{npcId:x} emerge={value}"));
        }
        finally { global::Program.ViewOf.Value = previous; }
    }

    /// <summary>How near Varashta a returning player must come for her line (the Initiator's own script plays it within
    /// 300 units, ~27 cells, of her).</summary>
    const int TellRange = 24;

    /// <summary>How long a returning player has to come to Varashta; a later entry waits again.</summary>
    const double TellWaitSeconds = 300;

    static async Task ChainBrokenLine(Player player, InstanceState instance, State state)
    {
        // Back from a completed mirage: the Initiator goes to stage 2, and to 3 (the djinn is freed) once the player comes
        // to Varashta, who then says one of her DjinnFreed lines ("The Astral Chain is broken."). The Initiator's own
        // script plays that line through a client global the 3.29 client never says it from (live: no line in
        // Client.txt at stage 3 with the player 6 cells from her), so the server sends it, as her other lines.
        // Told is the instance's mark, not the object's state: a send that failed midway leaves the object at 3 untold.
        if (state.Initiator is not { } initiator || Get(instance, KeyTold) == "1") return;
        long generation = MirageMod.Generation;
        if (!MirageMod.IsCurrent(generation)) return;
        if (initiator.State("activated") < 2) await MirageObjects.SetStates(player, initiator, ("activated", 2));
        // One wait per character: a newer entry takes over from an older wait, which stops at its next look.
        string name = CharacterName(player);
        var wait = new object();
        lock (state.Telling) state.Telling[name] = wait;
        bool Current()
        {
            lock (state.Telling) return MirageMod.IsCurrent(generation) && state.Telling.TryGetValue(name, out var w) && ReferenceEquals(w, wait);
        }
        try
        {
            bool near = false;
            for (double waited = 0; waited < TellWaitSeconds && !near; waited += 0.5)
            {
                if (!Current() || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)
                    || Get(instance, KeyTold) == "1") return;
                near = VarashtaOf(player) is { } varashta
                    && MirageObjects.Distance(player.Walk.Position(AreaTime(player)), (varashta.Npc.X, varashta.Npc.Y)) <= TellRange;
                // Real time, not the area's: an area's timer is dropped with the area, and this wait would never end.
                if (!near) await Task.Delay(500);
            }
            if (!near || !Current() || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return;
            if (!instance.SetState(KeyTold)) return;
            try
            {
                MirageMod.Log($"{name}: the Astral Chain is broken; the djinn in {player.Layout.Id} is free");
                await MirageObjects.SetStates(player, initiator, ("activated", 3));
                if (!MirageMod.IsCurrent(generation)) return;
                instance.ContentState[KeyTold] = "1";
            }
            catch
            {
                instance.ClearState(KeyTold);   // a later entry tells it again
                throw;
            }
            // Each member hears it from their own Varashta (her NPC is private to its player).
            foreach (var member in MirageObjects.Members(player).ToList())
            {
                if (!MirageMod.IsCurrent(generation)) return;
                if (VarashtaOf(member) is { } own)
                    await Quietly(() => Send(member, InstanceNpcs.TextAudio(own.Id, MirageData.VarashtaRow, MirageData.AudioDjinnFreed),
                        "0x01d4 Varashta: the djinn is freed"));
            }
        }
        finally { lock (state.Telling) if (state.Telling.TryGetValue(name, out var w) && ReferenceEquals(w, wait)) state.Telling.Remove(name); }
    }

    /// <summary>The player's own Varashta (an NPC is private to its player), or null.</summary>
    static (uint Id, SpawnedNpc Npc)? VarashtaOf(Player player)
    {
        lock (player.Npcs)
            foreach (var (id, npc) in player.Npcs)
                if (npc.Npc.Id == MirageData.VarashtaNpc) return (id, npc);
        return null;
    }

    /// <summary>A send to one member that must not stop the others or the caller (a member may be leaving).</summary>
    public static async Task Quietly(Func<Task> send)
    {
        try { await send(); }
        catch (Exception ex) { MirageMod.Log($"a send failed: {ex.GetType().Name}: {ex.Message}"); }
    }

    // ── The wish window ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Varashta's dialogue dispatches "wishes" (NPCTalk Introduction and Make a Wish).</summary>
    public static async Task<bool> RulesetEvent(Player player, uint npcId, SpawnedNpc npc, NpcCatalog.Talk talk, string ev)
    {
        if (!string.Equals(ev, MirageData.WishesEvent, StringComparison.OrdinalIgnoreCase)) return false;
        if (!Holds(player)) return false;
        await SendOffer(player, player.Instance);
        return true;
    }

    const string KeyThanked = "mirage.thanked";   // characters Varashta told "You have done well." here
    const int BrokenChainTalk = 3867;             // NPCTalk "The Broken Chain" (NPCTextAudio 25345, MirageBeatenFirst)

    /// <summary>
    /// A click on Varashta once the chain is broken: as in 3.30 she first says "You have done well. Zarokh's link to this
    /// place has been broken…" (once per character and captive), then her topics show as usual.
    /// </summary>
    public static async Task<bool?> Conversation(Player player, uint id, SpawnedNpc npc)
    {
        if (npc.Npc.Id != MirageData.VarashtaNpc || !Holds(player)) return null;
        var instance = player.Instance;
        if (!Completed(instance)) return null;
        string name = CharacterName(player);
        lock (instance.ContentState)
            if (Get(instance, KeyThanked).Split(',', StringSplitOptions.RemoveEmptyEntries).Contains(name)) return null;
        NpcCatalog.Talk? talk = null;
        for (int index = 0; index < 64 && talk is null; index++)
            if (Npcs.TalkOf(npc.Npc, index) is { } row && row.Row == BrokenChainTalk) talk = row;
        if (talk is null) return null;
        await ExecuteQuestConversation(player, id, npc, talk);
        if (!player.InNpcTalk) return null;
        // Heard: only now is the character marked, so a talk that did not open is offered again.
        lock (instance.ContentState)
        {
            var heard = Get(instance, KeyThanked).Split(',', StringSplitOptions.RemoveEmptyEntries);
            if (!heard.Contains(name)) instance.ContentState[KeyThanked] = string.Join(',', heard.Append(name));
        }
        return true;
    }

    static async Task SendOffer(Player player, InstanceState instance)
    {
        if (!Freed(instance) || !States.TryGetValue(instance, out var state)) return;
        if (Granted(instance))
        {
            await PlayerOf(player).Tell("This djinn's wish has been granted already.");
            return;
        }
        int[] rows;
        int round;
        await state.Gate.WaitAsync();
        try
        {
            rows = Offer(instance);
            round = Chosen(instance).Length + 1;
            if (rows.Length == 0 || Granted(instance)) return;
            state.Windows[CharacterName(player)] = (round, rows);
        }
        finally { state.Gate.Release(); }
        await SetQuestFlags(player, [MirageData.WishSelectedFlag], on: false);
        await SendPlayerQuestFlags(player);
        int rounds = Rounds(instance);
        await Send(player, InstanceRulesets.Data(MirageData.RulesetRow, MirageData.OfferPayload(rows)),
            $"0x2c9 FaridunRules op 1: wishes {string.Join(", ", rows)} (wish {round} of {rounds})");
        await Send(player, InstanceWaypoints.OpenUi(0x66), "0x7b open the wish window");
        if (rounds > 1) await PlayerOf(player).Tell($"Wish {round} of {rounds}.");
    }

    /// <summary>How long after a wish the next window of the same captive opens.</summary>
    const double NextWishSeconds = 1.5;

    /// <summary>C→S FaridunRules: <c>00 &lt;index&gt;</c> picks a wish of the window.</summary>
    public static async Task<bool> Action(Player player, ReadOnlyMemory<byte> payload)
    {
        if (player.Instance is not { } instance) return false;
        if (IsMirage(player)) return true;
        if (!Placed(instance) || !States.TryGetValue(instance, out var state)) return false;
        if (payload.Length < 2 || payload.Span[0] != 0) return true;
        int index = payload.Span[1];
        if (!Freed(instance)) return true;
        long generation = MirageMod.Generation;
        if (!MirageMod.IsCurrent(generation)) return true;
        MirageData.Wish wish;
        int[] chosen;
        await state.Gate.WaitAsync();
        try
        {
            if (!MirageMod.IsCurrent(generation)) return true;
            // The pick counts against the window this player was shown, while it is still the captive's current one: a
            // repeated packet, or a window a party member's pick has replaced, picks nothing.
            if (!state.Windows.Remove(CharacterName(player), out var shown)) return true;
            var rows = shown.Rows;
            if (Granted(instance) || shown.Round != Chosen(instance).Length + 1 || index >= rows.Length
                || MirageData.ByRow(rows[index]) is not { } picked) return true;
            wish = picked;
            chosen = [.. Chosen(instance), wish.Row];
            instance.ContentState[KeyWish] = string.Join(',', chosen);
            if (chosen.Length < Rounds(instance))
            {
                // Another wish: a new window without the wishes chosen, new cards first.
                int choices = Math.Clamp(GetInt(instance, KeyChoices), 1, MirageTuning.MaxChoices);
                var next = MirageData.Offer(GetInt(instance, KeySeed) + chosen.Length, choices, chosen, Rows(instance, KeyShown),
                    Level(player));
                instance.ContentState[KeyOffer] = string.Join(',', next.Select(w => w.Row));
                instance.ContentState[KeyShown] = string.Join(',', Rows(instance, KeyShown).Concat(next.Select(w => w.Row)).Distinct());
            }
        }
        finally { state.Gate.Release(); }
        if (!MirageMod.IsCurrent(generation) || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return true;
        int rounds = Rounds(instance);
        MirageMod.Log($"{CharacterName(player)}: wishes for {wish.Name} (FaridunWishes {wish.Row}), wish {chosen.Length} of {rounds}");

        uint npcId;
        lock (player.Npcs) npcId = player.Npcs.FirstOrDefault(n => n.Value.Npc.Id == MirageData.VarashtaNpc).Key;
        // A character's first wish: how to free the djinn (3.30 plays "Breaking the Chain"); later ones: the wish's own line.
        bool first = !player.Character.HasQuestFlag(MirageData.FirstWishFlag);
        if (first) await SetQuestFlags(player, [MirageData.FirstWishFlag]);
        if (!MirageMod.IsCurrent(generation)) return true;
        if (npcId != 0)
            await Quietly(() => Send(player, InstanceNpcs.TextAudio(npcId, MirageData.VarashtaRow, first ? MirageData.AudioBreakTheChain : wish.Line),
                $"0x01d4 Varashta: {(first ? "break the Astral Chain" : $"the wish for {wish.Name}")}"));
        if (chosen.Length < rounds)
        {
            // The client closes the window on a pick; the next one opens for the player who chose.
            _ = Settle(Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(NextWishSeconds));
                if (MirageMod.IsCurrent(generation) && !player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance))
                    await SendOffer(player, instance);
            }));
            return true;
        }

        foreach (var member in MirageObjects.Members(player).ToList())
        {
            if (!MirageMod.IsCurrent(generation)) return true;
            await SetQuestFlags(member, [MirageData.WishSelectedFlag]);
            await SendPlayerQuestFlags(member);
        }
        if (!MirageMod.IsCurrent(generation)) return true;
        if (state.Initiator is { } initiator) await MirageObjects.SetStates(player, initiator, ("activated", 1));
        // She opens the portal (emerge 5), then idles again (3).
        var members = MirageObjects.Members(player).ToList();
        foreach (var member in members)
        {
            if (!MirageMod.IsCurrent(generation)) return true;
            // 3.30: her portal opening (clip 5, then 3 queued) with emerge 5; closing (4, then idle 1) with emerge 3.
            await Animate(member, VarashtaId(member), (0, MirageData.VarashtaPortalStartClip), (1, MirageData.VarashtaPortalClip));
            await SetEmerge(member, 5);
        }
        if (At(instance) is { } at && MirageMod.IsCurrent(generation))
        {
            await state.Gate.WaitAsync();
            try
            {
                if (!MirageMod.IsCurrent(generation)) return true;
                // Opens with its animation (ready 0 → 1); made open at once if it was not there yet.
                if (state.Portal is { } closed) await MirageObjects.SetStates(player, closed, ("ready", 1));
                else await CreatePortal(player, state, at, ready: true);
            }
            finally { state.Gate.Release(); }
        }
        _ = Settle(Task.Run(async () =>
        {
            await AreaDelay(player, 2);
            if (!MirageMod.IsCurrent(generation)) return;
            foreach (var member in members)
            {
                if (!MirageMod.IsCurrent(generation)) return;
                await Animate(member, VarashtaId(member), (0, MirageData.VarashtaPortalEndClip), (1, MirageData.VarashtaIdleClip));
                await SetEmerge(member, 3);
            }
        }));
        return true;
    }

    static async Task CreatePortal(Player player, State state, (int X, int Y) at, bool ready)
    {
        if (state.Portal is not null) return;
        var cell = MirageObjects.Walkable(player, (at.X, at.Y + 30));
        if (MirageObjects.Describe(MirageData.Portal, cell.X, cell.Y, clickable: true, ("ready", ready ? 1 : 0)) is { } portal
            && await MirageObjects.Create(player, portal, $"Mirage: the Djinn portal at ({cell.X}, {cell.Y}){(ready ? "" : ", closed")}"))
            state.Portal = portal;
    }

    // ── Clicks: the captive (the wishes) and the portal (the mirage) ───────────────────────────────────────────

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!Holds(player) || !States.TryGetValue(player.Instance, out var state)) return false;
        SharedObject? target = state.Initiator is { } i && i.Id == use.TargetId ? i
            : state.Portal is { } p && p.Id == use.TargetId ? p : null;
        if (target is null) return false;
        if (!await MirageCaches.WalkUp(player, use, requestedAt, target)) return true;
        if (ReferenceEquals(target, state.Initiator)) await SendOffer(player, player.Instance);
        else await Enter(player, player.Instance, state);
        return true;
    }

    static ulong Made(InstanceState instance) => ulong.TryParse(Get(instance, KeyMirage), out ulong id) ? id : 0;

    static async Task Enter(Player player, InstanceState instance, State state)
    {
        var wishes = Chosen(instance).Select(MirageData.ByRow).OfType<MirageData.Wish>().ToList();
        if (!Granted(instance) || wishes.Count == 0 || state.Portal is not { } portal) return;
        ushort area = player.Layout.Hash;
        ulong existing = Made(instance);
        if (existing != 0)
        {
            if (!await AreaInstances.Gone(player, area, existing))
            {
                await Join(player, area, existing, Entrance(player, instance));
                return;
            }
            // Gone: a new one is made, broken already when its chain was (MirageRealm.Populated).
        }

        // One player makes the mirage; the others clicking meanwhile wait for it and join.
        TaskCompletionSource<ulong>? running = null, mine = null;
        ulong madeMeanwhile;
        lock (state)
        {
            // The answer writes the id before it clears Entering (under this lock): read it again here.
            madeMeanwhile = Made(instance);
            if (madeMeanwhile == existing)
            {
                madeMeanwhile = 0;
                running = state.Entering;
                if (running is null) state.Entering = mine = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
        var entry = Entrance(player, instance);
        if (madeMeanwhile != 0)
        {
            await Join(player, area, madeMeanwhile, entry);
            return;
        }
        if (running is not null)
        {
            ulong created;
            try { created = await running.Task.WaitAsync(EnterWait); }
            catch (TimeoutException) { return; }
            if (created != 0) await Join(player, area, created, entry);
            return;
        }

        void Complete(ulong id)
        {
            if (!mine!.TrySetResult(id)) return;
            lock (state) if (ReferenceEquals(state.Entering, mine)) state.Entering = null;
        }

        var back = MirageObjects.Walkable(player, (portal.X + 8, portal.Y));
        // The mirage has the map's layout: its entrance is the captive's cell and its way out the Djinn portal's (3.30).
        var link = new ReturnLink(area, player.InstanceNumber, back.X, back.Y) { Entry = entry, Exit = (portal.X, portal.Y) };
        var transfer = new PendingTransfer(area, 0, true, AtSpawn: entry is null, ArriveAt: entry)
        {
            CopyOf = new InstanceCopy(instance, player.Seed)
            {
                ExtraStats = MirageWishes.WithScarabs(player, MirageData.MirageStats(wishes, MirageTuning.For(instance.KeptAreaStats)), player.Seed),
            },
            LoadingScreen = MirageData.MirageLoadingScreen,
            // The map stays while the Mirage does, however long the players stay in it.
            HoldsPrevious = true,
            Done = response =>
            {
                ulong id = response.Ok ? response.Instance : 0;
                if (id != 0)
                {
                    var now = DateTime.UtcNow;
                    foreach (var (old, entry) in Handover)
                        if (now - entry.At > TimeSpan.FromMinutes(10)) Handover.TryRemove(old, out _);
                    Handover[id] = (link, now);
                    instance.ContentState[KeyMirage] = id.ToString();
                }
                Complete(id);
            },
        };
        // The answer (Done) comes after the transfer is under way; a refusal may never answer: these end the wait too.
        _ = player.Connection.Ended.Task.ContinueWith(_ => Complete(0), TaskScheduler.Default);
        _ = Task.Delay(EnterWait).ContinueWith(_ => Complete(0), TaskScheduler.Default);
        MirageMod.Log($"{CharacterName(player)}: enters a new Mirage of {player.Layout.Id} (wishes {string.Join(", ", wishes.Select(w => w.Name))})"
            + (Completed(instance) ? "; its chain is broken already" : ""));
        try { await ChangeArea(player, transfer, "enters the Mirage"); }
        catch
        {
            Complete(0);
            throw;
        }
    }

    static Task Join(Player player, ushort area, ulong instance, (int X, int Y)? entry)
    {
        MirageMod.Log($"{CharacterName(player)}: joins the Mirage {instance}");
        return ChangeArea(player, new PendingTransfer(area, instance, false, AtSpawn: entry is null, ArriveAt: entry)
        {
            LoadingScreen = MirageData.MirageLoadingScreen,
        }, "joins the Mirage");
    }

    /// <summary>The mirage's entrance: the captive's cell (the mirage has the map's layout), walkable.</summary>
    static (int X, int Y)? Entrance(Player player, InstanceState instance) =>
        At(instance) is { } at ? MirageObjects.Walkable(player, at) : null;

    // ── Unload ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Removes the objects; the next load makes them again from the instances' ContentState.</summary>
    public static void Clear()
    {
        foreach (var (instance, state) in States)
        {
            TaskCompletionSource<ulong>? entering;
            lock (state)
            {
                entering = state.Entering;
                state.Entering = null;
            }
            entering?.TrySetResult(0);
            if (state.Initiator is { } initiator) MirageObjects.Remove(instance, initiator);
            if (state.Portal is { } portal) MirageObjects.Remove(instance, portal);
        }
        States.Clear();
        Handover.Clear();
    }

    public static async Task Settle(Task task)
    {
        try { await task; }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
        catch (Exception e) { MirageMod.Log($"error: {e}"); }
    }
}
