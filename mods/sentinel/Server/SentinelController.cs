using System.Buffers.Binary;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Mods.Sentinel;

/// <summary>
/// The Sentinel Controller (3.18.0): its power tree (SentinelPassives, a 9x8 grid of nodes joined by filaments), Sentinel
/// Power gained from empowered enemies, and the bonuses of the powered nodes. Changes to the filaments take effect on
/// entering the next area.
/// </summary>
/// <remarks>
/// <para>Wire (client 3.29.3c): C→S 0x0294 carries the filaments the player set (12 bytes) and the client's Sentinel
/// Power (u32 LE, ignored); the client sends it only when the tree powers at least one Sentinel slot. S→C 0x0294 has the
/// same 16 bytes and replaces the client's state; S→C 0x0295 carries the Sentinel Power (u32 BE); SentinelRules data
/// <c>[6]</c> plays the level-up effect for the Sentinel Power last sent.</para>
/// <para>Filaments: a link joins two grid neighbours where the client's layout graph has a bit. Its value takes
/// <c>max(W[cost])</c> bits of its two nodes (W = 0,1,2,2,3,3,3,3, then 4), packed LSB-first in the order of the doubled
/// grid (row 2y the links (x,y)-(x+1,y), row 2y+1 the links (x,y)-(x,y+1)). Power flows over a link whose value is at
/// least the cost of both of its nodes.</para>
/// </remarks>
internal static class SentinelController
{
    internal const string ControllerItem = "Metadata/Items/QuestItems/Sentinel/Controller";
    const string SaveKey = "sentinel.controller";
    const ushort StateId = 0x0294, PowerId = 0x0295;
    const int Width = 9, Height = 8, LinkBytes = 12;
    const byte LevelUpEffect = 6;

    static readonly byte[] Graph = [0x08, 0x8A, 0x76, 0xBF, 0x51, 0xFC, 0x07, 0xFE, 0xFB, 0xAF, 0xAD, 0x54, 0xB6, 0x97, 0xC9, 0x78];
    static readonly int[] Widths = [0, 1, 2, 2, 3, 3, 3, 3];

    internal static readonly string[] UnlockFlags = ["SentinelUnlockedDrone1", "SentinelUnlockedDrone2", "SentinelUnlockedDrone3"];
    static readonly uint[] Unlocks = [Stat.SentinelDrone1Unlocked, Stat.SentinelDrone2Unlocked, Stat.SentinelDrone3Unlocked];

    /// <summary>A node's stat: whom it applies to (0 every Sentinel, 1 Stalker, 2 Pandemonium, 3 Apex, 4 the player),
    /// the stat applied and its value.</summary>
    sealed record NodeStat(int Kind, uint Applied, int Value);

    /// <summary>A grid cell: its cost in Sentinel Power, the Sentinel type its slot holds (-1 for none) and its stats.</summary>
    sealed record Node(int Cost, int Slot, NodeStat[] Stats);

    sealed class Tree
    {
        public required Node[] Nodes;
        public required int Root;
        /// <summary>The slot cells, in the client's order (SentinelPassives rows).</summary>
        public required int[] Slots;
        /// <summary>Per doubled-grid cell: the bit offset of its link's value and its width (0 for no link).</summary>
        public required int[] Offset, Bits;
        public required int TotalBits;
        /// <summary>The Sentinel Power at which each power level starts (index = level - 1).</summary>
        public required uint[] Levels;
    }

    /// <summary>What the powered nodes give: per kind, the applied stats' sums; and which slots are powered.</summary>
    internal sealed class Bonuses
    {
        public static readonly Bonuses None = new();
        public readonly Dictionary<uint, int>[] Kinds = [new(), new(), new(), new(), new()];
        public readonly bool[] Slots = new bool[3];
    }

    sealed class State
    {
        public byte[] Links = new byte[LinkBytes];
        public byte[] Applied = new byte[LinkBytes];
        public uint Power;
        public bool Dirty;
        /// <summary>The player bonuses or slots changed on entering: the player's stats are rebuilt.</summary>
        public bool Restat = true;
        public Bonuses Bonuses = Bonuses.None;
    }

    static Tree? tree;
    static bool loaded;
    static readonly Dictionary<string, State> states = new(StringComparer.OrdinalIgnoreCase);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, SemaphoreSlim> GainGates = new();
    static IModuleContext? host;

    /// <summary>Gives every character the Controller and all three slots, whatever its tree powers.</summary>
    internal static bool UnlockAllSlots = true;

    internal static void Register(string id, IModuleContext module)
    {
        host = module;
        GameEvents.Packet(StateId).Add(id, Edit);
        GameEvents.BeforeEnterMessages.Add(id, EnterMessages);
        GameEvents.PlayerEntered.Add(id, Entered);
        GameEvents.PlayerLeaving.Add(id, (player, _) => { Save(player); return Task.CompletedTask; });
        GameEvents.CharacterAtRest.Add(id, AtRest);
        GameEvents.ItemUse.Add(id, Use);
        GameEvents.Stats.Add(id, PlayerStats);
    }

    /// <summary>Unload or reload: what was gained since the last save is written.</summary>
    internal static void Clear()
    {
        lock (states)
        {
            foreach (var (character, state) in states)
                lock (state)
                    if (state.Dirty)
                        try { Write(character, state); }
                        catch (Exception e) { host?.Log($"Sentinel: saving {character}'s Controller failed: {e.Message}"); }
            states.Clear();
        }
        (tree, loaded) = (null, false);
        host = null;
    }

    static Tree? Layout()
    {
        if (loaded) return tree;
        loaded = true;
        try { tree = Build(); }
        catch (Exception e) { host?.Log($"Sentinel: the Controller's tree did not load: {e.Message}"); }
        if (tree is null) host?.Log("Sentinel: no Controller tree in this client; the Controller is off");
        return tree;
    }

    static Tree? Build()
    {
        var passives = ClientTables.TableOrNull("SentinelPassives");
        var types = ClientTables.TableOrNull("SentinelPassiveTypes");
        var stats = ClientTables.TableOrNull("SentinelPassiveStats");
        var levels = ClientTables.TableOrNull("SentinelPowerExpLevels");
        if (passives is null || types is null || stats is null || levels is null) return null;
        var nodes = new Node?[Width * Height];
        int root = -1;
        var slots = new List<int>();
        foreach (var row in passives)
        {
            int x = row.Int("__col5"), y = row.Int("__col6");
            if (x is < 0 or >= Width || y is < 0 or >= Height) return null;
            int cell = y * Width + x;
            var type = types.Row(row.Int("PassiveType"));
            string kind = type?.Text("Id") ?? "";
            int slot = type is { } t && kind.StartsWith("DroneSlot", StringComparison.Ordinal) ? t.IntOrNull("DroneType") ?? -1 : -1;
            int[] ids = row.Ints("Stats"), values = row.Ints("__col4");
            var list = new List<NodeStat>();
            for (int i = 0; i < ids.Length && i < values.Length; i++)
                if (stats.Row(ids[i]) is { } s)
                    // SentinelPassiveStats' columns are Stats rows; a stat's id is its row + 1.
                    list.Add(new(s.Int("__col2"), (uint)(s.Int("__col1") + 1), values[i]));
            nodes[cell] = new(Math.Max(0, row.Int("__col10")), slot is >= 0 and < 3 ? slot : -1, [.. list]);
            if (kind == "Root") root = cell;
            if (slot is >= 0 and < 3) slots.Add(cell);
        }
        if (root < 0 || slots.Count == 0) return null;
        var all = nodes.Select(n => n ?? new Node(0, -1, [])).ToArray();

        int cells = Width * (2 * Height - 1);
        var offset = new int[cells];
        var bits = new int[cells];
        int total = 0;
        for (int r = 0; r < 2 * Height - 1; r++)
            for (int c = 0; c < Width; c++)
            {
                int i = r * Width + c;
                if (Ends(r, c) is not var (a, b) || !GraphBit(r, c)) continue;
                offset[i] = total;
                bits[i] = Math.Max(WidthOf(all[a].Cost), WidthOf(all[b].Cost));
                total += bits[i];
            }
        if (total > LinkBytes * 8) return null;
        var starts = levels.OrderBy(l => l.Int("__col0")).Select(l => (uint)l.Long("__col1")).ToArray();
        if (starts.Length == 0) return null;
        return new Tree
        {
            Nodes = all, Root = root, Slots = [.. slots], Offset = offset, Bits = bits, TotalBits = total, Levels = starts,
        };
    }

    static int WidthOf(int cost) => cost < Widths.Length ? Widths[cost] : 4;

    /// <summary>The two cells a doubled-grid cell's link joins: (x,y)-(x+1,y) on even rows, (x,y)-(x,y+1) on odd rows.</summary>
    static (int A, int B)? Ends(int r, int c)
    {
        int y = r / 2;
        if (r % 2 == 0) return c + 1 < Width ? (y * Width + c, y * Width + c + 1) : null;
        return y + 1 < Height ? (y * Width + c, (y + 1) * Width + c) : null;
    }

    /// <summary>The layout graph's bit for a doubled-grid cell: rows alternate 8 horizontal and 9 vertical links.</summary>
    static bool GraphBit(int r, int c)
    {
        int i = r / 2 * 17 + (r % 2) * 8 + c;
        return i >> 3 < Graph.Length && (Graph[i >> 3] >> (i & 7) & 1) != 0;
    }

    static int LinkCell(int a, int b)
    {
        if (a > b) (a, b) = (b, a);
        int ax = a % Width, ay = a / Width, bx = b % Width, by = b / Width;
        if (ay == by && bx == ax + 1) return 2 * ay * Width + ax;
        if (ax == bx && by == ay + 1) return (2 * ay + 1) * Width + ax;
        return -1;
    }

    static int LinkValue(Tree t, byte[] links, int a, int b)
    {
        int cell = LinkCell(a, b);
        if (cell < 0 || t.Bits[cell] == 0) return 0;
        int value = 0;
        for (int j = 0; j < t.Bits[cell]; j++)
        {
            int k = t.Offset[cell] + j;
            value |= (links[k >> 3] >> (k & 7) & 1) << j;
        }
        return value;
    }

    static bool Passes(Tree t, byte[] links, int a, int b) =>
        LinkValue(t, links, a, b) >= Math.Max(0, Math.Max(t.Nodes[a].Cost, t.Nodes[b].Cost));

    /// <summary>Neighbours in the client's order: x-1, x+1, y-1, y+1.</summary>
    static IEnumerable<int> Neighbours(int cell)
    {
        int x = cell % Width, y = cell / Width;
        if (x > 0) yield return cell - 1;
        if (x + 1 < Width) yield return cell + 1;
        if (y > 0) yield return cell - Width;
        if (y + 1 < Height) yield return cell + Width;
    }

    static int Level(Tree t, uint power)
    {
        int level = 0;
        for (int i = 0; i < t.Levels.Length && t.Levels[i] <= power; i++) level = i + 1;
        return Math.Max(1, level);
    }

    /// <summary>The cells the filaments power with this much Sentinel Power, as the client works it out: first the
    /// shortest routes from the root to each slot it can afford, then every other node reachable, breadth first.</summary>
    static bool[] Powered(Tree t, byte[] links, int budget)
    {
        int n = t.Nodes.Length;
        var selected = new bool[n];
        var order = new List<int> { t.Root };
        selected[t.Root] = true;
        var paths = new List<List<int>>();
        foreach (int slot in t.Slots)
            if (Route(t, links, slot) is { } path) paths.Add(path);
        foreach (var path in paths.OrderBy(p => p.Count))
        {
            int extra = path.Where(c => !selected[c]).Sum(c => t.Nodes[c].Cost);
            if (extra > budget) continue;
            budget -= extra;
            foreach (int c in path)
                if (!selected[c]) { selected[c] = true; order.Add(c); }
        }
        var queue = new Queue<int>(order);
        int guard = 0;
        while (queue.Count > 0 && guard++ < 10_000)
        {
            int cell = queue.Dequeue();
            if (!selected[cell])
            {
                if (t.Nodes[cell].Cost > budget) continue;
                selected[cell] = true;
                budget -= t.Nodes[cell].Cost;
            }
            foreach (int next in Neighbours(cell))
                if (!selected[next] && t.Nodes[next].Cost <= budget && Passes(t, links, cell, next))
                    queue.Enqueue(next);
        }
        return selected;
    }

    /// <summary>A slot's shortest route to the root, from the cell after the root to the slot; null without one.</summary>
    static List<int>? Route(Tree t, byte[] links, int slot)
    {
        var parent = new int[t.Nodes.Length];
        Array.Fill(parent, -2);
        parent[slot] = -1;
        var queue = new Queue<int>([slot]);
        while (queue.Count > 0)
        {
            int cell = queue.Dequeue();
            if (cell == t.Root) break;
            foreach (int next in Neighbours(cell))
                if (parent[next] == -2 && Passes(t, links, cell, next))
                {
                    parent[next] = cell;
                    queue.Enqueue(next);
                }
        }
        if (parent[t.Root] == -2) return null;
        var path = new List<int>();
        for (int c = parent[t.Root]; c >= 0 && path.Count < 200; c = parent[c]) path.Add(c);
        return path;
    }

    static Bonuses BonusesOf(Tree t, byte[] links, uint power)
    {
        var powered = Powered(t, links, Level(t, power));
        var bonuses = new Bonuses();
        for (int cell = 0; cell < powered.Length; cell++)
        {
            if (!powered[cell]) continue;
            var node = t.Nodes[cell];
            if (node.Slot >= 0) bonuses.Slots[node.Slot] = true;
            foreach (var s in node.Stats)
                if (s.Kind is >= 0 and < 5)
                    bonuses.Kinds[s.Kind][s.Applied] = bonuses.Kinds[s.Kind].GetValueOrDefault(s.Applied) + s.Value;
        }
        return bonuses;
    }

    /// <summary>Filaments the client may send: no bits past the layout's, and at least one slot powered.</summary>
    static bool Valid(Tree t, byte[] links, uint power)
    {
        for (int k = t.TotalBits; k < LinkBytes * 8; k++)
            if ((links[k >> 3] >> (k & 7) & 1) != 0) return false;
        var powered = Powered(t, links, Level(t, power));
        return t.Slots.Any(s => powered[s]);
    }

    static State StateOf(Player player)
    {
        string character = CharacterName(player);
        lock (states)
        {
            if (states.TryGetValue(character, out var state)) return state;
            var t = Layout();
            state = Read(character, t);
            if (t is not null) state.Bonuses = BonusesOf(t, state.Applied, state.Power);
            states[character] = state;
            return state;
        }
    }

    /// <summary>A new Controller's filaments. The client refuses any change that leaves no Sentinel slot powered, so a
    /// Controller starts with the root's link to the Stalker slot filled (3 of the 4 starting power units). The retail
    /// starting layout is not known; this is an estimate.</summary>
    static byte[] Starter(Tree t)
    {
        var links = new byte[LinkBytes];
        foreach (int slot in t.Slots)
        {
            int cell = LinkCell(t.Root, slot);
            if (t.Nodes[slot].Slot != 0 || cell < 0 || t.Bits[cell] == 0) continue;
            int value = Math.Min(t.Nodes[slot].Cost, (1 << t.Bits[cell]) - 1);
            for (int j = 0; j < t.Bits[cell]; j++)
                if ((value >> j & 1) != 0)
                {
                    int k = t.Offset[cell] + j;
                    links[k >> 3] |= (byte)(1 << (k & 7));
                }
        }
        return links;
    }

    static State Read(string character, Tree? t)
    {
        var state = new State();
        if (CharacterSaves.ModuleData(character, SaveKey) is not { Length: > 0 } text)
        {
            if (t is not null) (state.Links, state.Applied) = (Starter(t), Starter(t));
            return state;
        }
        var parts = text.Split('|');
        try
        {
            if (parts.Length >= 4 && parts[0] == "1")
            {
                if (Convert.FromHexString(parts[1]) is { Length: LinkBytes } links) state.Links = links;
                if (Convert.FromHexString(parts[2]) is { Length: LinkBytes } applied) state.Applied = applied;
                if (uint.TryParse(parts[3], out uint power)) state.Power = power;
            }
        }
        catch (FormatException) { host?.Log($"Sentinel: {character}'s saved Controller is unreadable; it starts empty"); }
        return state;
    }

    static void Write(string character, State state)
    {
        string text = $"1|{Convert.ToHexString(state.Links)}|{Convert.ToHexString(state.Applied)}|{state.Power}";
        if (CharacterSaves.ChangeModuleData(character, SaveKey, _ => text)) state.Dirty = false;
    }

    static void Save(Player player)
    {
        string character;
        try { character = CharacterName(player); }
        catch (Exception) { return; }
        State? state;
        lock (states) states.TryGetValue(character, out state);
        if (state is null) return;
        lock (state)
            if (state.Dirty)
                try { Write(character, state); }
                catch (Exception e) { host?.Log($"Sentinel: saving {character}'s Controller failed: {e.Message}"); }
    }

    static Task AtRest(Player player)
    {
        Save(player);
        lock (states) states.Remove(CharacterName(player));
        return Task.CompletedTask;
    }

    static byte[] StateMessage(State state)
    {
        var bytes = new byte[2 + LinkBytes + 4];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, StateId);
        state.Links.CopyTo(bytes, 2);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(2 + LinkBytes), state.Power);
        return bytes;
    }

    static byte[] PowerMessage(uint power)
    {
        var bytes = new byte[6];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, PowerId);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(2), power);
        return bytes;
    }

    /// <summary>Entering an area: what the player set last takes effect, and the client gets the tree.</summary>
    static IEnumerable<(string Log, byte[] Message)> EnterMessages(Player player)
    {
        if (Layout() is not { } t) return [];
        var state = StateOf(player);
        byte[] message;
        lock (state)
        {
            if (!state.Applied.AsSpan().SequenceEqual(state.Links))
            {
                state.Applied = (byte[])state.Links.Clone();
                state.Dirty = true;
            }
            var bonuses = BonusesOf(t, state.Applied, state.Power);
            state.Restat |= !bonuses.Slots.SequenceEqual(state.Bonuses.Slots) || !Same(bonuses.Kinds[4], state.Bonuses.Kinds[4]);
            state.Bonuses = bonuses;
            message = StateMessage(state);
        }
        return [($"0x0294 Sentinel Controller (power {state.Power}, level {Level(t, state.Power)})", message)];
    }

    /// <summary>The flags of the HUD's deploy buttons follow the slots the tree powers, and the player's stats
    /// follow the tree's player bonuses.</summary>
    static async Task Entered(Player player)
    {
        var world = WorldOf(player);
        var on = new List<string>();
        var off = new List<string>();
        if (UnlockAllSlots)
        {
            on.AddRange(["SentinelUsedController", "SentinelTutorialComplete"]);
            on.AddRange(UnlockFlags);
        }
        else
        {
            bool controller = world.HasQuestFlag("SentinelUsedController");
            var slots = StateOf(player).Bonuses.Slots;
            for (int type = 0; type < 3; type++)
                (controller && slots[type] ? on : off).Add(UnlockFlags[type]);
        }
        if (on.Where(f => !world.HasQuestFlag(f)).ToArray() is { Length: > 0 } missing) await world.SetQuestFlagsAsync(missing);
        if (off.Where(f => world.HasQuestFlag(f)).ToArray() is { Length: > 0 } extra) await world.SetQuestFlagsAsync(extra, on: false);
        var state = StateOf(player);
        bool restat;
        lock (state) (restat, state.Restat) = (state.Restat, false);
        if (restat) await world.RefreshStats();
    }

    static bool Same(Dictionary<uint, int> a, Dictionary<uint, int> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out int v) && v == kv.Value);

    /// <summary>Whether a Sentinel type's slot is unlocked: by the setting, or a used Controller powering it.</summary>
    internal static bool SlotUnlocked(Player player, int type) =>
        UnlockAllSlots || (WorldOf(player).HasQuestFlag("SentinelUsedController") && StateOf(player).Bonuses.Slots[type]);

    /// <summary>The tree's bonus to a stat for a Sentinel type (the every-Sentinel and that type's nodes).</summary>
    internal static int Drone(Player player, int type, uint stat)
    {
        var kinds = StateOf(player).Bonuses.Kinds;
        return kinds[0].GetValueOrDefault(stat) + (type is >= 0 and < 3 ? kinds[type + 1].GetValueOrDefault(stat) : 0);
    }

    /// <summary>The tree's bonus to one of the player's own stats.</summary>
    internal static int Own(Player player, uint stat) => StateOf(player).Bonuses.Kinds[4].GetValueOrDefault(stat);

    static void PlayerStats(StatSheet sheet)
    {
        var stats = new Dictionary<uint, int>(StateOf(sheet.Player).Bonuses.Kinds[4]);
        if (UnlockAllSlots)
            foreach (uint unlock in Unlocks) stats[unlock] = Math.Max(1, stats.GetValueOrDefault(unlock));
        foreach (var (stat, value) in stats)
            if (value != 0) sheet.Add(stat, value);
    }

    /// <summary>C→S 0x0294: the filaments the player set. Kept for the next area when the server's own Sentinel Power
    /// powers a slot with them; otherwise the client gets the kept state back.</summary>
    static async Task<bool> Edit(Player player, byte[] message)
    {
        if (Layout() is not { } t) return false;
        var state = StateOf(player);
        bool ok = false;
        byte[] reply;
        if (message.Length == 2 + LinkBytes + 4)
        {
            var links = message.AsSpan(2, LinkBytes).ToArray();
            lock (state)
                if (Valid(t, links, state.Power))
                {
                    ok = !links.AsSpan().SequenceEqual(state.Links);
                    state.Links = links;
                    state.Dirty |= ok;
                }
        }
        lock (state) reply = StateMessage(state);
        if (!ok)
        {
            await Send(player, reply, "Sentinel Controller kept");
            return true;
        }
        Save(player);
        host?.Log($"Sentinel: {CharacterName(player)} set the Controller's filaments to {Convert.ToHexString(reply, 2, LinkBytes)} (from the next area)");
        var world = WorldOf(player);
        if (!world.HasQuestFlag("SentinelTutorialComplete")) await world.SetQuestFlagsAsync(["SentinelTutorialComplete"]);
        return true;
    }

    /// <summary>Sentinel Power from an empowered enemy's experience: the tag mod's monster_sentinel_experience_+% (100
    /// for Apex-empowered rare and unique enemies, 500 for a Cosmic Apex's map boss), and the tree's and the Sentinel's
    /// tagged-Sentinel-experience bonuses add to it.</summary>
    internal static async Task Gain(Player player, int type, MonsterInfo monster, uint experience,
        IReadOnlyDictionary<uint, int>? tag = null)
    {
        if (experience == 0 || Layout() is not { } t) return;
        var lifetime = host?.Lifetime;
        if (lifetime is not { IsActive: true }) return;
        long generation = lifetime.Generation;
        var gate = GainGates.GetValue(player, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            if (host?.Lifetime is not { IsActive: true } live || live.Generation != generation || player.Closed) return;
            int monsterPct = tag?.GetValueOrDefault(Stat.MonsterSentinelExperiencePlusPct) ?? 0;
            double more = 1 + monsterPct / 100.0;
            more *= 1 + (Drone(player, type, Stat.SentinelTaggedSentinelExperiencePlusPct)
                + (tag?.GetValueOrDefault(Stat.SentinelTaggedSentinelExperiencePlusPct) ?? 0)) / 100.0;
            var state = StateOf(player);
            uint power;
            bool levelled;
            lock (state)
            {
                int before = Level(t, state.Power);
                state.Power = (uint)Math.Min((double)t.Levels[^1], state.Power + Math.Round(experience * Math.Max(0, more)));
                state.Dirty = true;
                power = state.Power;
                levelled = Level(t, power) > before;
            }
            if (host?.Lifetime is not { IsActive: true } sending || sending.Generation != generation) return;
            await Send(player, PowerMessage(power), $"Sentinel Power {power} (level {Level(t, power)})");
            if (!levelled) return;
            if (host?.Lifetime is not { IsActive: true } saving || saving.Generation != generation) return;
            Save(player);
            await SentinelDeploy.Hud(player, [LevelUpEffect]);
        }
        finally { gate.Release(); }
    }

    /// <summary>Using the Controller: it is consumed and the Sentinel slots of the HUD and tree become the player's.</summary>
    static async Task<bool> Use(Player player, byte row, InventoryItem item, ItemCatalog.BaseType type)
    {
        if (!string.Equals(type.Id, ControllerItem, StringComparison.Ordinal)) return false;
        var items = ItemsOf(player);
        if (items.ConsumeOne(row, item.Id) is not { } taken) return false;
        uint inventory = PlayerInventories.InventoryId(row);
        await Send(player, InstanceItems.InventoryChange(inventory, items.NextRevision(row), [item.Id],
            taken.Left is { } left ? [left] : []), "Sentinel Controller used");
        await Send(player, InstanceItems.ItemUsed(item.Item.TypeHash, inventory, item.Id), "0x0263 Sentinel Controller used");
        var world = WorldOf(player);
        await world.SetQuestFlagsAsync(["SentinelUsedController"]);
        if (world.HasQuestFlag("SentinelHaveController")) await world.SetQuestFlagsAsync(["SentinelHaveController"], on: false);
        var state = StateOf(player);
        lock (state) state.Restat = true;
        await Entered(player);
        return true;
    }
}
