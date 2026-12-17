using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.Mirage;

/// <summary>
/// The Wish for Reflection (FaridunWishes 37): the Reflecting Mist appears at the broken Astral Chain (poewiki Mirage)
/// and reflects one rare ring or amulet into a mirrored pair, of which one is kept, as at the Atlas Anomaly. Its window is
/// the Lake of Kalandra's crafting window: it needs LakeRules (Rulesets 158) in the area, so a Mirage with the wish loads
/// it beside FaridunRules. "Reflect" comes as that ruleset's action (subtype 0, u32 LE inventory); one Mist per Mirage.
/// </summary>
static class MirageReflection
{
    public const uint Stat = 22638;   // faridun_spawn_reflecting_mist_on_breaking_chain
    public const byte LakeRules = 158;
    const string MistPath = "Metadata/Terrain/Leagues/Lake/Objects/CraftingObjectRandomAtlasContent";
    const byte LakeUi = 0x43;
    const uint LakeInventory = 0x7b43;
    const string WindowKey = "Mirage/reflection";   // player.ModuleWindow
    public const string KeySpent = "mirage.mist";
    const string KeyPair = "mirage.mist.pair";

    // The inventory is added once per window opening and removed when it closes (as the Atlas's).
    static string KeyShown(Player player) => "mirage.mist.inventory/" + player.Id;

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    static readonly ConditionalWeakTable<InstanceState, SharedObject> Mists = new();

    /// <summary>Removes the Mists and closes the Mist windows; the next load makes them again from ContentState.</summary>
    public static void Clear()
    {
        lock (Mists)
        {
            foreach (var (instance, mist) in Mists)
                if (!mist.Removed) MirageObjects.Remove(instance, mist);
            Mists.Clear();
        }
        foreach (var instance in global::Program.Instances.Snapshot())
            foreach (var player in instance.InGamePlayers())
            {
                if (player.ModuleWindow == WindowKey)
                {
                    player.ModuleWindow = null;
                    player.ModuleWindowAnchor = null;
                }
                bool shown = instance.ClearState(KeyShown(player));
                if (shown && !player.Closed)
                    _ = MirageSource.Settle(Send(player, InstanceInventories.RemoveInventory(LakeInventory),
                        "0x00c1 Mirage: close the Reflecting Mist on unload"));
            }
    }

    static bool Wished(InstanceState instance) => (instance.KeptAreaStats?.GetValueOrDefault(Stat) ?? 0) > 0;

    /// <summary>A completed Mirage made again gives no second reflection.</summary>
    public static void Spent(InstanceState instance)
    {
        lock (instance.ContentState) instance.ContentState[KeySpent] = "1";
    }

    // Kept in ContentState (saved with the instance), as the chain's own keys.
    static bool IsSpent(InstanceState instance)
    {
        lock (instance.ContentState) return instance.ContentState.GetValueOrDefault(KeySpent) == "1";
    }

    static bool Spend(InstanceState instance)
    {
        lock (instance.ContentState)
        {
            if (instance.ContentState.GetValueOrDefault(KeySpent) == "1") return false;
            instance.ContentState[KeySpent] = "1";
            return true;
        }
    }

    /// <summary>LakeRules in a Mirage whose Mist is still to use (the client's crafting window lives in it).</summary>
    public static (byte Row, byte? PreloadGroup)? Ruleset(Player player) =>
        player.Instance is { } instance && Wished(instance) && !IsSpent(instance) && MirageSource.IsMirage(player)
            ? (LakeRules, null) : null;

    /// <summary>The Mist beside the broken chain, once per Mirage until it is used.</summary>
    public static async Task Show(Player player, InstanceState instance, (int X, int Y) at)
    {
        if (!Wished(instance) || IsSpent(instance)) return;
        SharedObject mist;
        lock (Mists)
        {
            if (Mists.TryGetValue(instance, out var made) && !made.Removed)
            {
                // A later arrival: the Mist blocks for it too.
                MirageObjects.Block(player, made);
                return;
            }
            var cell = MirageObjects.Walkable(player, (at.X, at.Y + 16));
            if (MirageObjects.Describe(MistPath, cell.X, cell.Y, clickable: true) is not { } described)
            {
                MirageMod.Log("Mirage: the Reflecting Mist is not in the client data");
                return;
            }
            Mists.AddOrUpdate(instance, mist = described);
        }
        long generation = MirageMod.Generation;
        if (!await MirageObjects.Create(player, mist, $"0x02bb Mirage: the Reflecting Mist at ({mist.X}, {mist.Y})"))
        {
            lock (Mists)
                if (Mists.TryGetValue(instance, out var same) && ReferenceEquals(same, mist)) Mists.Remove(instance);
            return;
        }
        if (!MirageMod.IsCurrent(generation)) return;
        MirageMod.Log($"{CharacterName(player)}: the Wish for Reflection brings the Reflecting Mist at ({mist.X}, {mist.Y})");
    }

    static bool CanUse(Player player) => !player.Closed && !player.LeavingArea && player.PendingTransfer is null
        && player.PlayerLife > 0 && GameEvents.AllowsLoot(player) && MirageSource.IsMirage(player);

    /// <summary>No other item window (a shop, a bench, a stash or another module's) is open: the Mist's would share the
    /// screen. (An NPC's dialogue is not checked: its fields can outlive the dialogue.)</summary>
    static bool Free(Player player) => player.Shop is null && !player.BenchOpen && !player.StashOpen && !player.GuildStashOpen
        && !player.TradeStashOpen && (player.ModuleWindow is null || player.ModuleWindow == WindowKey);

    static bool MistOf(InstanceState instance, out SharedObject mist)
    {
        lock (Mists) return Mists.TryGetValue(instance, out mist!) && !mist.Removed;
    }

    static int Reach(SharedObject mist) => Math.Max(2, mist.Size);

    /// <summary>Walks up to the Mist and opens its window.</summary>
    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance || !MistOf(instance, out var mist) || mist.Id != use.TargetId) return false;
        if (IsSpent(instance) || !CanUse(player)) return true;
        long generation = MirageMod.Generation;
        if (!await MirageCaches.WalkUp(player, use, requestedAt, mist) || !MirageMod.IsCurrent(generation)
            || !ReferenceEquals(player.Instance, instance) || !CanUse(player) || IsSpent(instance) || mist.Removed) return true;
        if (!Free(player))
        {
            await PlayerOf(player).Tell("Close your other windows first.");
            return true;
        }
        // The pair first: unreadable saved state must not leave a window half opened.
        var choices = Pair(player, instance);
        var here = player.Walk.Position(AreaTime(player));
        player.ModuleWindow = WindowKey;
        player.ModuleWindowAnchor = (WindowKey, here.X, here.Y);
        // 0x140586130 binds columns 0 and 1 of the manager-0 inventory: empty and writable enables Reflect, remove-only
        // enables taking one of the pair (as the Atlas's Reflecting Mist).
        if (instance.SetState(KeyShown(player)))
            await Send(player, InstanceInventories.AddInventory(LakeInventory, new(26, 0x33, 2, 1), items: choices,
                flags: choices.Length == 0 ? (byte)0 : InstanceInventories.FlagNotWritable), "0x00c0 Mirage: the Reflecting Mist's inventory");
        await Send(player, InstanceWaypoints.OpenUi(LakeUi, LakeInventory), "0x007b Mirage: the Reflecting Mist");
        return true;
    }

    static InventoryItem[] Pair(Player player, InstanceState instance) =>
        instance.ContentState.TryGetValue(KeyPair, out var saved)
            ? [.. (JsonSerializer.Deserialize<CharacterSaves.SavedPlacement[]>(saved, Json) ?? [])
                .Select(i => new InventoryItem(i.Id, i.X, i.Y, CharacterSaves.FromSaved(i.Item, ItemsFor(player))))]
            : [];

    static bool Open(Player player, out InstanceState instance, out SharedObject mist)
    {
        instance = player.Instance!;
        mist = null!;
        return instance is not null && player.ModuleWindow == WindowKey && instance.HasState(KeyShown(player))
            && !IsSpent(instance) && MistOf(instance, out mist) && CanUse(player)
            && GameServer.Core.World.PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (mist.X, mist.Y), Reach(mist));
    }

    /// <summary>"Reflect" (ClientLakeCrafting.PerformCraft: subtype 0, u32 LE inventory): a rare ring or amulet of the
    /// Mirage's level and its mirrored pair, kept in the instance until one is taken.</summary>
    public static async Task<bool> Reflect(Player player, ReadOnlyMemory<byte> payload)
    {
        if (payload.Length != 5 || payload.Span[0] != 0 || BinaryPrimitives.ReadUInt32LittleEndian(payload.Span[1..]) != LakeInventory
            || !MirageSource.IsMirage(player)) return false;
        if (!Open(player, out var instance, out _) || instance.ContentState.ContainsKey(KeyPair)
            || ItemsOf(player).Items(PlayerInventories.Cursor).Count != 0) return true;
        var rng = AreaRng(player);
        byte level = MirageSource.Level(player);
        var catalog = ItemsFor(player);
        var rolls = RollsFor(player);
        var pool = catalog.All.Where(t => t.Class is "Ring" or "Amulet" && t.DropLevel <= level
            && t.CanBeMirrored && !t.Unmodifiable && !t.Components.Contains("Sockets") && ItemDrops.Droppable(t)).ToArray();
        if (pool.Length == 0) return true;
        var type = ItemDrops.PickLevelWeighted(pool, level, rng);
        var rare = rolls.Roll(ItemCatalog.Create(type) with { ItemLevel = level }, ItemRarity.Rare, rng) with { Identified = true };
        if (rolls.ReflectRefusal(rare) != null) return true;
        var (first, second) = rolls.Reflect(rare, rng);
        // Fixed ids, apart from every character's own counter: every member with the window open sees the same pair, and
        // the one taken gets a new id in the taker's inventory.
        CharacterSaves.SavedPlacement[] pair =
        [
            new(PairId, 0, 0, CharacterSaves.ToSaved(first, catalog.Mods)),
            new(PairId + 1, 1, 0, CharacterSaves.ToSaved(second, catalog.Mods)),
        ];
        if (!instance.ContentState.TryAdd(KeyPair, JsonSerializer.Serialize(pair, Json))) return true;
        MirageMod.Log($"{CharacterName(player)}: the Reflecting Mist reflects a {type.Name} (level {level})");
        foreach (var viewer in Viewers(player, instance))
        {
            await Send(viewer, InstanceItems.InventoryChange(LakeInventory, 1, [], Pair(viewer, instance)), "0x00bf Mirage: the mirrored pair");
            await Send(viewer, InstanceInventories.InventoryPermissions(LakeInventory, notWritable: true), "0x00c2 Mirage: select a reflection");
        }
        return true;
    }

    /// <summary>The ids of the mirrored pair's two items.</summary>
    const uint PairId = 0x7b43_0000;

    /// <summary>The player and the members with the Mist's window open.</summary>
    static List<Player> Viewers(Player player, InstanceState instance) =>
        [.. MirageObjects.Members(player).Where(m => ReferenceEquals(m, player) || instance.HasState(KeyShown(m))).Distinct()];

    public static Task<bool> Pick(Player player, InstanceItems.PickUpItem pick) =>
        pick.InventoryId == LakeInventory && MirageSource.IsMirage(player) ? Choose(player, pick.ItemId, quick: false) : Task.FromResult(false);

    // Ctrl-click (0x14216ed10 → 0x141f9a550): the item id, flags, inventory and direction.
    public static Task<bool> QuickPick(Player player, byte[] bytes) =>
        bytes.Length == 12 && bytes[11] == 0 && BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(7)) == LakeInventory
            && MirageSource.IsMirage(player)
        ? Choose(player, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2)), quick: true)
        : Task.FromResult(false);

    static async Task<bool> Choose(Player player, uint itemId, bool quick)
    {
        if (!Open(player, out var instance, out var mist)) return true;
        long generation = MirageMod.Generation;
        if (!MirageMod.IsCurrent(generation)) return true;
        var pair = Pair(player, instance);
        if (pair.FirstOrDefault(i => i.Id == itemId) is not { } pick) return true;
        var items = ItemsOf(player);
        if (items.Items(PlayerInventories.Cursor).Count != 0) return true;
        byte row = quick ? PlayerInventories.MainInventory : PlayerInventories.Cursor;
        var cell = items.FreeCell(row, 1, 1, ShapeOf);
        if (cell == null && quick && ExpandedInventoryGranted(player))
        {
            row = PlayerInventories.ExpandedInventory;
            cell = items.FreeCell(row, 1, 1, ShapeOf);
        }
        if (cell is not { } at)
        {
            await PlayerOf(player).Tell("Not enough room in your inventory for this item.");
            return true;
        }
        // A failed inventory save must leave the pair to choose from again.
        var received = Saves.Atomically<InventoryItem?>(() =>
        {
            if (!Spend(instance)) return null;
            Saves.Db.OnRollback(() => instance.ContentState.TryRemove(KeySpent, out _));
            return items.Add(row, at.X, at.Y, pick.Item);
        });
        if (received is null) return true;
        instance.ContentState.TryRemove(KeyPair, out _);
        // Spent: the Mist fades for everyone before anything else can fail.
        MirageObjects.Remove(instance, mist);
        MirageMod.Log($"{CharacterName(player)}: the Reflecting Mist gives one of the pair; the Mist fades");
        // The native window holds its inventory after 0xc1: empty both cells first, in every open window (one member's
        // lost connection must not leave the others' open).
        foreach (var viewer in Viewers(player, instance))
        {
            if (!MirageMod.IsCurrent(generation)) return true;
            try
            {
                if (instance.HasState(KeyShown(viewer)))
                    await Send(viewer, InstanceItems.InventoryChange(LakeInventory, 2, [.. pair.Select(i => i.Id)], []),
                        "0x00bf Mirage: clear both reflections");
                await CloseWindow(viewer);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
            {
                MirageMod.Log($"Mirage: closing the Reflecting Mist for {CharacterName(viewer)}: {e.Message}");
            }
        }
        if (!MirageMod.IsCurrent(generation)) return true;
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [], [received]),
            "0x00bf Mirage: keep one reflection");
        await GameEvents.RunInventoryChanged(player, row);
        return true;
    }

    public static Task<bool> ClosePacket(Player player, byte[] bytes) =>
        bytes.Length >= 4 && InstanceBench.ReadClose(bytes).UiKind == LakeUi && MirageSource.IsMirage(player)
            ? CloseWindow(player) : Task.FromResult(false);

    public static async Task<bool> CloseWindow(Player player, bool leaving = false)
    {
        if (player.Instance is not { } instance) return false;
        bool mine = player.ModuleWindow == WindowKey;
        if (mine)
        {
            player.ModuleWindow = null;
            player.ModuleWindowAnchor = null;
        }
        bool shown = instance.ClearState(KeyShown(player));
        if (shown && !leaving)
            await Send(player, InstanceInventories.RemoveInventory(LakeInventory), "0x00c1 Mirage: close the Reflecting Mist");
        return mine || shown;
    }
}
