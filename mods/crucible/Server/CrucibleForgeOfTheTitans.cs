using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Crucible;

/// <summary>
/// Forge of the Titans (<c>CrucibleLeagueArea</c>, <c>CrucibleLeagueAreaUber</c>):
/// - Sends S→C <c>0x1f</c> <c>CrucibleMapRules</c> (<c>0x8c</c>), which is only the area's music (<c>0x141682250</c>).
/// - Puts a <c>CrucibleEndgameMonsterPacks</c> pack at the <c>CrucibleEndgameMonstersSpawnerBase</c> spots.
/// - Places <c>CrucibleCombiningBench</c> (from <c>arena_01.tmd</c>), which opens the client's combining window
///   (<c>0x7b</c> <c>0x4a</c>) and is used up by one combine (C→S <c>0x299</c> → S→C <c>0x29a</c>).
/// </summary>
public static class CrucibleForgeOfTheTitans
{
    sealed class WorldObject
    {
        public uint Id;
        public string Type = "";
        public int X, Y;
        public float Rotation;
        public volatile byte TransitionState = 1;
        public byte? FurnaceMode;
        public int Reach => FurnaceMode is null ? 16 : 18;
        public string UsedKey => FurnaceMode is byte mode ? $"crucible.furnace.{mode}" : "crucible.bench";
        public Dictionary<string, int> States = [];
    }

    sealed class ForgeAreaState
    {
        public readonly Lock Gate = new();
        public volatile bool Stopped;
        public bool Built;
        public bool Uber;
        public int Level;
        public CrucibleTreeEngine.CombineModifiers CombineMods = CrucibleTreeEngine.CombineModifiers.From(MapMods.None);
        public uint CombiningBenchId;
        public List<WorldObject> Objects = [];
        // Both craft packets omit the station id. Only the last window opened by this player applies.
        public readonly ConditionalWeakTable<Player, WorldObject> ActiveStation = new();
        /// <summary>Crucible monsters killed whose loot is still to roll (<see cref="CrucibleDrops"/>), by object id.</summary>
        public readonly Dictionary<uint, SpawnedMonster> Kills = [];
    }

    static readonly ConditionalWeakTable<InstanceState, ForgeAreaState> Areas = new();

    // Our own number, GGG never published it: how many of the area's 45 spawner spots stay empty.
    const int EmptySpawnerPercent = 30;

    public static void Clear()
    {
        foreach (var (instance, area) in Areas)
        {
            uint[] ids;
            lock (area.Gate)
            {
                area.Stopped = true;
                area.ActiveStation.Clear();
                area.Kills.Clear();
                ids = [.. area.Objects.Select(obj => obj.Id)];
            }
            CrucibleModule.RemoveObjects(instance, ids);
        }
        Areas.Clear();
    }

    public static void OnPlayerLeaving(Player player)
    {
        if (player.Instance is { } instance && Areas.TryGetValue(instance, out var area))
            lock (area.Gate) area.ActiveStation.Remove(player);
    }

    /// <summary><see cref="GameEvents.Kill"/>: records a Crucible monster's body for its loot roll, which comes after.</summary>
    public static void OnKill(KillContext kill)
    {
        if (kill.Monster.ObjectId == 0 || kill.Player.Instance is not { } instance || !Areas.TryGetValue(instance, out var area)
            || !kill.VarietyId.StartsWith(CrucibleDrops.CrucibleMonsterPrefix, StringComparison.Ordinal)) return;
        lock (area.Gate)
            if (!area.Stopped) area.Kills[kill.Monster.ObjectId] = kill.Monster;
    }

    /// <summary>Takes the body <see cref="OnKill"/> recorded for this monster. Allocates nothing.</summary>
    internal static SpawnedMonster? TakeKill(Player player, uint objectId)
    {
        if (objectId == 0 || player.Instance is not { } instance || !Areas.TryGetValue(instance, out var area)) return null;
        lock (area.Gate) return area.Kills.Remove(objectId, out var body) ? body : null;
    }

    /// <summary>Populates Forge of the Titans once on <see cref="GameEvents.AreaGenerated"/>.</summary>
    public static async Task OnAreaGenerated(Player player)
    {
        if (!CrucibleTables.IsForgeArea(player.Layout.Id) || player.Instance is null || player.Layout.Level is not { } level)
            return;

        var area = Areas.GetOrCreateValue(player.Instance);
        WorldObject[] created = [];
        bool spawn;
        lock (area.Gate)
        {
            if (area.Stopped) return;
            if (!area.Built)
            {
                Build(player, area, level);
                area.Built = true;
                created = [.. area.Objects];
            }
            // The instance keeps its monsters and spent stations across a mod reload.
            spawn = player.Instance.ContentState.TryAdd("crucible.packs", "1");
        }

        foreach (var obj in created)
        {
            if (area.Stopped) return;
            await CreateObject(player, obj);
        }

        if (spawn)
            await SpawnEndgamePacks(player, area, level);
    }

    /// <summary>Sends <c>CrucibleMapRules</c> and applies object blockers per player on <see cref="GameEvents.PlayerEntered"/>.</summary>
    public static async Task OnPlayerEntered(Player player)
    {
        if (!CrucibleTables.IsForgeArea(player.Layout.Id) || player.Instance is null)
            return;

        // Idempotent fallback if loaded mid-instance after AreaGenerated.
        await OnAreaGenerated(player);

        await Send(player, InstanceProtocol.AddRuleset(CrucibleProtocol.CrucibleMapRulesetRow),
            "0x001f ruleset CrucibleMapRules");

        if (!Areas.TryGetValue(player.Instance, out var area)) return;
        lock (area.Gate)
        {
            if (area.Stopped) return;
            foreach (var obj in area.Objects)
                ApplyBlocker(player, obj);
        }
    }

    static void Build(Player player, ForgeAreaState area, ServerLevels.Level level)
    {
        area.Uber = CrucibleTables.IsUberForgeArea(player.Layout.Id);
        var mapRun = MapRunOf(player);
        var mapMods = mapRun?.Mods ?? MapMods.None;
        area.Level = mapRun?.Area.Level is > 0 ? mapRun.Area.Level : ServerLevels.AreaLevel(player.Layout.Id);
        area.CombineMods = CrucibleTreeEngine.CombineModifiers.From(mapMods);

        // CrucibleCombiningBench from arena_01.tmd (TileQuestObjects). The 3.29 client creates it, though no table of
        // its object register names it (seen live on 3.29.3d).
        int anchorX = player.Layout.SpawnX, anchorY = player.Layout.SpawnY;
        if (level.TileQuestObjects.FirstOrDefault(o =>
            o.Type.Equals(CrucibleTables.CombiningBenchType, StringComparison.OrdinalIgnoreCase)) is { } bp)
        {
            var bench = new WorldObject
            {
                Id = player.Instance.World.TakeObjectId(),
                Type = CrucibleTables.CombiningBenchType,
                X = bp.X,
                Y = bp.Y,
                Rotation = bp.Rotation,
                TransitionState = 1,
            };
            if (player.Instance.ContentState.ContainsKey(bench.UsedKey)) bench.TransitionState = 2;
            area.CombiningBenchId = bench.Id;
            area.Objects.Add(bench);
            anchorX = bench.X;
            anchorY = bench.Y;
        }

        // Antique Furnace (adds a Crucible tree to a Unique item) and/or Scouring Furnace (removes a tree from a
        // non-Unique item) when rolled on the Remnant (Mods 6266/6267/6268).
        var furnaceModes = new List<byte>();
        int addUnique = mapMods.Get(Stat.MapCrucibleContainsForgeThatCanApplyWeaponTreeToUnique);
        if (addUnique > 0) furnaceModes.Add((byte)(addUnique >= 2 ? 1 : 0));
        if (mapMods.Get(Stat.MapCrucibleContainsForgeThatCanRemoveWeaponTree) > 0) furnaceModes.Add(2);

        var uniqueForgeMarkers = level.RoomObjects
            .Where(o => o.Type.Equals(CrucibleTables.UniqueForgeType, StringComparison.OrdinalIgnoreCase))
            .ToList();
        (int Dx, int Dy)[] offsets = [(22, 0), (-22, 0), (0, 22), (0, -22), (18, 18), (-18, 18), (18, -18), (-18, -18)];
        var occupied = new List<(int X, int Y)> { (anchorX, anchorY) };
        bool Free((int X, int Y) at) => occupied.All(o =>
            (at.X - o.X) * (at.X - o.X) + (at.Y - o.Y) * (at.Y - o.Y) >= 14 * 14);
        foreach (byte mode in furnaceModes)
        {
            // Near deliberately offsets a point by at least six cells. Keep the authored position
            // for the fixture itself, and search for walkable cells only for the fallback.
            var marker = uniqueForgeMarkers.FirstOrDefault(m => Free((m.X, m.Y)));
            (int X, int Y) spot;
            float rotation;
            if (marker is not null)
            {
                spot = (marker.X, marker.Y);
                rotation = marker.Rotation;
            }
            else
            {
                var candidates = offsets.Select(d => (X: anchorX + d.Dx, Y: anchorY + d.Dy));
                var walk = player.Layout.Walkable;
                spot = candidates.Concat(candidates.Select(player.Layout.Near))
                    .FirstOrDefault(at => Free(at) && (walk is null || walk(at.X, at.Y)), candidates.First(Free));
                rotation = 0f;
            }
            occupied.Add(spot);

            var furnaceObj = new WorldObject
            {
                Id = player.Instance.World.TakeObjectId(),
                Type = CrucibleTables.UniqueForgeType,
                X = spot.X,
                Y = spot.Y,
                Rotation = rotation,
                FurnaceMode = mode,
                TransitionState = 1,
                States = new() { ["removetreeforge"] = mode == 2 ? 1 : 0 },
            };
            if (player.Instance.ContentState.ContainsKey(furnaceObj.UsedKey)) furnaceObj.TransitionState = 2;
            area.Objects.Add(furnaceObj);
        }

        // CrucibleEndgameMonstersSpawnerBase pool visuals along the walkway.
        foreach (var spawner in level.RoomObjects.Where(o =>
            o.Type.Equals(CrucibleTables.SpawnerBaseType, StringComparison.OrdinalIgnoreCase)))
        {
            area.Objects.Add(new WorldObject
            {
                Id = player.Instance.World.TakeObjectId(),
                Type = CrucibleTables.SpawnerBaseType,
                X = spawner.X,
                Y = spawner.Y,
                Rotation = spawner.Rotation,
                TransitionState = 1,
                States = new() { ["pool"] = 1 },
            });
        }

        Console.WriteLine($"[crucible] Forge of the Titans ({player.Layout.Id}, lvl {area.Level}, uber={area.Uber}): "
            + $"bench=0x{area.CombiningBenchId:x}, furnaces={furnaceModes.Count}"
            + $", spawners={area.Objects.Count(o => o.Type == CrucibleTables.SpawnerBaseType)}");
    }

    static async Task SpawnEndgamePacks(Player player, ForgeAreaState area, ServerLevels.Level level)
    {
        var spawners = level.RoomObjects
            .Where(o => o.Type.Equals(CrucibleTables.SpawnerBaseType, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (spawners.Count == 0) return;

        var rng = new Random(unchecked((int)(player.Seed ^ 0x43525543u)));
        var tables = CrucibleTables.Current;
        var scaling = CrucibleMonsters.ScalingMods(area.Level);
        byte monsterLevel = (byte)Math.Clamp(area.Level, 1, 100);
        // B3 (CrucibleDrops): the Remnant's "more Rare Monsters" and "more Unique Crucible Monsters" scale the packs.
        var mods = MapModsOf(player) ?? MapMods.None;
        int rarePercent = (int)Math.Round(CrucibleDrops.ForgeRarePercent * Math.Max(0, 1 + mods.Get(Stat.MapNumberOfRarePacksPlusPct) / 100.0));
        double uniqueFactor = 1 + mods.Get(Stat.MapCrucibleUniqueMonstersPlusPct) / 100.0;

        int totalSpawned = 0;

        foreach (var sp in spawners)
        {
            if (area.Stopped || player.Closed || player.LeavingArea) break;
            if (rng.Next(100) < EmptySpawnerPercent) continue;

            // Ours: a random theme per spawner.
            var theme = CrucibleMonsters.ThemeFor(rng.Next(Math.Max(1, CrucibleMonsters.Pools.Count)), rng);
            var pack = CrucibleMonsters.RollEndgamePack(tables, theme, rng, rarePercent, uniqueFactor);

            for (int k = 0; k < pack.Count; k++)
            {
                if (area.Stopped || player.Closed || player.LeavingArea) break;
                var (variety, rarity) = pack[k];
                var cell = player.Layout.Near((sp.X + (k % 3 - 1) * 4, sp.Y + (k / 3 - 1) * 4));
                uint id = await SpawnMonster(player, variety, monsterLevel, rarity,
                    cell.X, cell.Y, unrisen: false, alone: false, extraMods: scaling);
                if (id != 0) totalSpawned++;
            }
        }

        Console.WriteLine($"[crucible] Forge of the Titans: spawned {totalSpawned} Crucible monsters across {spawners.Count} spawners");
    }

    static (QuestObject Object, CrucibleTables.ObjectTypeInfo Info)? Describe(WorldObject obj)
    {
        if (!CrucibleTables.Current.Objects.TryGetValue(obj.Type, out var info)) return null;
        var states = info.States;
        if (states is not null)
        {
            foreach (var (k, v) in obj.States)
                states = states.Set(k, v);
        }
        var quest = new QuestObject(obj.X, obj.Y, info.Components, obj.Rotation, TransitionState: obj.TransitionState)
        {
            StateMachine = states,
        };
        return QuestObject.CanSerialize(info.Components, states is not null) ? (quest, info) : null;
    }

    static async Task CreateObject(Player player, WorldObject obj)
    {
        if (Describe(obj) is not var (quest, _)) return;
        byte[] blob = InstanceEntities.CreateObject(obj.Id, InstanceEntities.ObjectTypeHash(obj.Type), quest.Blob());
        await SendWorldCreate(player, obj.Id, () => blob, $"crucible {obj.Type.Split('/')[^1]} 0x{obj.Id:x} at ({obj.X},{obj.Y})",
            wake: true, awaitBirth: false);
    }

    static void ApplyBlocker(Player player, WorldObject obj)
    {
        if (!CrucibleTables.Current.Objects.TryGetValue(obj.Type, out var info) || !info.Blocking) return;
        if (info.HasStationaryCollision)
        {
            var (size, hull) = StationaryCollision.Resolve(obj.Type);
            if (size >= 0) player.SetBlocker(obj.Id, obj.X, obj.Y, size, hull);
        }
        else
        {
            player.SetBlocker(obj.Id, obj.X, obj.Y, Math.Max(0, info.Size - 1), null);
        }
    }

    static async Task TransitionUsed(Player player, WorldObject obj)
    {
        if (!CrucibleTables.Current.Objects.TryGetValue(obj.Type, out var info)) return;
        int trIndex = QuestObject.TransitionableIndex(info.Components);
        if (trIndex < 0) return;

        await SendWorldRecord(player, obj.Id,
            InstanceEntities.TransitionableUpdate(obj.Id, (byte)trIndex, 2),
            $"0x02bc crucible {obj.Type.Split('/')[^1]} transitioned (used)");
    }

    /// <summary>A click on the unused <c>CrucibleCombiningBench</c> or <c>CrucibleUniqueForge</c> opens its crafting window.</summary>
    public static async Task<bool> UseObject(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!CrucibleTables.IsForgeArea(player.Layout.Id) || player.Instance is null || !Areas.TryGetValue(player.Instance, out var area))
            return false;

        WorldObject? station;
        lock (area.Gate)
        {
            station = area.Objects.FirstOrDefault(o => o.Id == use.TargetId
                && (o.FurnaceMode is not null || o.Id == area.CombiningBenchId));
            if (station is null) return false;
            if (area.Stopped || station.TransitionState != 1) return true;
        }
        if (!await WorldOf(player).WalkUpTo(station.X, station.Y, station.Reach, requestedAt))
            return true;

        lock (area.Gate)
        {
            if (!CanUse(player, area, station)) return true;
            area.ActiveStation.AddOrUpdate(player, station);
        }
        if (station.FurnaceMode is byte mode)
            await Send(player, CrucibleProtocol.OpenFurnaceUi(mode),
                $"0x007b open CrucibleAddWeaponTreeToItemWindow (mode={mode})");
        else
            await Send(player, CrucibleProtocol.OpenCombiningUi(area.Uber),
                $"0x007b open CrucibleCombiningWindow (uber={area.Uber})");
        return true;
    }

    static bool CanUse(Player player, ForgeAreaState area, WorldObject station) =>
        !area.Stopped && station.TransitionState == 1 && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
        && PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (station.X, station.Y), station.Reach);

    static bool CraftRow(byte row) => row is PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory
        || CrucibleItemActions.IsEquipmentRow(row);

    static void MarkUsed(Player player, ForgeAreaState area, WorldObject station)
    {
        station.TransitionState = 2;
        area.ActiveStation.Remove(player);
        player.Instance.ContentState[station.UsedKey] = "1";
    }

    /// <summary>Handles C→S <c>0x0299</c>: combine the top item's tree into the bottom item's at the bench. The window
    /// enables Forge only for a pair it accepts, so a refused request gets a log line and no answer.</summary>
    public static async Task<bool> HandleCombine(Player player, byte[] bytes)
    {
        if (bytes.Length != CrucibleProtocol.CombineRequestLength || player.Instance is null
            || !Areas.TryGetValue(player.Instance, out var area)) return true;
        var req = CrucibleProtocol.ReadCombineRequest(bytes);
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        (byte Row, InventoryItem Item, ItemCatalog.BaseType Type)? Find(uint inventoryId, uint itemId) =>
            PlayerInventories.Row(inventoryId) is byte row && CraftRow(row)
            && items.Items(row).FirstOrDefault(i => i.Id == itemId) is { } item
            && catalog.ByHash(item.Item.TypeHash) is { } type ? (row, item, type) : null;
        if (Find(req.TopInventoryId, req.TopItemId) is not var (topRow, topItem, topType)
            || Find(req.BottomInventoryId, req.BottomItemId) is not var (botRow, botItem, botType))
        {
            Console.WriteLine($"[crucible] {CharacterName(player)} combine refused: no item at inventory {req.TopInventoryId} id {req.TopItemId}"
                + $" or inventory {req.BottomInventoryId} id {req.BottomItemId}");
            return true;
        }

        // ClientStrings 6790 "Inputs cannot be the same item." (0x1424bb850).
        int refusal = topItem.Id == botItem.Id ? 6790
            : CrucibleTreeEngine.CombineRefusal(topItem.Item, topType, botItem.Item, botType, catalog.Mods, area.Uber);
        if (refusal != 0)
        {
            Console.WriteLine($"[crucible] {CharacterName(player)} combine of {topType.Name} into {botType.Name} refused: ClientStrings {refusal}");
            return true;
        }

        InventoryItem? updatedBottom;
        IReadOnlyList<CrucibleProtocol.NodeMutation> mutations;
        bool hardMode = LeagueFor(player).HardMode;
        WorldObject? bench;
        lock (area.Gate)
        {
            if (!area.ActiveStation.TryGetValue(player, out bench) || bench.Id != area.CombiningBenchId
                || !CanUse(player, area, bench)) return true;
            (var combined, mutations) = CrucibleTreeEngine.CombineTrees(
                topItem.Item, botItem.Item, botType, catalog.Mods, area.CombineMods, Random.Shared, hardMode);
            // The throw takes the removal back out of the save and closes the connection (Saves).
            updatedBottom = Saves.Atomically(() =>
            {
                if (!items.Items(topRow).Contains(topItem) || !items.Items(botRow).Contains(botItem)
                    || items.IsOffered(botItem.Id) || items.Remove(topRow, topItem.Id) is null) return null;
                return items.Change(botRow, botItem.Id, _ => combined)
                    ?? throw new InvalidOperationException("Crucible combine: the surviving item is gone");
            });
            if (updatedBottom is null) return true;
            MarkUsed(player, area, bench);
        }
        await TransitionUsed(player, bench);

        uint topInventory = PlayerInventories.InventoryId(topRow), bottomInventory = PlayerInventories.InventoryId(botRow);
        if (topRow == botRow)
            await Send(player,
                InstanceItems.InventoryChange(bottomInventory, items.NextRevision(botRow), [topItem.Id, botItem.Id], [updatedBottom]),
                $"0x00bf inventory {bottomInventory}: Crucible combine destroyed {topItem.Id}, updated {updatedBottom.Id}");
        else
        {
            await Send(player,
                InstanceItems.InventoryChange(topInventory, items.NextRevision(topRow), [topItem.Id], []),
                $"0x00bf inventory {topInventory}: Crucible combine destroyed {topItem.Id}");
            await Send(player,
                InstanceItems.InventoryChange(bottomInventory, items.NextRevision(botRow), [botItem.Id], [updatedBottom]),
                $"0x00bf inventory {bottomInventory}: Crucible combine updated {updatedBottom.Id}");
        }

        await Send(player, CrucibleProtocol.CombineResult(bottomInventory, updatedBottom.Id, mutations),
            $"0x029a Crucible combine result inv={bottomInventory} item={updatedBottom.Id} "
            + $"flags=[{string.Join(" ", mutations.Select(m => $"({m.Column},{m.Row})={(byte)m.Flags}"))}]");

        if (CrucibleItemActions.IsEquipmentRow(topRow) || CrucibleItemActions.IsEquipmentRow(botRow))
        {
            player.MarkStatsDirty(StatInput.Items);
            await WorldOf(player).RefreshStats();
        }
        // An equipped top item leaves the hands.
        if (CrucibleItemActions.IsEquipmentRow(topRow))
            await SendModelIfHandsChanged(player);

        Console.WriteLine($"[crucible] {CharacterName(player)} combined {topType.Name} into {botType.Name} ({mutations.Count} changed skill(s))");
        return true;
    }

    /// <summary>
    /// Handles C→S <c>0x029b</c>: Antique Furnace (add a Crucible Passive Skill Tree to a Unique item; mode 0
    /// uncorrupted, mode 1 corrupted ok) or Scouring Furnace (mode 2: remove a tree from a non-Unique item).
    /// </summary>
    public static async Task<bool> HandleFurnaceCraft(Player player, byte[] bytes)
    {
        if (bytes.Length != CrucibleProtocol.FurnaceCraftRequestLength || player.Instance is null
            || !Areas.TryGetValue(player.Instance, out var area)) return true;
        var req = CrucibleProtocol.ReadFurnaceCraftRequest(bytes);
        if (PlayerInventories.Row(req.InventoryId) is not byte row || !CraftRow(row)) return true;

        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        InventoryItem? updatedItem;
        WorldObject? furnace;
        ItemCatalog.BaseType? targetType;
        byte mode;
        lock (area.Gate)
        {
            if (!area.ActiveStation.TryGetValue(player, out furnace) || furnace.FurnaceMode is not byte selected
                || !CanUse(player, area, furnace)) return true;
            mode = selected;
            var target = items.Items(row).FirstOrDefault(i => i.Id == req.ItemId);
            if (target is null || (targetType = catalog.ByHash(target.Item.TypeHash)) is null
                || !CanCraft(mode, target.Item, targetType, catalog.Mods)) return true;

            var tree = mode == 2 ? null : CrucibleTreeEngine.GenerateTree(
                target.Item, targetType, catalog.Mods, Random.Shared, LeagueFor(player).HardMode);
            // Generation prunes unfillable nodes. An empty layout must not spend the furnace.
            if (tree is { Layout: 0 }) return true;
            var crafted = CrucibleTreeStorage.WithTree(target.Item, tree, catalog.Mods);
            updatedItem = Saves.Atomically(() => items.Change(row, target.Id,
                current => ReferenceEquals(current, target.Item) ? crafted : current));
            if (!ReferenceEquals(updatedItem?.Item, crafted)) return true;
            MarkUsed(player, area, furnace);
        }
        await TransitionUsed(player, furnace);

        uint invId = PlayerInventories.InventoryId(row);
        await Send(player,
            InstanceItems.InventoryChange(invId, items.NextRevision(row), [req.ItemId], [updatedItem]),
            $"0x00bf inventory {invId}: Crucible furnace (mode={mode}) updated {updatedItem.Id}");
        await Send(player, CrucibleProtocol.FurnaceCraftResult(invId, updatedItem.Id),
            $"0x029c Crucible furnace result inv={invId} item={updatedItem.Id}");

        if (CrucibleItemActions.IsEquipmentRow(row))
        {
            player.MarkStatsDirty(StatInput.Items);
            await WorldOf(player).RefreshStats();
        }

        Console.WriteLine($"[crucible] {CharacterName(player)} used {(mode == 2 ? "Scouring Furnace" : "Antique Furnace")} (mode={mode}) on {targetType.Name}");
        return true;
    }

    internal static bool CanCraft(byte mode, Item item, ItemCatalog.BaseType type, ModCatalog mods)
    {
        if (item.SkinTransferSource is not null || type.Components.Contains("Transformed") || type.Unmodifiable
            || !item.Identified || item.Mirrored || !CrucibleTreeEngine.CanHaveTree(item, type, mods)) return false;

        bool hasTree = CrucibleTreeStorage.GetTree(item, mods) is { HasTree: true, Layout: not 0 };
        return mode switch
        {
            0 or 1 => item.Rarity == ItemRarity.Unique && (mode == 1 || !item.Corrupted) && !hasTree,
            2 => item.Rarity != ItemRarity.Unique && !item.Corrupted && hasTree,
            _ => false,
        };
    }
}
