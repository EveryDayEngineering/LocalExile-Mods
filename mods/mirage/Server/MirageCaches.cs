using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.Mirage;

/// <summary>The Djinn's caches: walking up to them, opening them and their loot.</summary>
static class MirageCaches
{
    static readonly HashSet<string> Weapons = new(StringComparer.Ordinal)
    {
        "Claw", "Dagger", "Rune Dagger", "Wand", "One Hand Sword", "Thrusting One Hand Sword", "One Hand Axe", "One Hand Mace",
        "Sceptre", "Bow", "Staff", "Warstaff", "Two Hand Sword", "Two Hand Axe", "Two Hand Mace",
    };
    static readonly HashSet<string> Armour = new(StringComparer.Ordinal) { "Body Armour", "Helmet", "Gloves", "Boots", "Shield" };
    static readonly HashSet<string> Jewellery = new(StringComparer.Ordinal) { "Amulet", "Ring", "Belt" };

    /// <summary>Walks the player up to the object; true when they reached it and it is theirs to use.</summary>
    public static async Task<bool> WalkUp(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt, SharedObject target)
    {
        int reach = Math.Max(2, target.Size);
        if (!TryBeginObjectWalk(player, requestedAt, target.X, target.Y, reach, out var walk)) return false;
        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)   // a lockstep client got its start from the frame pass
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, target.X, target.Y,
                use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId), null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action) || player.Closed || player.LeavingArea) return false;
        bool reached = GameServer.Core.World.PlayerWalk.InWalkUpRange(stop, (target.X, target.Y), reach);
        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
        return reached;
    }

    /// <summary>
    /// Opens a cache once: its animation, then its items for the instance. True when this call opened it.
    /// <paramref name="opened"/> runs once the items are on the ground, before the animation.
    /// </summary>
    public static async Task<bool> Open(Player player, SharedObject cache, string kind, int tier, Action? opened = null)
    {
        lock (cache)
        {
            if (cache.Opened || cache.Removed) return false;
            cache.Opened = true;
        }
        uint id = cache.Id;
        int x = cache.X, y = cache.Y;
        var placed = new List<(uint Id, WorldItemObject Item, string Log)>();
        bool loot = Environment.GetEnvironmentVariable("Game_DROPS") != "0" && GameEvents.AllowsLoot(player);
        if (loot)
        {
            List<ItemDrops.Drop> drops;
            var rng = AreaRng(player);
            try
            {
                int count = kind == "Jewel" ? tier : tier switch { 1 => 2, 2 => 3, _ => 5 };
                drops = MirageWishes.CacheDrops(player, kind, rng)
                    ?? [.. DropsFor(player).Container(MirageSource.Level(player), count, 50 * (tier - 1), rng, Accepts(kind))];
                GameEvents.RunChestDrops(player, "mirage", cache.Type, drops);
            }
            catch
            {
                lock (cache) cache.Opened = false;   // nothing dropped yet: the cache can be opened again
                throw;
            }
            foreach (var drop in ItemDrops.Stacked(drops))
            {
                var at = player.Layout.Near((x + rng.Next(-2, 3), y + rng.Next(-2, 3)));
                var ground = new WorldItemObject(at.X, at.Y, drop.Item);
                uint gid = player.Instance.Ground.Add(ground, player, shared: drop.Type.Quest is null);
                placed.Add((gid, ground, $"Mirage: {drop.Type.Name} from {cache.Type}"));
            }
        }
        MirageMod.Log($"{CharacterName(player)}: opens {cache.Type} ({placed.Count} item(s))");
        opened?.Invoke();
        await PresentDrops(player, placed, ChestAnimations.ChestDropDelaySeconds, async () =>
        {
            int icon = cache.Component("MinimapIcon");
            if (icon >= 0) await SendWorldRecord(player, id, InstanceEntities.HideMinimapIcon(id, (byte)icon), null);
            await ChestAnimations.Open(player, id);
        });
        return true;
    }

    static Func<ItemCatalog.BaseType, bool>? Accepts(string kind) => kind switch
    {
        "Currency" => t => t.Class == "StackableCurrency",
        "Jewellery" => t => Jewellery.Contains(t.Class),
        "Weapons" => t => Weapons.Contains(t.Class),
        "Armour" => t => Armour.Contains(t.Class),
        "Jewel" => t => t.Class is "Jewel" or "AbyssJewel",
        _ => null,
    };

    /// <summary>A Djinn's cache of a random kind: mostly bronze, sometimes silver, rarely gold.</summary>
    public static (string Chest, string Kind, int Tier) Minor(Random rng, int? tier = null, string? kind = null)
    {
        int roll = rng.Next(100);
        int t = tier ?? (roll < 70 ? 1 : roll < 95 ? 2 : 3);
        string k = kind ?? MirageData.CacheKinds[rng.Next(MirageData.CacheKinds.Length)];
        string metal = t switch { 1 => "Bronze", 2 => "Silver", _ => "Gold" };
        return ($"Metadata/Chests/Faridun/MinorCache{metal}{k}", k, t);
    }
}
