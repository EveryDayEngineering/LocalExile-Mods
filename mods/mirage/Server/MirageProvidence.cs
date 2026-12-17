using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.Mirage;

/// <summary>
/// The Wish for Providence (FaridunWishes 36): the Nameless Seer appears at the broken Astral Chain and gives one free
/// unique from a selection, as at an Atlas Anomaly (poewiki Mirage). The NPC is the maps' Seer (UniqueDealerMaps), whose
/// client script already knows a Mirage (map_is_djinn_recreated_area: no warp-in effect). His "Choose Gift" needs
/// IsMapOwner, as in the map. The selection shows in the vendor window (a tab with empty prices, bought with C→S 0x88
/// and 0x8a), rolled from the instance (the same on every visit); one taken ends the gift for the Mirage.
/// </summary>
static class MirageProvidence
{
    public const uint Stat = 22637;   // faridun_spawn_nameless_seer_on_breaking_chain
    const string SeerPath = "Metadata/NPC/League/Azmeri/UniqueDealerMaps";
    const string SeerFallback = "Metadata/NPC/League/Azmeri/UniqueDealerSpecialNode";
    static readonly int[] GiftOptions = [3526, 3529];   // NPCTalk "Choose Gift" of the two Seers
    const int OfferSize = 3;   // as the Atlas Anomaly's (local policy there too)
    const uint TabId = NpcShops.FirstTabId + 0x38;
    public const string KeyTaken = "mirage.seer";
    const string KeySeed = "mirage.seer.seed";

    sealed class Window(InstanceState instance, uint npc, Dictionary<uint, InventoryItem> offers, Dictionary<uint, string> names)
    {
        public InstanceState Instance { get; } = instance;
        public uint Npc { get; } = npc;
        public Dictionary<uint, InventoryItem> Offers { get; } = offers;
        public Dictionary<uint, string> Names { get; } = names;
        public uint Revision;
    }

    static readonly ConditionalWeakTable<Player, Window> Windows = new();
    static readonly ConditionalWeakTable<InstanceState, SemaphoreSlim> Gates = new();

    public static void Clear()
    {
        var open = Windows.ToList();
        Windows.Clear();
        foreach (var (player, window) in open)
            if (!player.Closed) _ = MirageSource.Settle(CloseWindowOnUnload(player, window));
    }

    static async Task CloseWindowOnUnload(Player player, Window window)
    {
        try
        {
            if (player.TalkingTo != window.Npc) return;
            await Send(player, InstanceItems.InventoryChange(TabId, ++window.Revision, [.. window.Offers.Keys], [], NpcShops.Manager),
                "0x00bf Mirage: the Nameless Seer's tab closed on unload");
            player.TalkingTo = 0;
            player.InNpcTalk = false;
            await Send(player, InstanceNpcs.Talk(0), "0x0084 close the Nameless Seer's dialogue on unload");
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    static bool OwnsMap(Player player) => MapOwnerOf(player) is not { Length: > 0 } owner
        || string.Equals(owner, CharacterName(player), StringComparison.OrdinalIgnoreCase);

    static bool Wished(InstanceState instance) => (instance.KeptAreaStats?.GetValueOrDefault(Stat) ?? 0) > 0;

    static bool Taken(InstanceState instance)
    {
        lock (instance.ContentState) return instance.ContentState.GetValueOrDefault(KeyTaken) == "1";
    }

    /// <summary>A completed Mirage made again gives no second gift.</summary>
    public static void Spent(InstanceState instance)
    {
        lock (instance.ContentState) instance.ContentState[KeyTaken] = "1";
    }

    static NpcCatalog.Npc? Seer() =>
        Npcs.Find(SeerPath) is { Supported: true } maps ? maps : Npcs.Find(SeerFallback) is { Supported: true } node ? node : null;

    /// <summary>Shows the Seer to every member in the Mirage (each player's own NPC), beside the broken chain, until the
    /// gift is taken.</summary>
    public static async Task Show(Player player, InstanceState instance, (int X, int Y) at)
    {
        if (!Wished(instance) || Taken(instance)) return;
        if (Seer() is not { } seer)
        {
            MirageMod.Log("Mirage: the Nameless Seer is not supported");
            return;
        }
        foreach (var member in MirageObjects.Members(player).ToList())
        {
            if (Taken(instance)) break;
            if (member.Closed || member.LeavingArea || !ReferenceEquals(member.Instance, instance)) continue;
            lock (member.Npcs)
                if (member.Npcs.Values.Any(n => n.Npc.Id == seer.Id)) continue;
            // One spawn at a time per player: the chain's break and an arrival can both show him.
            if (!Coming.TryAdd(member, Coming)) continue;
            try
            {
                try { await ShowTo(member, instance, seer, at); }
                catch (Exception e) when (e is InvalidOperationException or ArgumentException or IOException or ObjectDisposedException)
                {
                    MirageMod.Log($"Mirage: the Nameless Seer could not come to {CharacterName(member)}: {e.Message}");
                }
            }
            finally
            {
                Coming.Remove(member);
            }
        }
    }

    static readonly ConditionalWeakTable<Player, object> Coming = new();

    static async Task ShowTo(Player member, InstanceState instance, NpcCatalog.Npc seer, (int X, int Y) at)
    {
        // UniqueDealerMaps.ot: spawned 1 makes him targetable and rendered (create_state_spawned_1); seen 0 shows
        // his minimap icon. The Anomaly's Seer has seen alone.
        var shown = seer.StateMachine is { } machine
            ? seer with { StateMachine = machine.IndexOf("spawned") >= 0 ? machine.Set("seen", 0).Set("spawned", 1) : machine.Set("seen", 0) }
            : seer;
        var cell = MirageObjects.Walkable(member, (at.X, at.Y - 16));
        uint id = await SpawnNpc(member, shown, cell.X, cell.Y, 0f);
        if (id == 0) return;
        MirageMod.Log($"{CharacterName(member)}: the Wish for Providence brings the Nameless Seer at ({cell.X}, {cell.Y})");
        // The gift taken while he came: he leaves at once.
        if (Taken(instance)) await Depart(member);
    }

    /// <summary>NPCTalk "Choose Gift" on the Mirage's Seer opens the selection; otherwise the dialogue closes.</summary>
    public static async Task<bool> Option(NpcOption option)
    {
        var player = option.Player;
        if (Array.IndexOf(GiftOptions, option.Row) < 0 || player.Instance is not { } instance || !MirageSource.IsMirage(player)) return false;
        string? talking;
        lock (player.Npcs) talking = player.Npcs.GetValueOrDefault(player.TalkingTo)?.Npc.Id;
        if (talking is not (SeerPath or SeerFallback)) return false;
        if (!OwnsMap(player)) return false;
        if (!Wished(instance) || Taken(instance) || !GameEvents.AllowsLoot(player))
        {
            await CloseDialogue(player, "0x0084 close the Nameless Seer's dialogue");
            return true;
        }
        var offered = Roll(player, instance);
        if (offered.Count == 0)
        {
            await PlayerOf(player).Tell("There is nothing on offer.");
            await CloseDialogue(player, "0x0084 close the Nameless Seer's dialogue");
            return true;
        }
        var items = ItemsOf(player);
        var ided = offered.Select(o => (Id: items.NewItemId(), o.Item, o.Name)).ToList();
        var arranged = QuestRewardCatalog.Arrange(ided.Select(o => (o.Id, o.Item)), ItemsFor(player));
        uint npc = player.TalkingTo;
        // An open Reflecting Mist window closes first (it would stay on screen with its state gone).
        await MirageReflection.CloseWindow(player);
        Windows.AddOrUpdate(player, new Window(instance, npc, arranged.ToDictionary(i => i.Id), ided.ToDictionary(o => o.Id, o => o.Name)));
        player.Shop = null;
        player.BenchOpen = false;
        player.ModuleWindow = null;
        const string title = "The Nameless Seer's Gift";
        var display = arranged.Select(i => i with { Item = i.Item with { ExplicitEmptyPrice = true } }).ToArray();
        await Send(player, InstanceInventories.AddInventory(TabId, NpcShops.Tab, NpcShops.Manager, display),
            $"0x00c0 Mirage: the Nameless Seer's tab {TabId} ({arranged.Count} item(s))");
        player.InNpcTalk = false;
        await Send(player, InstanceNpcs.Dialogue(npc, 0, false, [TabId], [new InstanceNpcs.Choice(0, title)]), $"0x008c open {title}");
        return true;
    }

    /// <summary>The selection: different drop-enabled uniques at the Mirage's level, from the instance's own seed.</summary>
    static List<(Item Item, string Name)> Roll(Player player, InstanceState instance)
    {
        int seed;
        lock (instance.ContentState)
        {
            if (!int.TryParse(instance.ContentState.GetValueOrDefault(KeySeed), System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out seed))
                instance.ContentState[KeySeed] = (seed = Random.Shared.Next()).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        var rng = new Random(seed);
        byte level = MirageSource.Level(player);
        var catalog = ItemsFor(player);
        var uniques = UniquesFor(player);
        var drops = DropsFor(player);
        var league = LeagueFor(player);
        var context = DropContext.Container(areaId: player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);
        var pool = uniques.All.Where(d => drops.IsDropEligibleUnique(d, level, context)
            && catalog.Find(d.BaseTypeId) is { Supported: true } type && ItemDrops.Droppable(type)).ToList();
        var result = new List<(Item, string)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int attempt = 0; attempt < 300 && result.Count < OfferSize && pool.Count > 0; attempt++)
        {
            if (drops.PickUnique(pool, rng, level, context) is not { } def) continue;
            if (names.Contains(def.Name) || uniques.Create(def with { ItemLevel = level }, rng) is not { } item) continue;
            names.Add(def.Name);
            result.Add((item with { Identified = true }, def.Name));
        }
        return result;
    }

    static bool Open(Player player, out Window window) =>
        Windows.TryGetValue(player, out window!) && ReferenceEquals(window.Instance, player.Instance)
        // Another NPC clicked since (its quest reward or shop owns the buy): not this window's.
        && OwnsMap(player) && player.TalkingTo == window.Npc && player.NpcRewardOffer is null
        && !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && player.Shop is null && player.ModuleWindow is null
        && !player.BenchOpen && !player.StashOpen && !player.GuildStashOpen && !player.TradeStashOpen;

    public static async Task<bool> Buy(Player player, byte[] bytes)
    {
        if (!Open(player, out _)) return false;
        if (InstanceNpcs.BuyLength(bytes) is null) return true;
        var buy = InstanceNpcs.ReadBuy(bytes);
        if (PlayerInventories.Row(buy.InventoryId) is byte row)
            await Take(player, buy.ItemId, row, buy.X, buy.Y);
        return true;
    }

    public static async Task<bool> CtrlBuy(Player player, byte[] bytes)
    {
        if (!Open(player, out _)) return false;
        if (InstanceNpcs.CtrlBuyLength(bytes) is null) return true;
        await Take(player, InstanceNpcs.ReadCtrlBuy(bytes).ItemId);
        return true;
    }

    public static Task Close(Player player)
    {
        Windows.Remove(player);
        return Task.CompletedTask;
    }

    // A buy names its destination; a Ctrl-click searches the bags for room.
    static async Task Take(Player player, uint offerId, byte? destination = null, byte x = 0, byte y = 0)
    {
        if (!Windows.TryGetValue(player, out var window) || player.Instance is not { } instance || !OwnsMap(player)) return;
        var gate = Gates.GetValue(instance, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            if (!Open(player, out var still) || !ReferenceEquals(still, window) || player.TalkingTo != window.Npc
                || !GameEvents.AllowsLoot(player) || !window.Offers.TryGetValue(offerId, out var offer)) return;
            var items = ItemsOf(player);
            var item = offer.Item with { Price = [] };
            byte row = destination ?? PlayerInventories.MainInventory;
            bool expanded = ExpandedInventoryGranted(player);
            if (destination is null)
            {
                if (ShapeOf(item) is not { } shape) return;
                var cell = items.FreeCell(row, shape.Width, shape.Height, ShapeOf);
                if (cell is null && expanded)
                {
                    row = PlayerInventories.ExpandedInventory;
                    cell = items.FreeCell(row, shape.Width, shape.Height, ShapeOf);
                }
                if (cell is not { } free)
                {
                    await PlayerOf(player).Tell("Not enough room in your inventory for this item.");
                    return;
                }
                (x, y) = free;
            }
            bool gone = false;
            PlayerInventories.Placement? Claim() => Saves.Atomically<PlayerInventories.Placement?>(() =>
            {
                if (Taken(instance)) { gone = true; return null; }
                PlayerInventories.Placement? placement;
                if (row == PlayerInventories.Cursor)
                {
                    if (items.Items(row).Count != 0) return null;
                    var placed = items.Add(row, 0, 0, item);
                    placement = new(row, placed, placed, null);
                }
                else
                {
                    placement = items.PlaceIncoming(row, x, y, item, ShapeOf, out _, expanded,
                        allowDisplace: row is not (PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory));
                    if (placement is null) return null;
                }
                lock (instance.ContentState) instance.ContentState[KeyTaken] = "1";
                // A failed inventory save must leave the gift to take again.
                Saves.Db.OnRollback(() => instance.ContentState.TryRemove(KeyTaken, out _));
                return placement;
            });
            if (!await ClaimNpcItemAt(player, item, row, x, y, Claim) && !gone) return;
            Windows.Remove(player);
            if (gone)
            {
                await CloseDialogue(player, "0x0084 close the Nameless Seer's dialogue: the gift is taken");
                return;
            }
            MirageMod.Log($"{CharacterName(player)}: the Nameless Seer gives {window.Names.GetValueOrDefault(offerId, "a unique")}");
            try
            {
                await Send(player, InstanceItems.InventoryChange(TabId, ++window.Revision, [.. window.Offers.Keys], [], NpcShops.Manager),
                    "0x00bf Mirage: the Nameless Seer's other items removed");
                await CloseDialogue(player, "0x0084 close the Nameless Seer's dialogue after the gift");
                await PlayerOf(player).Tell("The Nameless Seer grants you a gift.");
            }
            finally
            {
                // Everyone's Seer leaves, and the other members' open selections close.
                foreach (var member in MirageObjects.Members(player).ToList())
                {
                    try
                    {
                        if (!ReferenceEquals(member, player) && Windows.TryGetValue(member, out var theirs) && ReferenceEquals(theirs.Instance, instance))
                        {
                            Windows.Remove(member);
                            await Send(member, InstanceItems.InventoryChange(TabId, ++theirs.Revision, [.. theirs.Offers.Keys], [], NpcShops.Manager),
                                "0x00bf Mirage: the Nameless Seer's gift is taken");
                            if (member.TalkingTo == theirs.Npc) await CloseDialogue(member, "0x0084 close the Nameless Seer's dialogue: the gift is taken");
                        }
                        await Depart(member);
                    }
                    catch (Exception e) when (e is InvalidOperationException or IOException or ObjectDisposedException)
                    {
                        MirageMod.Log($"Mirage: the Nameless Seer could not leave {CharacterName(member)}'s view: {e.Message}");
                    }
                }
            }
        }
        finally { gate.Release(); }
    }

    static async Task CloseDialogue(Player player, string log)
    {
        Windows.Remove(player);
        if (player.TalkingTo == 0) return;
        player.TalkingTo = 0;
        player.InNpcTalk = false;
        await Send(player, InstanceNpcs.Talk(0), log);
    }

    /// <summary>Transitionable 2 (fades out, no longer targetable) and seen 1 (hides the minimap icon), as the Anomaly's
    /// Seer after his gift.</summary>
    static async Task Depart(Player player)
    {
        List<(uint Id, SpawnedNpc Npc)> seers;
        lock (player.Npcs)
            seers = [.. player.Npcs.Where(n => n.Value.Npc.Id is SeerPath or SeerFallback).Select(n => (n.Key, n.Value))];
        foreach (var (id, npc) in seers) await Depart(player, id, npc);
    }

    static async Task Depart(Player player, uint npcId, SpawnedNpc spawned)
    {
        if (spawned.Npc.Components is not { } components) return;
        var list = components.ToList();
        int transition = list.IndexOf("Transitionable"), machine = list.IndexOf("StateMachine");
        var previous = global::Program.ViewOf.Value;
        global::Program.ViewOf.Value = player;
        try
        {
            if (transition >= 0)
                await SendWorldRecord(player, npcId, InstanceEntities.TransitionableUpdate(npcId, (byte)transition, 2),
                    $"0x02bc the Nameless Seer 0x{npcId:x} Transitionable=2");
            if (machine >= 0 && spawned.Npc.StateMachine is { } sm && sm.IndexOf("seen") >= 0)
                await SendWorldRecord(player, npcId, InstanceEntities.StateMachineUpdate(npcId, (byte)machine, sm.Set("seen", 1)),
                    $"0x02bc the Nameless Seer 0x{npcId:x} seen=1");
        }
        finally { global::Program.ViewOf.Value = previous; }
    }
}
