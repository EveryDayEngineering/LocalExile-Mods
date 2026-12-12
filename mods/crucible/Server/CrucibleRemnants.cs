using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Crucible;

/// <summary>
/// Crucible Geodes (<c>Igneous Geode</c> -> <c>Primeval Remnant</c>, <c>Crystalline Geode</c> -> <c>Primordial Remnant</c>)
/// and Map Device opening rules for Forge of the Titans (<c>MapDeviceRecipes</c> 52/53).
/// </summary>
public static class CrucibleRemnants
{
    static readonly ConditionalWeakTable<Player, StrongBox<long>> MapDeviceHintSent = new();

    public static void Clear() => MapDeviceHintSent.Clear();

    static bool IsRemnantId(string? id, out bool uber)
    {
        if (string.Equals(id, CrucibleTables.PrimevalRemnantId, StringComparison.OrdinalIgnoreCase))
        {
            uber = false;
            return true;
        }
        if (string.Equals(id, CrucibleTables.PrimordialRemnantId, StringComparison.OrdinalIgnoreCase))
        {
            uber = true;
            return true;
        }
        uber = false;
        return false;
    }

    /// <summary>Handles C→S 0x58 right-click on an Igneous Geode or Crystalline Geode.</summary>
    public static async Task<bool> TryOpenGeode(Player player, byte row, InventoryItem item, ItemCatalog.BaseType type)
    {
        bool uber;
        if (type.Id.Equals(CrucibleTables.IgneousGeodeId, StringComparison.OrdinalIgnoreCase)) uber = false;
        else if (type.Id.Equals(CrucibleTables.CrystallineGeodeId, StringComparison.OrdinalIgnoreCase)) uber = true;
        else return false;

        var catalog = ItemsFor(player);
        var rolls = RollsFor(player);
        string remnantId = uber ? CrucibleTables.PrimordialRemnantId : CrucibleTables.PrimevalRemnantId;
        if (catalog.Find(remnantId) is not { Supported: true } remnantBase)
        {
            await PlayerOf(player).Tell($"Cannot open {type.Name}: {remnantId} is unavailable.");
            return true;
        }

        var items = ItemsOf(player);
        // Reserve space before consuming the geode (unless the stack is size 1, in which case its own cell frees up).
        bool singleStack = item.Item.StackSize <= 1;
        var free = singleStack
            ? ((byte)item.X, (byte)item.Y)
            : items.FreeCell(PlayerInventories.MainInventory, remnantBase.Width, remnantBase.Height, ShapeOf);
        if (free is not var (tx, ty))
        {
            await PlayerOf(player).Tell("Not enough inventory space to open the Geode.");
            return true;
        }

        var remnant = RollRemnant(remnantBase, rolls, uber, Random.Shared);
        byte targetRow = singleStack ? row : PlayerInventories.MainInventory;

        PlayerInventories.Consumption? consumed;
        InventoryItem? created;
        // One save: a failed write never takes the geode without giving the Remnant.
        (consumed, created) = Saves.Atomically(() => items.ConsumeOne(row, item.Id) is { } taken
            ? (taken, items.Put(targetRow, new InventoryItem(items.NewItemId(), tx, ty, remnant)))
            : default((PlayerInventories.Consumption?, InventoryItem?)));
        if (consumed is null || created is null) return true;

        if (targetRow == row)
        {
            var added = new List<InventoryItem>();
            if (consumed.Left is { } left) added.Add(left);
            added.Add(created);
            await Send(player,
                InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [item.Id], added),
                $"0x00bf inventory {row}: opened {type.Name} -> {remnantBase.Name}");
        }
        else
        {
            await Send(player,
                InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [item.Id],
                    consumed.Left is { } left ? [left] : []),
                $"0x00bf inventory {row}: consumed {type.Name}");
            await Send(player,
                InstanceItems.InventoryChange(PlayerInventories.InventoryId(targetRow), items.NextRevision(targetRow), [], [created]),
                $"0x00bf inventory {targetRow}: created {remnantBase.Name}");
        }

        Console.WriteLine($"[crucible] {CharacterName(player)} opened {type.Name} -> {remnantBase.Name} ({remnant.Mods.Count} mods)");
        return true;
    }

    /// <summary>
    /// Rolls a rare <c>Primeval Remnant</c> with six mods ("half of their mods are upsides and half are downsides",
    /// GGG's Crucible video, 2:38; three and three, Q&amp;A) or <c>Primordial Remnant</c> (one more prefix: its implicit
    /// has <c>local_hidden_maximum_prefixes_allowed_+</c> 1) at its base's <c>DropLevel</c>, 80 and 84.
    /// </summary>
    public static Item RollRemnant(ItemCatalog.BaseType remnantBase, ItemRolls rolls, bool uber, Random random)
    {
        byte ilvl = (byte)remnantBase.DropLevel;
        var blank = ItemCatalog.Create(remnantBase) with
        {
            ItemLevel = ilvl,
            Identified = true,
            Rarity = ItemRarity.Rare,
        };
        var rolled = rolls.Roll(blank, ItemRarity.Rare, random, (6, 3));
        if (uber && rolls.AddAffix(rolled, (4, 3), random) is { } extra)
            rolled = extra;
        return rolled with { ItemLevel = ilvl, Identified = true };
    }

    /// <summary>
    /// <see cref="GameEvents.MapOpening"/> handler: opens Forge of the Titans whenever a Primeval or Primordial Remnant
    /// is placed in the Map Device (either standalone via the classic Map Device / <c>MapDeviceRecipes</c> 52/53, or in
    /// a scarab/fragment slot alongside any map in 3.29's Atlas Map Device — in which case only the Remnant is consumed
    /// and the map is preserved), and propagates the Remnant's rolled Domain 33 mods onto <see cref="MapOpening.Opening"/>.
    /// </summary>
    public static void OnMapOpening(MapOpening request)
    {
        if (request.Campaign) return;

        int remnantIndex = -1;
        bool uber = false;
        for (int i = 0; i < request.Slots.Count; i++)
        {
            if (IsRemnantId(request.Slots[i].BaseId, out uber))
            {
                remnantIndex = i;
                break;
            }
        }
        if (remnantIndex < 0) return;

        var remnantSlot = request.Slots[remnantIndex];
        if (request.Player.Closed || request.Player.LeavingArea || request.Player.PlayerLife == 0)
        {
            request.Opening = null;
            request.Reason = "Crucible: you cannot activate the Map Device right now.";
            return;
        }

        // Preserve recipe bonuses only for the selected Remnant, never those of the companion map.
        var opening = request.Opening;
        if (opening is null || !CrucibleTables.IsForgeArea(opening.Area.Id)
            || CrucibleTables.IsUberForgeArea(opening.Area.Id) != uber)
        {
            if (ResolveForgeArea(uber) is not { } forgeArea)
            {
                request.Opening = null;
                request.Reason = "Crucible: Forge of the Titans area data is unavailable.";
                return;
            }
            opening = new MapDevice.Opening(forgeArea, MapMods.None, remnantSlot.BaseRow);
        }

        request.ConsumeSlots = [remnantIndex];
        var modCatalog = ItemsFor(request.Player).Mods;
        var updatedMods = BuildRemnantMods(
            remnantSlot.Mods, remnantSlot.Quality, remnantSlot.Rarity, remnantSlot.Corrupted,
            modCatalog, opening.Mods);
        request.Opening = opening with { Mods = updatedMods };
        request.ReturnToSource = true;
    }

    /// <summary>Builds <see cref="MapMods"/> from a Remnant's rolled Domain 33 mods.</summary>
    public static MapMods BuildRemnantMods(IReadOnlyList<ItemMod> itemMods, byte quality, ItemRarity rarity,
        bool corrupted, ModCatalog modCatalog, MapMods? baseMods = null)
    {
        var explicitMods = new List<IReadOnlyDictionary<uint, int>>();
        var implicitStats = new Dictionary<uint, int>();
        var sum = new Dictionary<uint, int>();

        foreach (var itemMod in itemMods)
        {
            if (modCatalog.ByHash(itemMod.Hash) is not { } mod) continue;
            var target = itemMod.Section == ModSection.Explicit ? new Dictionary<uint, int>() : implicitStats;
            for (int i = 0; i < mod.Stats.Count && i < itemMod.Values.Count; i++)
            {
                uint statId = mod.Stats[i].Id;
                int val = itemMod.Values[i];
                target[statId] = target.GetValueOrDefault(statId) + val;
                sum[statId] = sum.GetValueOrDefault(statId) + val;
            }
            if (itemMod.Section == ModSection.Explicit && target.Count > 0)
                explicitMods.Add(target);
        }

        if (baseMods is not null)
            foreach (var (k, v) in baseMods.Stats)
                if (!sum.ContainsKey(k)) sum[k] = v;

        return new MapMods(sum, quality)
        {
            ExplicitMods = explicitMods,
            Implicit = implicitStats,
            Fragments = baseMods?.Fragments ?? new Dictionary<uint, int>(),
            FragmentCount = baseMods?.FragmentCount ?? 0,
            ScarabCount = baseMods?.ScarabCount ?? 0,
            ScarabKinds = baseMods?.ScarabKinds ?? new Dictionary<string, int>(),
            MapRarity = rarity,
            Corrupted = corrupted,
        };
    }

    /// <summary>Resolves the Forge of the Titans <see cref="MapDevice.MapArea"/> from <c>WorldAreas</c>.</summary>
    public static MapDevice.MapArea? ResolveForgeArea(bool uber)
    {
        string areaId = uber ? CrucibleTables.ForgeUberAreaId : CrucibleTables.ForgeAreaId;
        if (!ClientTables.Has("WorldAreas")) return null;
        foreach (var wa in ClientTables.Table("WorldAreas"))
        {
            if (!string.Equals(wa.Text("Id"), areaId, StringComparison.Ordinal)) continue;
            if (wa.IntOrNull("HASH16") is not int hash) return null;
            int level = wa.IntOrNull("AreaLevel") ?? (uber ? 84 : 80);
            return new MapDevice.MapArea((ushort)hash, areaId, wa.Text("Name") ?? "Forge of the Titans", 0)
            {
                Level = level,
                UsesAtlas = false,
                IsMapArea = wa.BoolOrNull("IsMapArea") == true,
                IsUniqueMapArea = wa.BoolOrNull("IsUniqueMapArea") == true,
            };
        }
        return null;
    }

    /// <summary>
    /// <c>/crucible open</c>: opens Forge of the Titans directly from a Primeval or Primordial Remnant placed in the
    /// Map Device (checked first) or in main inventory, spawning six portals around the hideout / Karui Shores Map Device.
    /// </summary>
    public static async Task TryOpenFromCommand(Player player)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;

        if (MapDeviceHere(player) is not { Campaign: false } || MapDevice.OpenPortalsFromDevice is not { } opener)
        {
            await PlayerOf(player).Tell("Crucible: stand in your hideout (or Karui Shores) near a Map Device to open Forge of the Titans.");
            return;
        }
        if (player.Layout.Id != MapDevice.EndgameTownArea && !OwnHideout(player))
        {
            await PlayerOf(player).Tell("Crucible: only the hideout owner can open Forge of the Titans at this Map Device.");
            return;
        }

        var catalog = ItemsFor(player);
        var items = ItemsOf(player);
        byte foundRow = 0;
        InventoryItem? found = null;
        ItemCatalog.BaseType? foundType = null;
        bool uber = false;

        foreach (byte row in new[] { PlayerInventories.MapDevice, PlayerInventories.MainInventory })
        {
            foreach (var invItem in items.Items(row))
            {
                if (catalog.ByHash(invItem.Item.TypeHash) is { } type && IsRemnantId(type.Id, out uber))
                {
                    foundRow = row;
                    found = invItem;
                    foundType = type;
                    break;
                }
            }
            if (found is not null) break;
        }

        if (found is null || foundType is null)
        {
            await PlayerOf(player).Tell("Crucible: no Primeval Remnant or Primordial Remnant found in your Map Device or inventory.");
            return;
        }

        if (ResolveForgeArea(uber) is not { } forgeArea)
        {
            await PlayerOf(player).Tell("Crucible: Forge of the Titans area data is unavailable.");
            return;
        }

        var mods = BuildRemnantMods(found.Item.Mods, found.Item.Quality, found.Item.Rarity, found.Item.Corrupted, catalog.Mods);
        string owner = CharacterName(player);
        var previousRun = MapDevice.OpenOf(owner)?.Run;
        var consumed = Saves.Atomically(() => items.Items(foundRow).Contains(found)
            ? items.ConsumeOne(foundRow, found.Id) : null);
        if (consumed is null)
        {
            await PlayerOf(player).Tell("Crucible: could not consume the Remnant.");
            return;
        }

        // OpenDeviceArea rejects synchronously or activates before its first await. Do not wait on a
        // network write between committing payment and activation, or publish a removal on refusal.
        MapDevice.OpenMap? opened;
        try
        {
            opened = await opener(player, forgeArea, mods, null, MapDevice.PortalCount);
        }
        catch
        {
            // Failure while notifying a visitor must not refund an already active run.
            if (MapDevice.OpenOf(owner)?.Run == previousRun)
                RestoreRemnant(items, foundRow, found, consumed);
            else
                await SendConsumption();
            throw;
        }
        if (opened is null)
        {
            RestoreRemnant(items, foundRow, found, consumed);
            await PlayerOf(player).Tell("Crucible: could not open portals at this Map Device.");
            return;
        }

        await SendConsumption();

        Task SendConsumption() => Send(player,
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(foundRow), items.NextRevision(foundRow),
                [found.Id], consumed.Left is { } left ? [left] : []),
            $"0x00bf inventory {foundRow}: consumed {foundType.Name} for Forge of the Titans");

        Console.WriteLine($"[crucible] {CharacterName(player)} opened {forgeArea.Id} (lvl {forgeArea.Level}) from {foundType.Name} via /crucible open");
        await PlayerOf(player).Tell($"Crucible: opened {forgeArea.Name} (Area Level {forgeArea.Level}) from {foundType.Name}.");
    }

    static void RestoreRemnant(PlayerInventories items, byte row, InventoryItem original,
        PlayerInventories.Consumption consumed) => Saves.Atomically(() =>
    {
        if (consumed.Removed)
            items.Put(row, original);
        else if (items.Change(row, original.Id, current => current with { StackSize = checked((ushort)(current.StackSize + 1)) }) is null)
            throw new InvalidOperationException("Crucible: the remaining Remnant stack disappeared during activation");
    });

    /// <summary><c>/crucible device</c>: opens the classic 6-slot Map Device window (kind 5) without 3.29 Atlas node gating.</summary>
    public static async Task TryOpenClassicDevice(Player player)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (MapDeviceHere(player) is not { Campaign: false } device)
        {
            await PlayerOf(player).Tell("Crucible: stand in your hideout (or Karui Shores) near a Map Device.");
            return;
        }
        if (player.Layout.Id != MapDevice.EndgameTownArea && !OwnHideout(player))
        {
            await PlayerOf(player).Tell("Crucible: only the hideout owner can activate this Map Device.");
            return;
        }
        await Send(player, InstanceWaypoints.OpenUi(InstanceWaypoints.MapDeviceUi, device.Id),
            "0x007b open classic Map Device window for Crucible Remnants");
    }

    /// <summary>When a Remnant is placed into the Map Device, prints a brief one-time tip on how to activate it in 3.29.</summary>
    public static async Task OnInventoryChanged(Player player, byte row)
    {
        if (row != PlayerInventories.MapDevice || player.Closed || player.LeavingArea || player.PlayerLife == 0
            || MapDeviceHere(player) is not { Campaign: false }
            || (player.Layout.Id != MapDevice.EndgameTownArea && !OwnHideout(player))) return;
        var catalog = ItemsFor(player);
        bool hasRemnant = ItemsOf(player).Items(row)
            .Any(i => catalog.ByHash(i.Item.TypeHash) is { } t && IsRemnantId(t.Id, out _));
        if (!hasRemnant) return;

        var stamp = MapDeviceHintSent.GetOrCreateValue(player);
        long now = Environment.TickCount64;
        lock (stamp)
        {
            if (stamp.Value != 0 && now - stamp.Value < 15_000) return;
            stamp.Value = now;
        }

        await PlayerOf(player).Tell(
            "Crucible: 3.29's Atlas Map Device greys out Activate for standalone Remnants — type /crucible open, " +
            "use /crucible device for the classic Map Device, or put any map in the center slot and click Activate (only the Remnant is consumed).");
    }

    // Our own numbers: GGG never published the geodes' drop rate or levels.
    const double GeodeChance = 0.18;
    const int GeodeAreaLevel = 68, CrystallineAreaLevel = 81;

    /// <summary>The geode of a completed Forge in a map, one roll per encounter: Crystalline only from a full channel.</summary>
    public static Item? RollGeodeDrop(ItemCatalog catalog, int areaLevel, bool fullCharge, double dropRate, Random random)
    {
        if (areaLevel < GeodeAreaLevel || dropRate <= 0) return null;
        if (random.NextDouble() >= Math.Clamp(GeodeChance * dropRate, 0, 1)) return null;
        bool uber = fullCharge && areaLevel >= CrystallineAreaLevel;
        string id = uber ? CrucibleTables.CrystallineGeodeId : CrucibleTables.IgneousGeodeId;
        return catalog.Find(id) is { Supported: true } type ? ItemCatalog.Create(type) : null;
    }
}
