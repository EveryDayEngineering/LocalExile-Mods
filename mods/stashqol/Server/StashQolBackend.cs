using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace LocalExile.Mods.StashQol;

internal sealed record StashQolSettings(
    int MaxRegexRolls = 500,
    bool VendorAllRequiresConfirmation = true,
    int BulkUseMaxActions = 200,
    bool PobAutoApplyOnLevelUp = true,
    bool UpgradeCorruptedMaps = false,
    IReadOnlyList<CustomAffinityRouteRule>? CustomAffinityRoutes = null);

internal sealed class Refusal(string message) : Exception(message);

internal sealed partial class StashQolEngine
{
    private const byte Main = PlayerInventories.MainInventory;
    private const byte Expanded = PlayerInventories.ExpandedInventory;
    private readonly StashQolSettings settings;
    private readonly CancellationToken stopping;
    private readonly ItemText text;

    public StashQolEngine(StashQolSettings settings, CancellationToken stopping)
    {
        this.settings = settings;
        this.stopping = stopping;
        text = new ItemText(StatDescriptions.Load());
    }

    private sealed class AbortTransactionException(string message) : Exception(message);

    // A normal return, even false or null, commits. Keep sends and all awaits outside the save lock.
    private void Commit(Player player, Action change)
    {
        try
        {
            Saves.Atomically(() =>
            {
                try
                {
                    Ready(player);
                    change();
                    Ready(player);
                }
                catch (Refusal ex) { throw new AbortTransactionException(ex.Message); }
            });
        }
        catch (AbortTransactionException ex) { throw new Refusal(ex.Message); }
    }

    private static void Require([DoesNotReturnIf(false)] bool condition, string message)
    {
        if (!condition) throw new Refusal(message);
    }

    private void Ready(Player player)
    {
        Require(!stopping.IsCancellationRequested && !player.Closed && !player.LeavingArea && player.PlayerLife > 0,
            "Session ended or character unavailable.");
        Require(player.Trade is null && player.Sale is null && player.ForesightRequest is null &&
            Game.ItemsOf(player).Offered().Count == 0,
            "Finish the current trade, sale or foresight preview first.");
    }

    private AccountStash Stash(Player player)
    {
        Ready(player);
        Require(player.StashOpen && !player.GuildStashOpen && !player.TradeStashOpen && player.StashObject != 0
            && PlayerWalk.InWalkUpRange(player.Walk.Position(Game.AreaTime(player)), player.StashAt, Player.StashBlockerSize),
            "Open your personal stash and stay within reach.");
        return Game.PersonalStashOf(player);
    }

    // Bit 3 is exposed as remove-only by LECE and public by LocalExile. Neither is a writable target.
    private static bool Writable(InstanceStash.Tab tab) =>
        !tab.Hidden && tab.HiddenKey == 0 && tab.Inventory != 0 &&
        (tab.Flags & (InstanceStash.TabFlags.Hidden | InstanceStash.TabFlags.Public | InstanceStash.TabFlags.Bit0)) == 0 &&
        tab.Type is not (StashRules.Trade or StashRules.Folder);

    private static StashIdentity Identity(InstanceStash.Tab tab) =>
        new(tab.Index, tab.Inventory, tab.Type, 0, (uint)tab.Flags, false);

    public StashIdentity ChatTab(Player player, int? index, byte? type = null)
    {
        var tabs = Stash(player).Records(null);
        var tab = tabs.Where(t => Writable(t) && (type is null || type == t.Type) && (index is null || index == t.Index))
            .OrderBy(t => t.Position).FirstOrDefault() ?? throw new Refusal("No matching writable personal tab.");
        return Identity(tab);
    }

    private AccountStash CheckTab(Player player, StashIdentity id, byte? type = null)
    {
        var stash = Stash(player);
        Require(id is { Mode: 0, IsRemoveOnly: false } && (id.Flags & 0x29) == 0
            && id.Index >= 0 && id.Index < stash.Count, "Select a writable personal tab.");
        var tab = stash.Records(null)[id.Index];
        Require(Writable(tab) && !stash.IsPublic(id.Index) && tab.Inventory == id.Id &&
            tab.Type == id.Type && (type is null || tab.Type == type), "Tab changed or is protected.");
        return stash;
    }

    private static bool Protected(Item item) =>
        item.MercenaryLocked || item.Stolen || item.Foreseeing || item.Reservation is not null;
    private static bool CraftCell(ItemCatalog catalog, byte type, InventoryItem entry) =>
        catalog.Stash.IsInputSlot(type, entry.X, entry.Y) || catalog.Stash.TakesAnything(type, entry.X, entry.Y);

    private sealed class Diff
    {
        public readonly List<uint> Removed = [];
        public readonly List<InventoryItem> Added = [];
        public void Replace(InventoryItem item)
        {
            Removed.Add(item.Id);
            Added.Add(item);
        }

        public Task Send(Player player, byte row, string label) =>
            Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row),
                Game.ItemsOf(player).NextRevision(row), Removed, Added), label);

        public Task SendTab(Player player, AccountStash stash, int tab, string label) =>
            Game.SendTabChange(player, stash, tab, Removed, Added, label);
    }

    private static Diff Changes(Dictionary<int, Diff> diffs, int tab) =>
        diffs.TryGetValue(tab, out var diff) ? diff : diffs[tab] = new();

    public async Task<string> Deposit(Player player, StashIdentity fallback)
    {
        var stash = CheckTab(player, fallback);
        var items = Game.ItemsOf(player);
        var catalog = Game.ItemsFor(player);
        var routes = Routes(player);
        var tabs = stash.Records(null);
        int deposited = 0, partial = 0, skipped = 0;
        foreach (var original in items.Items(Main))
        {
            if (Protected(original.Item) || catalog.Stash.IsQuestItem(original.Item.TypeHash) ||
                catalog.ByHash(original.Item.TypeHash) is not { } type)
            {
                skipped++;
                continue;
            }
            var custom = CustomAffinityMatcher.Matches(routes, type.Id, type.Name, type.Class).Select(t => (int)t);
            int? stock = stash.FindAffinityTab(original.Item, Game.ShapeOf);
            InventoryItem? remaining = original;
            var candidates = stock is int affinity ? custom.Append(affinity) : custom;
            foreach (int tab in candidates.Append(fallback.Index).Distinct())
            {
                if (tab < 0 || tab >= tabs.Count || !Writable(tabs[tab])) continue;
                ItemMoves.Transfer? moved = null;
                Commit(player, () =>
                {
                    Require(ReferenceEquals(stash, CheckTab(player, fallback)) && ReferenceEquals(items, Game.ItemsOf(player)),
                        "Stash or inventory changed during deposit.");
                    CheckTab(player, Identity(tabs[tab]));
                    Require(items.Items(Main).Contains(remaining), "Inventory changed during deposit.");
                    moved = ItemMoves.InventoryToStash(stash, items, tab, original.Id, Game.ShapeOf, out _);
                    if (moved is not null)
                        Require(items.Items(Main).FirstOrDefault(i => i.Id == original.Id) == moved.LeftInInventory,
                            "Deposit could not update the source stack.");
                });
                if (moved is null) continue; // Incompatible/full. The stock transfer left this item untouched.
                await Game.SendTransfer(player, items, stash, moved, tabFirst: false);
                remaining = moved.LeftInInventory;
                if (remaining is null) break;
            }
            if (remaining is null) deposited++;
            else if (remaining.Item.StackSize < original.Item.StackSize) partial++;
            else skipped++;
        }
        return $"Deposited {deposited} stacks. {partial} partial, {skipped} skipped.";
    }

    // No read-only packet revision is exposed. Pin the complete immutable tab snapshot as the
    // content revision, including identity, positions, quantities, notes and rolled modifiers.
    private sealed record Sale(Guid Character, StashIdentity Tab, string Name, InventoryItem[] Revision,
        InventoryItem[] Offered, VendorQuoteResult Quote, string Token, long Expires, bool Chat);

    private readonly ConcurrentDictionary<Player, Sale> sales = new();

    private static InventoryItem[] Eligible(ItemCatalog catalog, int type, IEnumerable<InventoryItem> entries) =>
        [.. entries.Where(e => !Protected(e.Item) && !CraftCell(catalog, (byte)type, e) &&
            !catalog.Stash.IsQuestItem(e.Item.TypeHash) && e.Item.SkinTransferSource is null &&
            !e.Item.Sockets.Any(s => s.Gem is not null)).OrderBy(e => e.Id)];

    public async Task<StashQolToastNotification> Vendor(Player player, VendorAllRequest request, bool chat = false)
    {
        sales.TryRemove(player, out var previous);
        var id = request.Tab;
        var stash = CheckTab(player, id);
        Require(id.Type is not (StashRules.Map or StashRules.Unique), "Collection tabs cannot be sold.");
        var character = player.Character.Id ?? throw new Refusal("Character unavailable.");
        var catalog = Game.ItemsFor(player);
        int tab = id.Index;
        Sale sale;
        if (request.ConfirmationToken is not null)
        {
            Require(previous is not null && previous.Character == character && previous.Chat == chat &&
                previous.Tab == id && previous.Expires > Environment.TickCount64 &&
                (chat || previous.Token == request.ConfirmationToken), "Sale expired or changed. Preview it again.");
            sale = previous;
        }
        else
        {
            var revision = stash.Inventory(tab).Items.ToArray();
            var offered = Eligible(catalog, id.Type, revision);
            Require(offered.Length > 0, "No eligible items in this tab.");
            var quote = GameEvents.QuoteVendor(player, offered) ?? throw new Refusal("Vendor unavailable.");
            Require(string.IsNullOrEmpty(quote.Error), quote.Error ?? "Vendor refused the offer.");
            Require(quote.Rewards.Count > 0, "The vendor offered no rewards.");
            sale = new(character, id, stash.NameOf(tab), revision, offered, quote, Guid.NewGuid().ToString("N"),
                Environment.TickCount64 + StashQolProtocol.ConfirmationSeconds * 1000, chat);
            if (settings.VendorAllRequiresConfirmation)
            {
                sales[player] = sale;
                return new("vendor", "Confirm Vendor All",
                    $"Sell {offered.Length} items from '{sale.Name}' for {quote.Rewards.Count} reward stacks? " +
                    (chat ? $"Use /stashqol vendor {tab} confirm" : "Click Vendor All again") +
                    $" within {StashQolProtocol.ConfirmationSeconds}s.", "Warning", sale.Token, request.RequestId);
            }
        }

        var items = Game.ItemsOf(player);
        var offeredItems = sale.Offered;
        IReadOnlyList<Item> paid = [];
        PlayerInventories.Stacking? received = null;
        bool Hidden(Item item) => catalog.ByHash(item.TypeHash)?.Id == "Metadata/Items/MicrotransactionCurrency/HiddenItem1x1";
        Commit(player, () =>
        {
            var current = CheckTab(player, id);
            var live = current.Inventory(tab).Items;
            Require(ReferenceEquals(current, stash) && ReferenceEquals(items, Game.ItemsOf(player)) && sale.Character == player.Character.Id &&
                sale.Expires > Environment.TickCount64 && sale.Name == stash.NameOf(tab) &&
                sale.Revision.SequenceEqual(live) && offeredItems.SequenceEqual(Eligible(catalog, id.Type, live)),
                "Tab contents changed. Start a new sale.");
            var quote = sale.Quote;
            const string full = "Make room for the entire vendor reward.";
            Require(items.CanExchange([.. quote.Rewards.OrderBy(Hidden)], Game.ShapeOf), full);
            try { paid = GameEvents.RevealVendorRewards(player, quote.Rewards); }
            catch (InvalidOperationException ex) { throw new AbortTransactionException(ex.Message); }
            Require(paid.Count > 0 && paid.All(i => i.StackSize > 0 && !Hidden(i)), "Invalid vendor reward.");
            received = items.TryReceive(paid, Game.ShapeOf);
            Require(received is { Left: 0 }, full);
            foreach (var item in offeredItems)
                Require(stash.Take(tab, item.Id) == item, "Offered item changed.");
        });

        await GameEvents.RunVendorSaleCompleted(player, offeredItems, paid);
        await Game.SendTabChange(player, stash, tab, [.. offeredItems.Select(i => i.Id)], [], "stashqol vendor");
        // RemovedIds includes both Gone and the ids of stacks replaced in the final inventory.
        await Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(Main),
            items.NextRevision(Main), received!.RemovedIds, received.AddedItems), "stashqol rewards");
        return new("vendor", "Vendor All", $"Sold {offeredItems.Length} items from '{sale.Name}' for {paid.Count} stacks.",
            "Success", RequestId: request.RequestId);
    }

    public void Forget(Player player)
    {
        sales.TryRemove(player, out _);
        captures.TryRemove(player, out _);
    }

    public void Clear()
    {
        sales.Clear();
        captures.Clear();
    }
}
