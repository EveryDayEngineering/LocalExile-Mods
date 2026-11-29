using GameServer.Core.Protocol.Instance;

// Currency Aura: currency near the player is picked up by itself while playing, the way gold is, and by choice divination
// cards, scarabs and the other fragments (Sacrifice and Mortal fragments, keys, crests, emblems, Breachstones, Maven
// invitations, Reliquary Keys, Allflame Embers, Echoes ...). A stack is taken only when all of it fits, an item that
// doesn't stack only into a free cell; only the player's own or shared drops, never items the player dropped. Gear,
// flasks, gems and maps are never taken.
public sealed class CurrencyAuraMod : IMod
{
    public sealed record Choices(bool Enabled, int Radius, bool Cards, bool Scarabs, bool Fragments, List<string> Skip,
        bool Delay, double DelaySeconds);

    // When each ground item of the player's area was first seen, for the pickup delay (the ground keeps no drop time).
    sealed class Seen
    {
        internal readonly Dictionary<uint, double> First = [];
        internal object? Instance;
    }
    const string Usage = "/currencyaura [on|off|radius <5-100>|delay on|off|<seconds>|cards on|off|scarabs on|off|fragments on|off|skip <item>|unskip <item>]";
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, Seen> seen = new();
    IModContext mod = null!;
    volatile Choices choices = null!;

    public void Load(IModContext context)
    {
        mod = context;
        choices = Clamp(mod.Settings<Choices>());
        GameEvents.AreaTick.Add(mod.Manifest.Id, GameEvents.Always(Tick));
        GameEvents.Command(mod.Manifest.Id, "currencyaura", Usage, Command);
        mod.Log($"currency auto-loot {(choices.Enabled ? "on" : "off")} within {choices.Radius} cells" +
            (choices.Delay ? $", {choices.DelaySeconds:0.#} s after an item drops." : "."));
    }

    static Choices Clamp(Choices c) => c with
    {
        Radius = Math.Clamp(c.Radius, 5, 100), Skip = c.Skip ?? [],
        DelaySeconds = double.IsFinite(c.DelaySeconds) ? Math.Clamp(c.DelaySeconds, 0.5, 15) : 2,
    };

    // The pickup delay: every ground item of the area gets the time it was first seen; an item is picked up only once that
    // long ago, so drops land, show their label and beam, and then go into the inventory. A new area starts over.
    Dictionary<uint, double> FirstSeen(Player player, double now)
    {
        var s = seen.GetValue(player, _ => new());
        lock (s)
        {
            if (!ReferenceEquals(s.Instance, player.Instance)) { s.First.Clear(); s.Instance = player.Instance; }
            var live = new HashSet<uint>();
            foreach (var (id, _) in player.Instance.Ground.All()) { live.Add(id); s.First.TryAdd(id, now); }
            if (s.First.Count > live.Count)
                foreach (uint gone in s.First.Keys.Where(k => !live.Contains(k)).ToList()) s.First.Remove(gone);
            return new(s.First);
        }
    }

    static bool Wanted(ItemCatalog.BaseType t, Choices c) => t.Quest is null
        && t.Class switch
        {
            "StackableCurrency" => true,
            "DivinationCard" => c.Cards,
            "MapFragment" => t.Id.Contains("/Scarabs/") ? c.Scarabs : c.Fragments,
            // Breachstones, Maven and other invitations, Reliquary Keys, Allflame Embers.
            "MiscMapItem" or "Breachstone" or "VaultKey" or "NecropolisPack" => c.Fragments,
            _ => false,
        }
        && !c.Skip.Any(s => s.Equals(t.Name, StringComparison.OrdinalIgnoreCase) || s.Equals(t.Id, StringComparison.OrdinalIgnoreCase));

    bool Active(Player player) => mod.Lifetime.IsActive && Game.CurrentGameRules && !player.Closed && !player.LeavingArea
        && !player.Paused && player.Connection.PlayerSent && player.PlayerLife > 0 && !player.RageRetired
        && Program.ModulesFor(player).Contains("Game") && !Game.HardcoreProgressBlocked(player) && GameEvents.AllowsLoot(player);

    static bool InAreaFrame(Player player) => player.Area.Owned && player.Connection.WorldOutput.Started;

    async Task Tick(Player player, double seconds)
    {
        var c = choices;
        if (!c.Enabled || !Active(player)) return;
        double now = player.Clock.Elapsed.TotalSeconds;
        var at = player.Walk.Position(now);
        var items = Game.ItemsFor(player);
        var firstSeen = c.Delay ? FirstSeen(player, now) : null;
        foreach (var (id, ground) in player.Instance.Ground.Within(at.X, at.Y, c.Radius, _ => true).ToList())
        {
            if (ground.PlayerDropped || items.ByHash(ground.Item.TypeHash) is not { } type || !Wanted(type, c)) continue;
            if (firstSeen is not null && now - firstSeen.GetValueOrDefault(id, now) < c.DelaySeconds) continue;
            var (by, shared) = player.Instance.Ground.Origin(id);
            if (!shared && !ReferenceEquals(by, player)) continue;
            // As the game's gold auto-loot: inside the area's frame the removal is ordered after the item's create; outside
            // it, only an item this connection already has a create for. Items re-sent on re-entering the area reach the
            // client through the area's records, not this connection's output, so the check outside a frame alone would
            // skip them for good.
            if (player.Connection.LockstepClient && !InAreaFrame(player) && !player.Connection.WorldOutput.Has(id)) continue;
            if (type.MaxStack > 1)
            {
                if (Game.TakeGroundStack(player, id, ground) is not { } pickup) continue;
                mod.Log($"{type.Name} x{ground.Item.StackSize}");
                await Game.SendPickup(player, id, pickup);
            }
            else if (!await TakeSingle(player, id, ground)) continue;
            else mod.Log(type.Name);
            if (!Active(player)) return;
        }
    }

    // An item that doesn't stack goes into the first free cell of the main inventory, as the game's own pickup does; with
    // no free cell it stays on the ground.
    static async Task<bool> TakeSingle(Player player, uint id, WorldItemObject ground)
    {
        var items = Game.ItemsOf(player);
        var shape = Game.ShapeOf(ground.Item) ?? new(1, 1, "");
        InventoryItem placed;
        byte[] packet;
        using (Game.ProjectileMutation(player, advance: false, phase: "currency aura pickup"))
        {
            if (items.FreeCell(PlayerInventories.MainInventory, shape.Width, shape.Height, Game.ShapeOf) is not { } cell) return false;
            if (player.Instance.Ground.Take(id, ground) is null) return false;
            placed = Game.KeepOnGroundIfNotSaved(player, ground,
                () => items.Put(PlayerInventories.MainInventory, new InventoryItem(items.NewItemId(), cell.X, cell.Y, ground.Item)), id);
            packet = InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                items.NextRevision(PlayerInventories.MainInventory), [], [placed]);
        }
        await Game.SendWorldRemoval(player, id, $"0x02bd remove world item 0x{id:x} (currency aura)");
        await Program.Send(player, packet, $"0x00bf inventory 1: add item {placed.Id} at ({placed.X}, {placed.Y})");
        return true;
    }

    static bool? OnOff(string[] args) => args.Length > 1 ? args[1].ToLowerInvariant() switch { "on" => true, "off" => false, _ => null } : null;

    async Task Command(Player player, string[] args)
    {
        var c = choices;
        string action = args.Length == 0 ? "" : args[0].ToLowerInvariant();
        Choices? next = action switch
        {
            "" => c,
            "on" or "off" => c with { Enabled = action == "on" },
            "radius" when args.Length > 1 && int.TryParse(args[1], out int r) => Clamp(c with { Radius = r }),
            "delay" when OnOff(args) is bool on => c with { Delay = on },
            "delay" when args.Length > 1 && double.TryParse(args[1], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double d) => Clamp(c with { Delay = true, DelaySeconds = d }),
            "cards" when OnOff(args) is bool on => c with { Cards = on },
            "scarabs" when OnOff(args) is bool on => c with { Scarabs = on },
            "fragments" when OnOff(args) is bool on => c with { Fragments = on },
            "skip" or "unskip" when args.Length > 1 => c with { Skip = Edit(c.Skip, string.Join(" ", args.Skip(1)).Trim().Trim('"'), action == "skip") },
            _ => null,
        };
        if (next is null) { await player.Commands!.Reply("Use " + Usage + "."); return; }
        await player.Commands!.Reply($"Currency Aura: {(next.Enabled ? "on" : "off")}, radius {next.Radius} cells, " +
            $"delay {(next.Delay ? next.DelaySeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " s" : "off")}, " +
            $"cards {(next.Cards ? "on" : "off")}, scarabs {(next.Scarabs ? "on" : "off")}, fragments {(next.Fragments ? "on" : "off")}. " +
            $"Skipped: {(next.Skip.Count == 0 ? "none" : string.Join(", ", next.Skip))}.");
        if (next != c) { choices = next; mod.SaveSettings(next); }
    }

    static List<string> Edit(List<string> list, string item, bool add)
    {
        var result = list.Where(s => !s.Equals(item, StringComparison.OrdinalIgnoreCase)).ToList();
        if (add && item.Length > 0) result.Add(item);
        return result;
    }
}
