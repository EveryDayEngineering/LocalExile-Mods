using System.Globalization;
using System.Reflection;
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

    // When each ground item near the player was first seen, for the pickup delay (the ground keeps no drop time).
    sealed class Seen
    {
        internal readonly Dictionary<uint, double> First = [];
        internal object? Instance;
        internal double PruneAt;
    }
    const int SightCells = 60;       // about a screen: with the delay on, drops this close get their timer when they land
    const double PruneSeconds = 5;   // how often timers of items gone from the ground are dropped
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
            (choices.Delay ? $", {Seconds(choices.DelaySeconds)} s after an item drops." : "."));
    }

    // settings.json declares the delay in 0.5 s steps from 0.5 to 15, and saving a value off that step throws.
    static Choices Clamp(Choices c) => c with
    {
        Radius = Math.Clamp(c.Radius, 5, 100), Skip = c.Skip ?? [],
        DelaySeconds = double.IsFinite(c.DelaySeconds)
            ? Math.Round(Math.Clamp(c.DelaySeconds, 0.5, 15) * 2, MidpointRounding.AwayFromZero) / 2 : 2,
    };

    static string Seconds(double s) => s.ToString("0.#", CultureInfo.InvariantCulture);

    // The pickup delay: each ground item within sight gets the time it was first seen; an item is picked up only once that
    // long ago, so drops land, show their label and beam, and then go into the inventory. A new area starts over.
    Seen Stamp(Player player, IReadOnlyList<(uint Id, WorldItemObject Item)> nearby, double now)
    {
        var s = seen.GetValue(player, _ => new());
        lock (s)
        {
            if (!ReferenceEquals(s.Instance, player.Instance)) { s.First.Clear(); s.Instance = player.Instance; s.PruneAt = 0; }
            foreach (var (id, _) in nearby) s.First.TryAdd(id, now);
            if (now >= s.PruneAt)
            {
                var ground = player.Instance.Ground;
                foreach (uint gone in s.First.Keys.Where(k => ground.Get(k) is null).ToList()) s.First.Remove(gone);
                s.PruneAt = now + PruneSeconds;
            }
        }
        return s;
    }

    static bool SeenLongEnough(Seen s, uint id, double now, double delay)
    {
        lock (s) return s.First.TryGetValue(id, out double first) && now - first >= delay;
    }

    // Party loot allocation (InstanceGround.AllocatedToOther) and the expanded inventory (Game.ExpandedInventoryGranted)
    // are not in every LocalExile release this mod supports, so they are looked up once and skipped where missing.
    // Game.TakeGroundStack already honours the allocation for stacks.
    static MethodInfo? allocatedToOther;
    static bool allocatedLookedUp;
    static readonly MethodInfo? ExpandedGranted = typeof(Game).GetMethod("ExpandedInventoryGranted", [typeof(Player)]);

    static bool AllocatedToOther(Player player, uint id)
    {
        var ground = player.Instance.Ground;
        if (!allocatedLookedUp)
        {
            allocatedToOther = ground.GetType().GetMethod("AllocatedToOther", [typeof(uint), typeof(Player)]);
            allocatedLookedUp = true;
        }
        return allocatedToOther is not null && allocatedToOther.Invoke(ground, [id, player]) is true;
    }

    static bool ExpandedInventoryGranted(Player player) => ExpandedGranted?.Invoke(null, [player]) is true;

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
        // One scan: with the delay on it reaches as far as sight, to start the drops' timers, and picks up within the radius.
        var nearby = player.Instance.Ground.Within(at.X, at.Y, c.Delay ? Math.Max(c.Radius, SightCells) : c.Radius, _ => true);
        var timers = c.Delay ? Stamp(player, nearby, now) : null;
        foreach (var (id, ground) in nearby)
        {
            if (timers is not null && Math.Sqrt(Math.Pow(ground.GridX - at.X, 2) + Math.Pow(ground.GridY - at.Y, 2)) > c.Radius) continue;
            if (ground.PlayerDropped || items.ByHash(ground.Item.TypeHash) is not { } type || !Wanted(type, c)) continue;
            if (timers is not null && !SeenLongEnough(timers, id, now, c.DelaySeconds)) continue;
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

    // An item that doesn't stack goes into the first free cell of the main inventory, then of the expanded inventory when
    // the character has it, as the game's own pickup does; with no free cell it stays on the ground. An item the party
    // loot allocation gives to another player stays too.
    static async Task<bool> TakeSingle(Player player, uint id, WorldItemObject ground)
    {
        if (AllocatedToOther(player, id)) return false;
        var items = Game.ItemsOf(player);
        var shape = Game.ShapeOf(ground.Item) ?? new(1, 1, "");
        byte[] rows = ExpandedInventoryGranted(player)
            ? [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory] : [PlayerInventories.MainInventory];
        InventoryItem placed;
        byte[] packet;
        uint inventory;
        using (Game.ProjectileMutation(player, advance: false, phase: "currency aura pickup"))
        {
            byte row = 0;
            (byte X, byte Y)? free = null;
            foreach (byte r in rows)
                if (items.FreeCell(r, shape.Width, shape.Height, Game.ShapeOf) is { } f) { row = r; free = f; break; }
            if (free is not { } cell) return false;
            if (player.Instance.Ground.Take(id, ground) is null) return false;
            placed = Game.KeepOnGroundIfNotSaved(player, ground,
                () => items.Put(row, new InventoryItem(items.NewItemId(), cell.X, cell.Y, ground.Item)), id);
            inventory = PlayerInventories.InventoryId(row);
            packet = InstanceItems.InventoryChange(inventory, items.NextRevision(row), [], [placed]);
        }
        await Game.SendWorldRemoval(player, id, $"0x02bd remove world item 0x{id:x} (currency aura)");
        await Program.Send(player, packet, $"0x00bf inventory {inventory}: add item {placed.Id} at ({placed.X}, {placed.Y})");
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
            "delay" when args.Length > 1 && double.TryParse(args[1], NumberStyles.Float,
                CultureInfo.InvariantCulture, out double d) => Clamp(c with { Delay = true, DelaySeconds = d }),
            "cards" when OnOff(args) is bool on => c with { Cards = on },
            "scarabs" when OnOff(args) is bool on => c with { Scarabs = on },
            "fragments" when OnOff(args) is bool on => c with { Fragments = on },
            "skip" or "unskip" when args.Length > 1 => c with { Skip = Edit(c.Skip, string.Join(" ", args.Skip(1)).Trim().Trim('"'), action == "skip") },
            _ => null,
        };
        if (next is null) { await player.Commands!.Reply("Use " + Usage + "."); return; }
        // Saved first: a refused save changes nothing, so the settings in memory always match the saved ones.
        if (next != c)
        {
            try { mod.SaveSettings(next); }
            catch (ArgumentException e) { await player.Commands!.Reply($"Currency Aura: not saved ({e.Message})."); return; }
            choices = next;
        }
        await player.Commands!.Reply($"Currency Aura: {(next.Enabled ? "on" : "off")}, radius {next.Radius} cells, " +
            $"delay {(next.Delay ? Seconds(next.DelaySeconds) + " s" : "off")}, " +
            $"cards {(next.Cards ? "on" : "off")}, scarabs {(next.Scarabs ? "on" : "off")}, fragments {(next.Fragments ? "on" : "off")}. " +
            $"Skipped: {(next.Skip.Count == 0 ? "none" : string.Join(", ", next.Skip))}.");
    }

    static List<string> Edit(List<string> list, string item, bool add)
    {
        var result = list.Where(s => !s.Equals(item, StringComparison.OrdinalIgnoreCase)).ToList();
        if (add && item.Length > 0) result.Add(item);
        return result;
    }
}
