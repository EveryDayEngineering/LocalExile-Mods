using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.Mirage;

/// <summary>Where the mirage returns its players: the map instance and a cell beside its Djinn portal.</summary>
sealed record ReturnLink(ushort Area, ulong Instance, int X, int Y)
{
    public override string ToString() => $"{Area},{Instance},{X},{Y}";

    public static ReturnLink? Parse(string? text)
    {
        var parts = (text ?? "").Split(',');
        return parts.Length == 4 && ushort.TryParse(parts[0], out ushort area) && ulong.TryParse(parts[1], out ulong instance)
            && int.TryParse(parts[2], out int x) && int.TryParse(parts[3], out int y) ? new(area, instance, x, y) : null;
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
    const string KeyOffer = "mirage.offer";       // the three FaridunWishes rows
    const string KeyWish = "mirage.wish";         // the chosen row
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
    static int? Wish(InstanceState instance) => int.TryParse(Get(instance, KeyWish), out int v) ? v : null;
    static bool Completed(InstanceState instance) => Get(instance, KeyComplete) == "1";

    static (int X, int Y)? At(InstanceState instance)
    {
        var parts = Get(instance, KeyAt).Split(',');
        return parts.Length == 2 && int.TryParse(parts[0], out int x) && int.TryParse(parts[1], out int y) ? (x, y) : null;
    }

    static int[] Offer(InstanceState instance) =>
        [.. Get(instance, KeyOffer).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => int.TryParse(s, out int v) ? v : -1)
            .Where(v => v >= 0)];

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

    static int MapStat(Player player, string name) =>
        (player.Instance.KeptAreaStats ?? AreaLeagueStats(player)).GetValueOrDefault(global::Stat.Of(name));

    /// <summary>A map that may hold a captive: maps only, not a mirage, not a no-extra-content map.</summary>
    static bool CanHost(Player player) =>
        player.Instance is not null && !IsMirage(player) && MapDevices.IsMapArea(player.Layout.Hash)
        && MapStat(player, "map_nuke_everything") == 0 && MapStat(player, "atlas_keystone_no_extra_content") == 0
        && AllowsRandomLeagueEncounters(player);

    static bool Rolls(int populationSeed) =>
        new Random(populationSeed ^ RollSalt).Next(100) < MirageMod.Settings.mirage_chance;

    // ── The area's ruleset: FaridunRules where a captive is (or will be) and in every mirage ─────────────────────

    public static (byte Row, byte? PreloadGroup)? Ruleset(Player player)
    {
        if (player.Instance is not { } instance) return null;
        if (IsMirage(player)) return (MirageData.RulesetRow, null);
        string placed = Get(instance, KeyPlaced);
        if (placed == "1") return (MirageData.RulesetRow, null);
        if (placed == "0" || !CanHost(player)) return null;
        return Rolls(AreaPopulation.PopulationSeed(player.Layout.Hash, player.Seed)) ? (MirageData.RulesetRow, null) : null;
    }

    // ── A new map instance: the roll and the captive's spot ─────────────────────────────────────────────────────

    public static void Populated(AreaPopulated area)
    {
        var player = area.Player;
        var instance = player.Instance;
        if (instance is null || IsMirage(player) || instance.ContentState.ContainsKey(KeyPlaced)) return;
        if (!CanHost(player) || !Rolls(area.Seed))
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
        var offer = MirageData.Offer(area.Seed ^ OfferSalt);
        instance.ContentState[KeyAt] = $"{at.X},{at.Y}";
        instance.ContentState[KeyGuards] = MirageData.CaptiveGuards.ToString();
        instance.ContentState[KeyOffer] = string.Join(',', offer.Select(w => w.Row));
        instance.ContentState[KeyPlaced] = "1";
        MirageMod.Log($"{CharacterName(player)}: a captive djinn in {player.Layout.Id} at ({at.X}, {at.Y}); "
            + $"wishes {string.Join(", ", offer.Select(w => $"{w.Name} ({w.Row})"))}");
    }

    // ── Building the shared objects (once per instance and load of the mod) and each player's view ─────────────

    public static async Task Generated(Player player)
    {
        if (!Holds(player)) return;
        await Build(player, player.Instance);
    }

    public static async Task Entered(Player player)
    {
        if (!Holds(player)) return;
        var instance = player.Instance;
        var state = await Build(player, instance);
        if (state is null) return;
        if (state.Initiator is { } initiator) MirageObjects.Block(player, initiator);
        if (state.Portal is { } portal) MirageObjects.Block(player, portal);
        if (Freed(instance)) await ShowVarashta(player, instance, state, greet: true);
        if (Completed(instance) && Get(instance, KeyTold) != "1") _ = Settle(ChainBrokenLine(player, instance, state));
    }

    static async Task<State?> Build(Player player, InstanceState instance)
    {
        var state = States.GetValue(instance, _ => new State());
        await state.Gate.WaitAsync();
        try
        {
            if (state.Built || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return state;
            if (At(instance) is not { } at) return null;
            state.Built = true;

            int stage = Completed(instance) ? Get(instance, KeyTold) == "1" ? 3 : 2 : Wish(instance) is null ? 0 : 1;
            int warlock = Freed(instance) ? 4 : GetInt(instance, KeyGuards);
            if (MirageObjects.Describe(MirageData.Initiator, at.X, at.Y, clickable: true,
                    ("activated", stage), ("warlock", warlock)) is { } initiator
                && await MirageObjects.Create(player, initiator, $"Mirage: the captive djinn at ({at.X}, {at.Y})"))
                state.Initiator = initiator;
            if (Wish(instance) is not null) await CreatePortal(player, state, at);

            if (Get(instance, KeySpawned) != "1")
            {
                instance.ContentState[KeySpawned] = "1";
                await SpawnGuards(player, instance, state, at);
            }
            return state;
        }
        catch (Exception e) when (e is not (IOException or ObjectDisposedException or OperationCanceledException))
        {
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

    /// <summary>A MonsterPacks row around a cell, as normal monsters of the area level.</summary>
    public static async Task<int> SpawnPack(Player player, string packId, (int X, int Y) at, byte level, Random rng)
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
            if (await SpawnMonster(player, variety, level, m.Rarity, m.X, m.Y, log: false, alone: false,
                    placement: MonsterPlacement.Established, instanceOwned: true) != 0)
                spawned++;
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
        if (state.Initiator is { } initiator)
            await MirageObjects.SetStates(player, initiator, ("warlock", left > 0 ? left : 4));
        if (left > 0) return;
        MirageMod.Log($"{CharacterName(player)}: the captive djinn's guards are dead; Varashta is free");
        foreach (var member in MirageObjects.Members(player).ToList())
            await ShowVarashta(member, instance, state, greet: true);
    }

    static string? GuardVariety() => Monsters.Find(MirageData.CaptiveGuard)?.Id;

    static async Task ShowVarashta(Player player, InstanceState instance, State state, bool greet)
    {
        if (At(instance) is not { } at || Npcs.Find(MirageData.VarashtaNpc) is not { Supported: true } npc) return;
        uint npcId;
        lock (player.Npcs) npcId = player.Npcs.FirstOrDefault(n => n.Value.Npc.Id == npc.Id).Key;
        bool first;
        lock (state.Greeted) first = state.Greeted.Add(CharacterName(player));
        bool emerge = false;
        if (npcId == 0)
        {
            // Varashta.ot: emerge 0 hides her (no rendering, not targetable), 1 plays her emerging, 2 makes her
            // targetable, 3 is her idle after the portal. A first meeting plays the emergence; a return shows her idle.
            emerge = greet && first && Wish(instance) is null;
            var shown = npc.StateMachine is { } machine ? npc with { StateMachine = machine.Set("emerge", emerge ? 0 : 3) } : npc;
            var cell = MirageObjects.Walkable(player, (at.X - 30, at.Y + 2));
            npcId = await SpawnNpc(player, shown, cell.X, cell.Y, 0f);
        }
        // "Make a Wish" stays offered until this map's wish is chosen (the flag is a character's).
        await SetQuestFlags(player, [MirageData.WishSelectedFlag], on: Wish(instance) is not null);
        await SendPlayerQuestFlags(player);
        if (npcId == 0) return;
        if (emerge)
        {
            await SetEmerge(player, 1);
            // In the background: the caller may be the kill or message path, which must not wait.
            _ = Settle(Task.Run(async () =>
            {
                await AreaDelay(player, 1.5);
                await SetEmerge(player, 2);
            }));
        }
        if (greet && first && Wish(instance) is null)
            await Send(player, InstanceNpcs.TextAudio(npcId, MirageData.VarashtaRow, MirageData.AudioIntro), "0x01d4 Varashta: intro");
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
        if (initiator.State("activated") < 2) await MirageObjects.SetStates(player, initiator, ("activated", 2));
        // One wait per character: a newer entry takes over from an older wait, which stops at its next look.
        string name = CharacterName(player);
        var wait = new object();
        lock (state.Telling) state.Telling[name] = wait;
        bool Current() { lock (state.Telling) return state.Telling.TryGetValue(name, out var w) && ReferenceEquals(w, wait); }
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
                instance.ContentState[KeyTold] = "1";
            }
            catch
            {
                instance.ClearState(KeyTold);   // a later entry tells it again
                throw;
            }
            // Each member hears it from their own Varashta (her NPC is private to its player).
            foreach (var member in MirageObjects.Members(player).ToList())
                if (VarashtaOf(member) is { } own)
                    await Quietly(() => Send(member, InstanceNpcs.TextAudio(own.Id, MirageData.VarashtaRow, MirageData.AudioDjinnFreed),
                        "0x01d4 Varashta: the djinn is freed"));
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

    static async Task SendOffer(Player player, InstanceState instance)
    {
        if (!Freed(instance)) return;
        if (Wish(instance) is not null)
        {
            await PlayerOf(player).Tell("This djinn's wish has been granted already.");
            return;
        }
        var rows = Offer(instance);
        if (rows.Length == 0) return;
        await SetQuestFlags(player, [MirageData.WishSelectedFlag], on: false);
        await SendPlayerQuestFlags(player);
        await Send(player, InstanceRulesets.Data(MirageData.RulesetRow, MirageData.OfferPayload(rows)),
            $"0x2c9 FaridunRules op 1: wishes {string.Join(", ", rows)}");
        await Send(player, InstanceWaypoints.OpenUi(0x66), "0x7b open the wish window");
    }

    /// <summary>C→S FaridunRules: <c>00 &lt;index&gt;</c> picks a wish of the window.</summary>
    public static async Task<bool> Action(Player player, ReadOnlyMemory<byte> payload)
    {
        if (player.Instance is not { } instance) return false;
        if (IsMirage(player)) return true;
        if (!Placed(instance) || !States.TryGetValue(instance, out var state)) return false;
        if (payload.Length < 2 || payload.Span[0] != 0) return true;
        int index = payload.Span[1];
        var rows = Offer(instance);
        if (index >= rows.Length || !Freed(instance) || MirageData.ByRow(rows[index]) is not { } wish) return true;
        await state.Gate.WaitAsync();
        try
        {
            if (Wish(instance) is not null) return true;
            instance.ContentState[KeyWish] = wish.Row.ToString();
        }
        finally { state.Gate.Release(); }
        MirageMod.Log($"{CharacterName(player)}: wishes for {wish.Name} (FaridunWishes {wish.Row})");

        foreach (var member in MirageObjects.Members(player).ToList())
        {
            await SetQuestFlags(member, [MirageData.WishSelectedFlag]);
            await SendPlayerQuestFlags(member);
        }
        uint npcId;
        lock (player.Npcs) npcId = player.Npcs.FirstOrDefault(n => n.Value.Npc.Id == MirageData.VarashtaNpc).Key;
        if (npcId != 0)
            await Send(player, InstanceNpcs.TextAudio(npcId, MirageData.VarashtaRow, MirageData.AudioWishGranted), "0x01d4 Varashta: wish granted");
        if (state.Initiator is { } initiator) await MirageObjects.SetStates(player, initiator, ("activated", 1));
        // She opens the portal (emerge 5), then idles again (3).
        var members = MirageObjects.Members(player).ToList();
        foreach (var member in members) await SetEmerge(member, 5);
        if (At(instance) is { } at)
        {
            await state.Gate.WaitAsync();
            try { await CreatePortal(player, state, at); }
            finally { state.Gate.Release(); }
        }
        _ = Settle(Task.Run(async () =>
        {
            await AreaDelay(player, 2);
            foreach (var member in members) await SetEmerge(member, 3);
        }));
        return true;
    }

    static async Task CreatePortal(Player player, State state, (int X, int Y) at)
    {
        if (state.Portal is not null) return;
        var cell = MirageObjects.Walkable(player, (at.X, at.Y + 30));
        if (MirageObjects.Describe(MirageData.Portal, cell.X, cell.Y, clickable: true, ("ready", 1)) is { } portal
            && await MirageObjects.Create(player, portal, $"Mirage: the Djinn portal at ({cell.X}, {cell.Y})"))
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
        if (Wish(instance) is not { } row || MirageData.ByRow(row) is not { } wish || state.Portal is not { } portal) return;
        ushort area = player.Layout.Hash;
        ulong existing = Made(instance);
        if (existing != 0)
        {
            if (!await AreaInstances.Gone(player, area, existing))
            {
                await Join(player, area, existing);
                return;
            }
            if (Completed(instance))
            {
                await PlayerOf(player).Tell("The Mirage has faded.");
                return;
            }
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
        if (madeMeanwhile != 0)
        {
            await Join(player, area, madeMeanwhile);
            return;
        }
        if (running is not null)
        {
            ulong created;
            try { created = await running.Task.WaitAsync(EnterWait); }
            catch (TimeoutException) { return; }
            if (created != 0) await Join(player, area, created);
            return;
        }

        void Complete(ulong id)
        {
            if (!mine!.TrySetResult(id)) return;
            lock (state) if (ReferenceEquals(state.Entering, mine)) state.Entering = null;
        }

        var back = MirageObjects.Walkable(player, (portal.X + 8, portal.Y));
        var link = new ReturnLink(area, player.InstanceNumber, back.X, back.Y);
        var transfer = new PendingTransfer(area, 0, true, AtSpawn: true)
        {
            CopyOf = new InstanceCopy(instance, player.Seed) { ExtraStats = MirageData.MirageStats(wish) },
            LoadingScreen = MirageData.MirageLoadingScreen,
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
        MirageMod.Log($"{CharacterName(player)}: enters a new Mirage of {player.Layout.Id} (wish {wish.Name})");
        try { await ChangeArea(player, transfer, "enters the Mirage"); }
        catch
        {
            Complete(0);
            throw;
        }
    }

    static Task Join(Player player, ushort area, ulong instance)
    {
        MirageMod.Log($"{CharacterName(player)}: joins the Mirage {instance}");
        return ChangeArea(player, new PendingTransfer(area, instance, false, AtSpawn: true)
        {
            LoadingScreen = MirageData.MirageLoadingScreen,
        }, "joins the Mirage");
    }

    // ── Unload ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Removes the objects; the next load makes them again from the instances' ContentState.</summary>
    public static void Clear()
    {
        foreach (var (instance, state) in States)
        {
            if (state.Initiator is { } initiator) MirageObjects.Remove(instance, initiator);
            if (state.Portal is { } portal) MirageObjects.Remove(instance, portal);
        }
        States.Clear();
    }

    public static async Task Settle(Task task)
    {
        try { await task; }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
        catch (Exception e) { MirageMod.Log($"error: {e}"); }
    }
}
