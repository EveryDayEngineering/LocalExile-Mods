using System.Collections.Concurrent;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static LocalExile.Mods.LootTools.LootToolsProtocol;

namespace LocalExile.Mods.LootTools;

public sealed record LootToolsSettings(
    int MaxMagnetRadius = DefaultMagnetRadiusCells,
    int MaxPickupRadius = DefaultPickupRadiusCells,
    int MaxMergeRadius = DefaultMergeRadiusCells,
    int MaxBatchSize = MaxBatchEntityCount,
    bool AutoMergeEnabled = false,
    double AutoMergeIntervalSeconds = DefaultAutoMergeIntervalSeconds,
    bool ScopeMergeToFilter = false)
{
    public LootToolsSettings Validated() => this with
    {
        MaxMagnetRadius = Math.Clamp(MaxMagnetRadius, MinRadiusCells, MaxRadiusCells),
        MaxPickupRadius = Math.Clamp(MaxPickupRadius, MinRadiusCells, MaxRadiusCells),
        MaxMergeRadius = Math.Clamp(MaxMergeRadius, MinRadiusCells, MaxRadiusCells),
        MaxBatchSize = Math.Clamp(MaxBatchSize, 1, MaxBatchEntityCount),
        AutoMergeIntervalSeconds = double.IsFinite(AutoMergeIntervalSeconds)
            ? Math.Clamp(AutoMergeIntervalSeconds, MinAutoMergeIntervalSeconds, MaxAutoMergeIntervalSeconds)
            : DefaultAutoMergeIntervalSeconds,
    };
}

/// <summary>All paths, including chat and automatic passes, use the same admission and mutation rules.</summary>
internal sealed class LootToolsService(LootToolsSettings settings)
{
    enum ActionKind { Magnet, Pickup, Merge }

    readonly record struct Candidate(uint Id, WorldItemObject Ground, (object? By, bool Shared) Origin,
        bool Gold, int MaxStack, double DistanceSquared);

    public LootToolsSettings Settings { get; } = settings.Validated();

    // A connection lasts one area. Only immutable values survive on the character until logout.
    readonly ConcurrentDictionary<string, LootToolsPreferences> _preferences = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _areaNames = AreaNames();

    static Dictionary<string, string> AreaNames()
    {
        Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);
        if (ClientTables.Has("WorldAreas"))
            foreach (var row in ClientTables.Table("WorldAreas"))
                if (row.TextOrNull("Id") is { Length: > 0 } id && row.TextOrNull("Name") is { Length: > 0 } name)
                    names.TryAdd(id, name);
        return names;
    }

    public LootToolsPreferences Preferences(Player player) =>
        _preferences.GetOrAdd(Program.CharacterName(player), _ => new(Settings.MaxMagnetRadius, Settings.MaxPickupRadius,
            Settings.MaxMergeRadius, Settings.AutoMergeEnabled, Settings.ScopeMergeToFilter));

    public void Apply(Player player, LootToolsPreferences requested) =>
        _preferences[Program.CharacterName(player)] = requested with
        {
            MagnetRadius = Clamp(requested.MagnetRadius, Settings.MaxMagnetRadius),
            PickupRadius = Clamp(requested.PickupRadius, Settings.MaxPickupRadius),
            MergeRadius = Clamp(requested.MergeRadius, Settings.MaxMergeRadius),
            ScopeMergeToFilter = Settings.ScopeMergeToFilter || requested.ScopeMergeToFilter,
        };

    public void ForgetCharacter(Player player) => _preferences.TryRemove(Program.CharacterName(player), out _);
    public void Clear() => _preferences.Clear();

    public LootToolsState Snapshot(Player player) => new(Program.CharacterName(player), player.Layout.Id,
        _areaNames.GetValueOrDefault(player.Layout.Id, player.Layout.Id), CombatArea(player),
        Settings.MaxMagnetRadius, Settings.MaxPickupRadius, Settings.MaxMergeRadius, Settings.MaxBatchSize,
        Settings.AutoMergeIntervalSeconds, Settings.ScopeMergeToFilter, Preferences(player));

    static int Clamp(int requested, int maximum) => Math.Clamp(requested, MinRadiusCells, maximum);

    static bool CombatArea(Player p) => !Game.IsNonCombatHub(p);

    public static bool Eligible(Player p) =>
        Game.CurrentGameWork && !p.Closed && !p.LeavingArea && !p.Paused && p.Connection.PlayerSent
        && p.PlayerLife > 0 && !p.RageRetired && !Game.HardcoreProgressBlocked(p)
        && GameEvents.AllowsLoot(p) && p.Trade is null && p.Sale is null && CombatArea(p);

    static bool CanTake(Player player, uint id, ActionKind action) =>
        Game.CanClaimGroundItem(player, id) && Game.IsGroundItemPublishedTo(player, id)
        && (action == ActionKind.Pickup || player.Instance.Ground.AllocationOf(id) is null);

    static IEnumerable<Candidate> Candidates(Player player, uint[]? ids, int radius, ActionKind action)
    {
        var ground = player.Instance.Ground;
        var (x, y) = player.Walk.Position(Game.AreaTime(player));
        IEnumerable<uint> nearby = ids is null
            ? ground.Within(x, y, radius, static _ => true).Select(p => p.Id)
            : ids.Distinct();

        string name = Program.CharacterName(player);
        string? starter = null, support = null;
        bool checkedTutorial = false;
        foreach (uint id in nearby)
        {
            if (ground.Get(id) is not { } drop) continue;
            double distance = DistanceSquared(x, y, drop.GridX, drop.GridY);
            if (distance > radius * radius || (action == ActionKind.Magnet && distance <= MagnetDeadZone * MagnetDeadZone))
                continue;
            if (!CanTake(player, id, action)) continue;

            var item = drop.Item;
            var type = Game.ItemsFor(player).ByHash(item.TypeHash);
            if (type is null || type.Quest is not null || item.Components.Contains("Quest")
                || type.Class is "QuestItem" or "AtlasUpgradeItem" || player.Instance.IsStartWeapon(name, id))
                continue;

            bool gold = Game.IsGold(drop);
            int max = gold ? GoldMaxGroundStack : type.MaxStack;
            if (action == ActionKind.Merge && (max <= 1 || item.StackSize == 0 || item.StackSize >= max
                || !PlayerInventories.CanStackTogether(item, item))) continue;

            if (!checkedTutorial)
            {
                checkedTutorial = true;
                if (CharacterSaves.Load(name)?.Tutorial is { } tutorial)
                {
                    starter = TutorialObjects.DropKey(name, tutorial, false);
                    support = TutorialObjects.DropKey(name, tutorial, true);
                }
            }
            if ((starter is not null && player.Instance.IsStartWeapon(starter, id))
                || (support is not null && player.Instance.IsStartWeapon(support, id))) continue;
            yield return new(id, drop, ground.Origin(id), gold, max, distance);
        }
    }

    public static bool HasPartialStacks(Player player, int radius) =>
        Candidates(player, null, radius, ActionKind.Merge).Skip(1).Any();

    static LootToolsToastNotification Unavailable(string title) =>
        new(title, "Loot actions require a live character in a combat area.", "Warning");

    public async Task<LootToolsToastNotification> Magnet(Player player, uint[]? ids, int requestedRadius)
    {
        const string title = "Loot Magnet";
        if (!Eligible(player)) return Unavailable(title);
        int radius = Clamp(requestedRadius, Settings.MaxMagnetRadius);
        int moved = 0;
        foreach (var c in Candidates(player, ids, radius, ActionKind.Magnet)
            .OrderBy(c => c.DistanceSquared).ThenBy(c => c.Id))
        {
            if (moved >= Settings.MaxBatchSize || !Eligible(player)) break;
            var at = player.Walk.Position(Game.AreaTime(player));
            var target = Game.ScatterDropPosition(player, at, Game.AreaRng(player));
            // A relocated item should never immediately consume the next magnet batch.
            if (DistanceSquared(at.X, at.Y, target.X, target.Y) > MagnetDeadZone * MagnetDeadZone
                || DistanceSquared(c.Ground.GridX, c.Ground.GridY, target.X, target.Y) < 4
                || !player.Layout.WalkableFor(target.X, target.Y, 1))
                target = at;
            if (!player.Layout.WalkableFor(target.X, target.Y, 1) || !CanTake(player, c.Id, ActionKind.Magnet)) continue;

            var drop = c.Ground with { GridX = target.X, GridY = target.Y };
            if (player.Instance.Ground.Take(c.Id, c.Ground) is null) continue;
            uint id = player.Instance.Ground.Add(drop, c.Origin.By, c.Origin.Shared, justDropped: false);
            moved++;
            await Remove(player, c);
            await Publish(player, id, drop, c.Origin);
        }
        return moved == 0 ? new(title, "No eligible items to pull.") : new(title, $"Pulled {moved} item(s).", "Success");
    }

    public async Task<LootToolsToastNotification> Pickup(Player player, uint[]? ids, int requestedRadius)
    {
        const string title = "AoE Pickup";
        if (!Eligible(player)) return Unavailable(title);
        int radius = Clamp(requestedRadius, Settings.MaxPickupRadius);
        int picked = 0, gold = 0, full = 0, claimed = 0;
        bool goldAtLimit = false;
        foreach (var c in Candidates(player, ids, radius, ActionKind.Pickup)
            .OrderBy(c => c.Gold ? 0 : c.MaxStack > 1 ? 1 : 2).ThenBy(c => c.DistanceSquared).ThenBy(c => c.Id))
        {
            if (claimed >= Settings.MaxBatchSize || !Eligible(player)) break;
            if (!CanTake(player, c.Id, ActionKind.Pickup)) continue;
            // The stash clamps at uint.MaxValue. Leave a pile intact if its full value cannot be credited.
            if (c.Gold && c.Ground.Item.StackSize > uint.MaxValue - Game.PersonalStashOf(player).Gold)
            {
                goldAtLimit = true;
                continue;
            }

            Game.GroundPickup? result = c.Gold || c.MaxStack > 1
                ? Game.TakeGroundStack(player, c.Id, c.Ground, out bool inventoryFull)
                : TakeSingle(player, c, out inventoryFull);
            if (result is null)
            {
                if (inventoryFull) full++;
                continue;
            }

            // TakeGroundStack returns a gold update only to the winner of this particular claim.
            claimed++;
            if (c.Gold) gold += c.Ground.Item.StackSize;
            else picked++;
            await Remove(player, c);
            await Program.Send(player, result.Update, result.Log);
            if (result.Rest is { } rest) await Publish(player, result.RestId, rest, c.Origin);
        }

        if (full > 0) await Program.Send(player, InstanceItems.InventoryFull(), "0x0117 Loot Tools inventory full");
        List<string> parts = [];
        if (picked > 0) parts.Add($"Picked up {picked} item(s)");
        if (gold > 0) parts.Add($"+{gold} gold");
        if (goldAtLimit) parts.Add("gold limit reached");
        if (full > 0) parts.Add($"{full} did not fit");
        return new(title, parts.Count > 0 ? string.Join(", ", parts) + "." : "No eligible items to pick up.",
            full > 0 || goldAtLimit ? "Warning" : claimed > 0 ? "Success" : "Info", gold);
    }

    static Game.GroundPickup? TakeSingle(Player player, Candidate c, out bool inventoryFull)
    {
        inventoryFull = false;
        using var mutation = Game.ProjectileMutation(player, advance: false, phase: "Loot Tools pickup");
        if (Game.ShapeOf(c.Ground.Item) is not { } shape) return null;
        var items = Game.ItemsOf(player);
        byte row = PlayerInventories.MainInventory;
        var cell = items.FreeCell(row, shape.Width, shape.Height, Game.ShapeOf);
        if (cell is null && Game.ExpandedInventoryGranted(player))
        {
            row = PlayerInventories.ExpandedInventory;
            cell = items.FreeCell(row, shape.Width, shape.Height, Game.ShapeOf);
        }
        if (cell is not { } spot)
        {
            inventoryFull = true;
            return null;
        }
        var ground = player.Instance.Ground;
        var origin = ground.Origin(c.Id);
        var held = ground.AllocationOf(c.Id);
        if (!CanTake(player, c.Id, ActionKind.Pickup) || ground.Take(c.Id, c.Ground) is null) return null;
        var placed = Game.KeepOnGroundIfNotSaved(player, c.Ground,
            () => items.Put(row, new InventoryItem(items.NewItemId(), spot.X, spot.Y, c.Ground.Item)), c.Id, origin, held);
        return new(InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [], [placed]),
            $"0x00bf Loot Tools pickup 0x{c.Id:x}");
    }

    public async Task<LootToolsToastNotification> Merge(Player player, uint[]? ids, int requestedRadius)
    {
        const string title = "Ground Merge";
        if (!Eligible(player)) return Unavailable(title);
        if (ids is null && Preferences(player).ScopeMergeToFilter)
            return new(title, "This merge needs filter-visible items from LECE.", "Warning");
        int radius = Clamp(requestedRadius, Settings.MaxMergeRadius);
        int removed = 0, created = 0;
        var ground = player.Instance.Ground;
        var candidates = Candidates(player, ids, radius, ActionKind.Merge);
        foreach (var group in CompatibleGroups(candidates))
        {
            int budget = Settings.MaxBatchSize - removed;
            if (budget < 2 || !Eligible(player)) break;
            // Smallest first maximizes the chance that the bounded group actually removes a pile.
            var batch = group.OrderBy(c => c.Ground.Item.StackSize).ThenBy(c => c.DistanceSquared)
                .ThenBy(c => c.Id).Take(budget).ToArray();
            int max = batch[0].MaxStack;
            if (batch.Sum(c => (int)c.Ground.Item.StackSize) > (batch.Length - 1) * max) continue;

            List<Candidate> taken = [];
            foreach (var c in batch)
                if (CanTake(player, c.Id, ActionKind.Merge) && ground.Take(c.Id, c.Ground) is not null)
                    taken.Add(c);

            int total = taken.Sum(c => (int)c.Ground.Item.StackSize);
            if (taken.Count < 2 || total > (taken.Count - 1) * max)
            {
                foreach (var c in taken) ground.Restore(c.Id, c.Ground, c.Origin.By, c.Origin.Shared, null);
                continue;
            }

            var anchor = taken.MinBy(c => c.DistanceSquared);
            string? note = null;
            foreach (var c in taken) note = PlayerInventories.CombineStackNotes(note, c.Ground.Item.Note);
            List<(uint Id, WorldItemObject Drop)> replacements = [];
            while (total > 0)
            {
                ushort amount = (ushort)Math.Min(total, max);
                total -= amount;
                var drop = anchor.Ground with { Item = anchor.Ground.Item with { StackSize = amount, Note = note } };
                replacements.Add((ground.Add(drop, anchor.Origin.By, anchor.Origin.Shared, justDropped: false), drop));
            }
            removed += taken.Count;
            created += replacements.Count;
            foreach (var c in taken) await Remove(player, c);
            foreach (var (id, drop) in replacements) await Publish(player, id, drop, anchor.Origin);
        }
        return removed == 0 ? new(title, "No compatible stacks to consolidate.")
            : new(title, $"Merged {removed} stacks into {created} pile(s).", "Success");
    }

    static IEnumerable<List<Candidate>> CompatibleGroups(IEnumerable<Candidate> candidates)
    {
        // Normalize only count and note. Wire variants of the same base must also match.
        foreach (var variants in candidates.GroupBy(c => (c.Origin, c.Ground.PlayerDropped, c.Ground.Item.Stolen,
            c.Ground.Item.Quality, c.Ground.Item.AlternateQualityType,
            Payload: Convert.ToHexString((c.Ground.Item with { StackSize = 1, Note = null }).Payload()))))
        {
            // A blank note may join one named group but must never bridge two different notes.
            Dictionary<string, List<Candidate>> groups = new(StringComparer.Ordinal);
            foreach (var candidate in variants.OrderBy(c => string.IsNullOrEmpty(c.Ground.Item.Note)))
            {
                var item = candidate.Ground.Item;
                string key = item.Note ?? "";
                if (key.Length == 0 && groups.Count > 0) key = groups.First().Key;
                if (!groups.TryGetValue(key, out var group)) groups[key] = group = [];
                if (group.Count == 0 || PlayerInventories.CanStackTogether(group[0].Ground.Item, item))
                    group.Add(candidate);
            }
            foreach (var group in groups.Values)
                if (group.Count >= 2) yield return group;
        }
    }

    // During an owned area frame the first send enters the shared delta for every viewer.
    // A second create there would publish the same entity twice. Other connections need direct sends.
    static IEnumerable<Player> Members(Player player, (object? By, bool Shared) origin)
    {
        var viewers = player.Instance.PlayersExcept(player.Id).Prepend(player)
            .Where(p => !p.Closed && !p.LeavingArea && p.Instance == player.Instance
                && (origin.Shared || ReferenceEquals(p, origin.By))).Distinct().ToArray();
        static bool SharedFrame(Player p) => p.Area.Owned && p.Connection.WorldOutput.Started;
        if (viewers.FirstOrDefault(SharedFrame) is { } through) yield return through;
        foreach (var viewer in viewers)
            if (!SharedFrame(viewer)) yield return viewer;
    }

    static async Task Remove(Player player, Candidate c)
    {
        foreach (var viewer in Members(player, c.Origin))
            if (Game.IsGroundItemPublishedTo(viewer, c.Id))
                await Game.SendWorldRemoval(viewer, c.Id, $"0x02bd Loot Tools remove 0x{c.Id:x}");
    }

    static async Task Publish(Player player, uint id, WorldItemObject drop, (object? By, bool Shared) origin)
    {
        foreach (var viewer in Members(player, origin))
            await Game.SendGroundItem(viewer, id, drop, $"0x02bb Loot Tools create 0x{id:x}", justDropped: false);
    }

    static double DistanceSquared(int x, int y, int otherX, int otherY)
    {
        double dx = x - (double)otherX, dy = y - (double)otherY;
        return dx * dx + dy * dy;
    }
}
