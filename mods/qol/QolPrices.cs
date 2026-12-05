using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Trade;

public sealed partial class QolMod
{
    // The Faustus rates the live economy mod saved (ExchangeRateStore.File), read again when the file changes.
    ExchangeRates? _rates;
    DateTime _ratesWritten;

    Dictionary<string, ExchangePrice>? Prices()
    {
        string file = ExchangeRateStore.File;
        if (!File.Exists(file)) return null;
        var written = File.GetLastWriteTimeUtc(file);
        if (_rates is null || written != _ratesWritten)
        {
            try { _rates = ExchangeRates.Parse(File.ReadAllText(file)); _ratesWritten = written; }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { return _rates?.Prices(_choices.Prices.Standard); }
        }
        return _rates?.Prices(_choices.Prices.Standard);
    }

    /// <summary>The price lines of the last 6 seconds, for the overlay; with their ids ("id|text") for the floating
    /// style, which shows each line once.</summary>
    static string Pickups(PlayerState state, bool ids)
    {
        lock (state.Pickups)
        {
            state.Pickups.RemoveAll(p => DateTime.UtcNow - p.At > TimeSpan.FromSeconds(6));
            return string.Join("\n", state.Pickups.Select(p => ids ? p.Id + "|" + p.Text : p.Text));
        }
    }

    sealed class PriceWatch
    {
        public readonly Dictionary<uint, (int X, int Y, uint Type, int Stack)> OnGround = [];
        public readonly Dictionary<uint, int> Held = [];
        public object? Ground;
        public int GroundDirty = 1;
        public int InvDirty = 1;
    }
    readonly ConditionalWeakTable<Player, PriceWatch> _watches = new();

    void HookPriceWatch(string id)
    {
        if (typeof(GameEvents).GetField("GroundItemPreparing")?.GetValue(null) is GameEvent<Func<Player, Item, Item>> preparing)
            preparing.Add(id, (player, item) =>
            {
                if (_watches.TryGetValue(player, out var w)) Volatile.Write(ref w.GroundDirty, 1);
                return item;
            });
        if (typeof(GameEvents).GetField("InventoryChanged")?.GetValue(null) is GameEvent<Func<Player, byte, Task>> moved)
            moved.Add(id, (player, row) =>
            {
                if (row is PlayerInventories.MainInventory or PlayerInventories.Cursor && _watches.TryGetValue(player, out var w))
                    Volatile.Write(ref w.InvDirty, 1);
                return Task.CompletedTask;
            });
    }

    byte? _chaosIcon, _divineIcon, _goldIcon;
    byte PopupIcon(bool divine)
    {
        if (_chaosIcon is null)
        {
            var rows = GameServer.Core.ClientTables.Table("WorldPopupIconTypes").ToList();
            int Row(string id, int fallback) => rows.FindIndex(r => r.Text("Id") == id) is int i and >= 0 ? i : fallback;
            // The rows of qol's content pack, or the Sanctum currency's when the pack is not applied.
            _chaosIcon = (byte)(Row("LocalExileChaosPopup", 2) + 1);
            _divineIcon = (byte)(Row("LocalExileDivinePopup", 2) + 1);
            _goldIcon = (byte)(Row("GoldCoin", 3) + 1);
        }
        // "gold": the game's own gold coin popup, for every price.
        if (string.Equals(_choices.Prices.PopupIcon, "gold", StringComparison.OrdinalIgnoreCase) && _goldIcon is not null) return _goldIcon.Value;
        return divine ? _divineIcon!.Value : _chaosIcon!.Value;
    }

    /// <summary>On each tick: a priced item that left the ground while the player's own count of its type grew was
    /// picked up; its stack's worth shows as a number popup where it lay, in divines from one divine up, else in chaos.</summary>
    async Task WatchPrices(Player player, PlayerState state)
    {
        if (!state.Prices) return;
        var watch = _watches.GetOrCreateValue(player);
        var ground = player.Instance.Ground;
        bool areaChanged = !ReferenceEquals(watch.Ground, ground);
        if (areaChanged)
        {
            watch.Ground = ground;
            watch.OnGround.Clear();
            watch.Held.Clear();
            Volatile.Write(ref watch.GroundDirty, 1);
            Volatile.Write(ref watch.InvDirty, 1);
        }
        bool groundDirty = Interlocked.Exchange(ref watch.GroundDirty, 0) != 0;
        bool invDirty = Interlocked.Exchange(ref watch.InvDirty, 0) != 0;
        if (!groundDirty && !invDirty) return;
        var prices = Prices();
        if (prices is null) return;
        var items = Game.ItemsOf(player);
        var catalog = Game.ItemsFor(player);
        if (groundDirty || invDirty)
        {
            var now = new Dictionary<uint, (int, int, uint, int)>();
            foreach (var (id, lying) in ground.All())
                if (catalog.ByHash(lying.Item.TypeHash) is { } type && prices.ContainsKey(type.Id))
                    now[id] = (lying.GridX, lying.GridY, lying.Item.TypeHash, lying.Item.StackSize);
            if (invDirty)
            {
                var held = new Dictionary<uint, int>();
                foreach (byte row in new[] { PlayerInventories.MainInventory, PlayerInventories.Cursor })
                    foreach (var it in items.Items(row))
                        held[it.Item.TypeHash] = held.GetValueOrDefault(it.Item.TypeHash) + it.Item.StackSize;
                if (!areaChanged)
                {
                    double divine = prices.TryGetValue(ExchangeRates.Divine, out var d) ? d.Chaos : 0;
                    foreach (var (id, (x, y, typeHash, stack)) in watch.OnGround)
                    {
                        if (now.ContainsKey(id)) continue;
                        if (held.GetValueOrDefault(typeHash) <= watch.Held.GetValueOrDefault(typeHash)) continue;
                        if (catalog.ByHash(typeHash) is not { } type || !prices.TryGetValue(type.Id, out var price)) continue;
                        double chaos = price.Chaos * stack;
                        if (chaos <= 0) continue;
                        bool inDivines = divine > 0 && chaos >= divine && type.Id != ExchangeRates.Divine;
                        int amount = (int)Math.Round(inDivines ? chaos / divine : chaos);
                        bool popup = chaos >= Math.Max(1, _choices.Prices.MinimumChaos) && amount > 0;
                        // The overlay's line: any worth, to the cent (the game's own popup shows whole numbers only). Only where
                        // the game's popup does not show already, unless overlayWithPopups asks for both.
                        if (_choices.Prices.Overlay && chaos >= _choices.Prices.OverlayMinimum && (!popup || _choices.Prices.OverlayWithPopups))
                            lock (state.Pickups)
                            {
                                string worth = inDivines ? $"{chaos / divine:0.##} divine" : $"{chaos:0.##} chaos";
                                state.Pickups.Add((++state.PickupId, DateTime.UtcNow, $"+{worth}  {(stack > 1 ? stack + " x " : "")}{type.Name}"));
                                if (state.Pickups.Count > 8) state.Pickups.RemoveAt(0);
                            }
                        if (!popup) continue;
                        await Program.Send(player, InstanceEntities.WorldPopupIcon(x, y, player.Id, PopupIcon(inDivines), amount),
                            $"qol: {stack} {type.Name} worth {amount} {(inDivines ? "divine" : "chaos")}");
                    }
                }
                watch.Held.Clear();
                foreach (var (k, v) in held) watch.Held[k] = v;
            }
            watch.OnGround.Clear();
            foreach (var (id, v) in now) watch.OnGround[id] = v;
        }
    }

    /// <summary>Shows the same price popup / overlay line for currency-style drops that were auto-stashed straight from the ground.</summary>
    async Task NotifyAutoStashedPrices(Player player, PlayerState state, List<(ItemCatalog.BaseType Type, int Stack, int X, int Y)> events)
    {
        if (!state.Prices || events.Count == 0) return;
        var prices = Prices();
        if (prices is null) return;
        double divine = prices.TryGetValue(ExchangeRates.Divine, out var d) ? d.Chaos : 0;
        foreach (var (type, stack, x, y) in events)
        {
            if (stack <= 0 || !prices.TryGetValue(type.Id, out var price)) continue;
            double chaos = price.Chaos * stack;
            if (chaos <= 0) continue;
            bool inDivines = divine > 0 && chaos >= divine && type.Id != ExchangeRates.Divine;
            int amount = (int)Math.Round(inDivines ? chaos / divine : chaos);
            bool popup = chaos >= Math.Max(1, _choices.Prices.MinimumChaos) && amount > 0;
            if (_choices.Prices.Overlay && chaos >= _choices.Prices.OverlayMinimum && (!popup || _choices.Prices.OverlayWithPopups))
                lock (state.Pickups)
                {
                    string worth = inDivines ? $"{chaos / divine:0.##} divine" : $"{chaos:0.##} chaos";
                    state.Pickups.Add((++state.PickupId, DateTime.UtcNow, $"+{worth}  {(stack > 1 ? stack + " x " : "")}{type.Name}"));
                    if (state.Pickups.Count > 8) state.Pickups.RemoveAt(0);
                }
            if (!popup) continue;
            await Program.Send(player, InstanceEntities.WorldPopupIcon(x, y, player.Id, PopupIcon(inDivines), amount),
                $"qol: auto-stashed {stack} {type.Name} worth {amount} {(inDivines ? "divine" : "chaos")}");
        }
    }
}
