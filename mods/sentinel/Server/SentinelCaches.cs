using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;
using static Program;

namespace GameServer.Mods.Sentinel;

/// <summary>
/// Sentinel Caches (Chests rows 2341 SentinelCache, 2342 SentinelCacheQuest): chests that now and then stand in the
/// league's areas and hold Sentinels. The first cache a character opens holds the Sentinel Controller (poewiki.net
/// Sentinel_league, Sentinel_Controller). The state belongs to the instance: a player who enters is shown the same
/// caches, an opened one open.
/// <list type="bullet">
/// <item>Count: CoreLeagues row 26 (Sentinel) of WorldAreaLeagueChances, 8% in the campaign's combat areas and maps
/// (3.29 data; the 3.18 rows have another layout), with the map's league stats as for any league chest.</item>
/// <item>The create: the Sentinel caches have the Smuggler's Cache's component list (Positioned, BaseEvents, Animated,
/// Chest, Stats, ObjectMagicProperties, InteractionAction, MinimapIcon), so they are sent its measured body.</item>
/// <item>Ours (no retail numbers): a character who has no Controller yet gets one cache in each eligible area until
/// they pick up the Controller from one, and it is the quest cache; a cache holds 2 Sentinels and half the time a third, of the area's
/// level.</item>
/// </list>
/// </summary>
internal static class SentinelCaches
{
    const string CachePath = "Metadata/Chests/LeagueSentinel/SentinelCache";
    const string QuestCachePath = "Metadata/Chests/LeagueSentinel/SentinelCacheQuest";
    const string StateKey = "Sentinel.Caches";
    /// <summary>CoreLeagues row 26, Sentinel.</summary>
    const int SentinelLeague = 26;
    const int BoxSize = 2, PlaceApart = 60;
    const string SeenFlag = "SentinelSeenChest", OpenedFlag = "SentinelOpenedChest", HaveControllerFlag = "SentinelHaveController";
    const string ReceivedControllerFlag = "SentinelReceivedController";

    sealed class Box
    {
        public uint Id;
        public required (int X, int Y) Cell;
        public required int Level;
        public required bool Quest;
        public bool Opened;
        public object? Shown;
    }

    sealed class State
    {
        public readonly List<Box> Boxes = [];
        public readonly SemaphoreSlim Gate = new(1, 1);
        public bool Placed;
    }

    static readonly ConditionalWeakTable<InstanceState, State> states = new();

    internal static void Register(string id)
    {
        GameEvents.AreaPopulated.Add(id, Populated);
        GameEvents.PlayerEntered.Add(id, Entered);
        GameEvents.ObjectUse.Add(id, Use);
        GameEvents.GroundItemPicked.Add(id, Picked);
    }

    /// <summary>The Controller counts as received once its owner picks it up: one left on the ground (or never dropped,
    /// with drops off) leaves the next area its quest cache.</summary>
    static async Task Picked(Player player, Item item, int _)
    {
        if (ItemsFor(player).Find(SentinelController.ControllerItem) is not { } controller || item.TypeHash != controller.Hash)
            return;
        var world = WorldOf(player);
        if (((string[])[HaveControllerFlag, ReceivedControllerFlag]).Where(f => !world.HasQuestFlag(f)).ToArray() is { Length: > 0 } missing)
            await world.SetQuestFlagsAsync(missing);
    }

    internal static void Clear()
    {
        foreach (var (instance, state) in states.ToList())
        {
            foreach (var box in state.Boxes)
            {
                if (box.Id == 0) continue;
                foreach (var player in instance.InGamePlayers())
                {
                    player.RemoveBlocker(box.Id);
                    if (!player.Closed && !player.LeavingArea && box.Shown is not null)
                        _ = TrySendWorldRemoval(player, box.Id, $"0x02bd Sentinel Cache removed on unload");
                }
            }
            instance.ContentState.TryRemove(StateKey, out _);
        }
        states.Clear();
    }

    static State For(Player player) => states.GetValue(player.Instance, instance =>
    {
        var state = new State();
        if (instance.ContentState.TryGetValue(StateKey, out var text))
            foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var f = part.Split(',');
                if (f.Length == 6 && uint.TryParse(f[0], out uint id) && int.TryParse(f[1], out int x) && int.TryParse(f[2], out int y)
                    && int.TryParse(f[3], out int level))
                    state.Boxes.Add(new Box { Id = id, Cell = (x, y), Level = level, Quest = f[4] == "q", Opened = f[5] == "o" });
            }
        if (state.Boxes.Count > 0) state.Placed = true;
        return state;
    });

    static State? Existing(Player player)
    {
        if (player.Instance is not { } instance) return null;
        if (states.TryGetValue(instance, out var state)) return state.Boxes.Count > 0 ? state : null;
        return instance.ContentState.ContainsKey(StateKey) ? For(player) : null;
    }

    static void Save(Player player, State state) =>
        player.Instance.ContentState[StateKey] = string.Join(";", state.Boxes.Select(
            b => $"{b.Id},{b.Cell.X},{b.Cell.Y},{b.Level},{(b.Quest ? "q" : "c")},{(b.Opened ? "o" : "c")}"));

    /// <summary>The character has not picked up a Controller from a quest cache yet and holds none. Using the Controller
    /// or the default unlockAllSlots both set SentinelUsedController, so that flag cannot decide the quest cache.</summary>
    static bool NeedsController(Player player)
    {
        var world = WorldOf(player);
        return !world.HasQuestFlag(ReceivedControllerFlag) && !world.HasQuestFlag(HaveControllerFlag);
    }

    /// <summary>A new instance's caches: the Sentinel row's count, on walkable cells apart from the area's other
    /// encounters, deterministic in the area's seed.</summary>
    static async Task Populated(AreaPopulated area)
    {
        var player = area.Player;
        var layout = player.Layout;
        if (layout.Walkable is null || !AllowsRandomLeagueEncounters(player)) return;
        var state = For(player);
        await state.Gate.WaitAsync();
        try
        {
            if (state.Placed) return;
            state.Placed = true;
            var stats = player.Instance.AreaStats(() => AreaLeagueStats(player));
            int S(uint name) => stats.GetValueOrDefault(name);
            if ((S(Stat.MapDisableLeagues) & (1 << SentinelLeague)) != 0 || S(Stat.AtlasKeystoneNoExtraContent) > 0
                || S(Stat.MapNukeEverything) > 0 || S(Stat.MapAreaUnderlevelled) > 0)
                return;
            var rng = new Random(area.Seed ^ 0x53656e74);
            bool hardMode = player.LeagueModule?.HardMode == true;
            int count = LeagueChances.Current.Count(layout.Id, SentinelLeague, rng, alternate: hardMode,
                increased: S(Stat.MapExtraContentHasNoBaseChanceToSpawn) > 0 ? -100 : S(Stat.MapLeagueBaseChancePlusPctFinal),
                added: AdditionalLeagueChance(layout.Id, SentinelLeague, stats, 0));
            bool quest = NeedsController(player);
            if (quest) count = Math.Max(count, 1);
            var taken = area.Taken.ToList();
            for (int i = 0; i < count; i++)
            {
                if (AreaPopulation.EncounterSpot(area, taken, rng, PlaceApart) is not { } cell) break;
                taken.Add(cell);
                var box = new Box { Cell = cell, Level = area.Level, Quest = quest && i == 0 };
                state.Boxes.Add(box);
                await Present(player, box);
                Save(player, state);
            }
        }
        finally { state.Gate.Release(); }
    }

    /// <summary>A player entered: the instance's caches are shown (made again on new ids when the area was made again)
    /// and block the walk; a closed one marks the cache seen.</summary>
    static async Task Entered(Player player)
    {
        if (Existing(player) is not { } state) return;
        bool closed;
        await state.Gate.WaitAsync();
        try
        {
            foreach (var box in state.Boxes)
            {
                if (!ReferenceEquals(box.Shown, player.Area))
                {
                    if (player.Area.Objects.Has(box.Id)) box.Shown = player.Area;
                    else { box.Id = WorldOf(player).NewObjectId(); await Present(player, box); Save(player, state); }
                }
                player.SetObjectBlocker(box.Id, box.Cell.X, box.Cell.Y, BoxSize, true);
            }
            closed = state.Boxes.Any(b => !b.Opened);
        }
        finally { state.Gate.Release(); }
        var world = WorldOf(player);
        if (closed && !world.HasQuestFlag(SeenFlag)) await world.SetQuestFlagsAsync([SeenFlag]);
    }

    /// <summary>The create body of a cache: the core's measured Smuggler's Cache body (the same component list, no
    /// StateMachine). 0-1 flags; 2-9 x, y; 10-13 facing; 14-15 0; 16 0x01; 17 0; 18 Animated (own model); 19 opened;
    /// 20 level; 21 0; 22-31 Stats (no pairs, measured tail); 32-35 ObjectMagicProperties; 36 InteractionAction (0 once
    /// opened); 37 MinimapIcon (0x06 hides it once opened); 38 tasks.</summary>
    static byte[] CreateBody((int X, int Y) cell, int level, bool opened)
    {
        var w = new BlobWriter().U8(0).U8(0);
        w.I32(cell.X).I32(cell.Y).F32(0).U16(0).U8(0x01).U8(0x00);
        w.U8(0x00);
        w.U8(opened ? (byte)1 : (byte)0).U8((byte)Math.Clamp(level, 0, 255)).U8(0);
        w.U8(0x00).U32(0).U32(0x40400000).U8(0x01);
        w.U16(0x0008).U8(0x00).U8(0x00);
        w.U8(opened ? (byte)0x00 : (byte)0x01);
        w.U8(opened ? (byte)0x06 : (byte)0x00);
        return w.U8(0x00).ToArray();
    }

    /// <summary>Create the cache as the area's object. Called under the state's gate.</summary>
    static async Task Present(Player player, Box box)
    {
        if (box.Id == 0) box.Id = WorldOf(player).NewObjectId();
        player.SetObjectBlocker(box.Id, box.Cell.X, box.Cell.Y, BoxSize, true);
        string path = box.Quest ? QuestCachePath : CachePath;
        bool opened = box.Opened;
        await SendWorldCreate(player, box.Id, () =>
            InstanceEntities.CreateInWakeZone(box.Id, InstanceEntities.ObjectTypeHash(path),
                CreateBody(box.Cell, box.Level, opened)),
            $"Sentinel Cache 0x{box.Id:x}{(box.Quest ? " (Controller)" : "")} level {box.Level} at {box.Cell}{(opened ? " (opened)" : "")}");
        box.Shown = player.Area;
    }

    /// <summary>A click on one of the instance's caches: the character walks up to it and opens it.</summary>
    static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (Existing(player) is not { } state) return false;
        Box? box;
        await state.Gate.WaitAsync();
        try { box = state.Boxes.FirstOrDefault(b => b.Id == use.TargetId && b.Id != 0); }
        finally { state.Gate.Release(); }
        if (box is null) return false;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || box.Opened) return true;
        if (!TryBeginObjectWalk(player, requestedAt, box.Cell.X, box.Cell.Y, BoxSize, out var walk)) return true;
        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, box.Cell.X, box.Cell.Y,
                use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId),
                $"0x01ab player opens Sentinel Cache 0x{box.Id:x} from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s",
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        try
        {
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || !PlayerActionCurrent(player, action)
                || !PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), box.Cell, BoxSize)) return true;
            await Open(player, box, state);
        }
        finally
        {
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    static async Task Open(Player player, Box box, State state)
    {
        List<(uint Id, WorldItemObject Ground, string Log)> placed;
        bool controller;
        await state.Gate.WaitAsync();
        try
        {
            if (box.Opened) return;
            box.Opened = true;
            Save(player, state);
            controller = box.Quest && NeedsController(player);
            placed = Loot(player, box, controller);
        }
        finally { state.Gate.Release(); }

        string path = box.Quest ? QuestCachePath : CachePath;
        await PresentDrops(player, placed, ChestAnimations.ChestDropDelaySeconds, async () =>
        {
            int icon = QuestObjectTypes.Find(path)?.Components.ToList().IndexOf("MinimapIcon") ?? -1;
            if (icon >= 0) await SendWorldRecord(player, box.Id, InstanceEntities.HideMinimapIcon(box.Id, (byte)icon), null);
            await ChestAnimations.Open(player, box.Id);
            var world = WorldOf(player);
            if (!world.HasQuestFlag(OpenedFlag)) await world.SetQuestFlagsAsync([OpenedFlag]);
        });
    }

    /// <summary>The cache's items: the Controller (the opener's own) from the quest cache, and Sentinels of the area's
    /// level for everyone.</summary>
    static List<(uint Id, WorldItemObject Ground, string Log)> Loot(Player player, Box box, bool controller)
    {
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0" || !GameEvents.AllowsLoot(player)) return [];
        var catalog = ItemsFor(player);
        var rng = new Random(HashCode.Combine(player.Seed, box.Cell.X, box.Cell.Y, box.Level, 0x53434143));
        var drops = new List<ItemDrops.Drop>();
        if (controller && catalog.Find(SentinelController.ControllerItem) is { Supported: true } controllerType)
            drops.Add(new(ItemCatalog.Create(controllerType), controllerType));
        int sentinels = 2 + (rng.Next(2) == 0 ? 1 : 0);
        for (int i = 0; i < sentinels; i++)
            if (SentinelItems.PickBase(catalog, box.Level, rng) is { } baseId
                && SentinelItems.Create(player, baseId, SentinelItems.FoundRarity(player, rng), box.Level, rng) is { } item
                && catalog.Find(baseId) is { } type)
                for (int n = SentinelItems.Copies(player, catalog, item, rng); n > 0; n--) drops.Add(new(item, type));
        string path = box.Quest ? QuestCachePath : CachePath;
        GameEvents.RunChestDrops(player, "sentinel_cache", path, drops);
        var placed = new List<(uint Id, WorldItemObject Ground, string Log)>();
        foreach (var drop in ItemDrops.Stacked(drops))
        {
            var at = player.Layout.Near((box.Cell.X + rng.Next(-4, 5), box.Cell.Y + rng.Next(-4, 5)));
            var ground = new WorldItemObject(at.X, at.Y, drop.Item);
            uint id = player.Instance.Ground.Add(ground, player, shared: drop.Type.Quest is null);
            placed.Add((id, ground, $"Sentinel Cache drops {drop.Type.Name}"));
        }
        return placed;
    }
}
