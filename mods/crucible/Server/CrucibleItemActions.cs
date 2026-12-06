using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Crucible;

/// <summary>
/// Handles item-level Crucible actions:
/// - C→S <c>0x0116</c> Orb of Scouring unallocation of the deepest allocated weapon passive node.
/// - <see cref="GameEvents.CurrencyUse"/> for <c>Magmatic Ore</c> (<c>add_weapon_passive_tree_experience</c>),
///   supporting both normal crafting and Hinekora's Lock foresight previews.
/// - <see cref="GameEvents.CurrencyCrafted"/> to preserve <c>crucible.tree</c> across reforges (e.g. Ancient Orb)
///   that rebuild an eligible item from scratch.
/// - <see cref="GameEvents.VendorRecipe"/> for Crucible <c>SellBonus</c> vendor rewards.
/// </summary>
public static class CrucibleItemActions
{
    /// <summary>Handles C→S <c>0x0116</c> (Orb of Scouring unallocation of a weapon passive tree node).</summary>
    public static async Task<bool> HandleUnallocate(Player player, byte[] bytes)
    {
        var req = CrucibleProtocol.ReadWeaponPassiveUnallocate(bytes);
        string remote = player.Connection.Remote;
        var items = ItemsOf(player);
        var stash = StashOf(player);

        if (!TryLocateItem(items, stash, req.CurrencyInventoryId, req.CurrencyItemId, out var curTab, out var curRow, out var curItem)
            || !TryLocateItem(items, stash, req.TargetInventoryId, req.TargetItemId, out var tgtTab, out var tgtRow, out var tgtItem))
        {
            Console.WriteLine($"[crucible] {remote} <= 0x0116 unallocate ({req.Column},{req.Row}): currency or target item not found");
            return true;
        }

        var catalog = ItemsFor(player);
        var currencyType = catalog.ByHash(curItem.Item.TypeHash);
        if (currencyType?.Id != CurrencyEffects.OrbOfScouring)
        {
            Console.WriteLine($"[crucible] {remote} <= 0x0116 unallocate: currency is {currencyType?.Id ?? "?"}, expected Orb of Scouring");
            return true;
        }

        var updated = CrucibleTreeEngine.UnallocateWithScouring(tgtItem.Item, catalog.Mods, (int)req.Column, (int)req.Row);
        if (updated is null)
        {
            Console.WriteLine($"[crucible] {remote} <= 0x0116 unallocate ({req.Column},{req.Row}) on item {tgtItem.Id}: refused (not deepest allocated node)");
            return true;
        }

        if (ItemMoves.Use(items, stash,
            new(curTab, curRow, curItem.Id),
            new(tgtTab, tgtRow, tgtItem.Id),
            updated,
            held: null) is not var (leftCurrency, changedTarget, _)
            || changedTarget is null)
            return true;

        async Task SendPlace(int? tab, byte row, List<uint> gone, List<InventoryItem> now, string what)
        {
            if (tab is int t)
                await SendTabChange(player, stash, t, gone, now, $"0x00bf stash tab {t}: {what}");
            else
                await Send(player,
                    InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), gone, now),
                    $"0x00bf inventory {PlayerInventories.InventoryId(row)}: {what}");
        }

        List<InventoryItem> currencyNow = leftCurrency is { } l ? [l] : [];
        if (curTab == tgtTab && (curTab is not null || curRow == tgtRow))
        {
            await SendPlace(tgtTab, tgtRow, [curItem.Id, tgtItem.Id], [.. currencyNow, changedTarget],
                $"Crucible node ({req.Column},{req.Row}) unallocated with Orb of Scouring");
        }
        else
        {
            await SendPlace(curTab, curRow, [curItem.Id], currencyNow, "Orb of Scouring consumed (Crucible unallocate)");
            await SendPlace(tgtTab, tgtRow, [tgtItem.Id], [changedTarget],
                $"Crucible node ({req.Column},{req.Row}) unallocated");
        }

        if (tgtTab is null && IsEquipmentRow(tgtRow))
        {
            player.MarkStatsDirty(StatInput.Items);
            await WorldOf(player).RefreshStats();
        }

        Console.WriteLine($"[crucible] {CharacterName(player)} unallocated node ({req.Column},{req.Row}) on item {tgtItem.Id} with Orb of Scouring");
        return true;
    }

    /// <summary><see cref="GameEvents.CurrencyUse"/> handler for <c>Magmatic Ore</c>.</summary>
    public static Task OnCurrencyUse(CurrencyUseContext ctx)
    {
        var catalog = ItemsFor(ctx.Player);
        if (catalog.ByHash(ctx.Currency.TypeHash) is not { } currencyType
            || !currencyType.Id.Equals(CrucibleTables.MagmaticOreId, StringComparison.OrdinalIgnoreCase))
            return Task.CompletedTask;

        if (catalog.ByHash(ctx.Target.TypeHash) is not { } targetType)
        {
            ctx.Refusal = "Cannot apply Magmatic Ore to this item.";
            return Task.CompletedTask;
        }

        uint storedXp = (uint)Math.Max(0, ctx.Currency.GemExperience);
        bool hardMode = LeagueFor(ctx.Player).HardMode;
        if (CrucibleTreeEngine.ApplyMagmaticOre(ctx.Target, targetType, catalog.Mods, ctx.Random, storedXp, hardMode) is { } applied)
            ctx.Result = applied;
        else
            ctx.Refusal = "Cannot apply Magmatic Ore to this item.";

        return Task.CompletedTask;
    }

    /// <summary><see cref="GameEvents.CurrencyCrafted"/> handler: preserves <c>crucible.tree</c> if a currency
    /// reforge (such as Ancient Orb via <c>UniqueCatalog.Reforge</c>) rebuilt the target item without copying
    /// <see cref="Item.ContentData"/> and the resulting item can still carry a Crucible tree.</summary>
    public static void OnCurrencyCrafted(CurrencyCraftedContext ctx)
    {
        if (ctx.Before.ContentData is not { } beforeData
            || !beforeData.TryGetValue(CrucibleTreeStorage.ContentKey, out string? rawTree))
            return;

        if (ctx.Result.ContentData is { } afterData && afterData.ContainsKey(CrucibleTreeStorage.ContentKey))
            return;

        var catalog = ItemsFor(ctx.Player);
        if (catalog.ByHash(ctx.Result.TypeHash) is not { } resultType
            || !CrucibleTreeEngine.CanHaveTree(ctx.Result, resultType, catalog.Mods))
            return;

        var merged = ctx.Result.ContentData is { Count: > 0 } existing
            ? new Dictionary<string, string>(existing, StringComparer.Ordinal)
            : new Dictionary<string, string>(1, StringComparer.Ordinal);
        merged[CrucibleTreeStorage.ContentKey] = rawTree;
        ctx.Result = ctx.Result with { ContentData = merged };
    }

    /// <summary><see cref="GameEvents.VendorRecipe"/> handler for Crucible <c>SellBonus</c> weapon passive nodes.
    /// Does not consume the offered weapon, so normal vendor sale rewards are still granted alongside.</summary>
    public static void OnVendorRecipe(VendorRecipeContext ctx)
    {
        if (LeagueFor(ctx.Player).Rules.VendorRewardMultiplier is not null) return;

        var uniques = UniquesFor(ctx.Player);
        List<Item>? allRewards = null;

        foreach (var offered in ctx.Offered)
        {
            if (ctx.Remaining(offered.Id) <= 0 || !offered.Item.Identified) continue;
            if (CrucibleTreeStorage.ResolveExtraMods(offered.Item) is not { Count: > 0 } allocated) continue;

            var rewards = CrucibleSellRewards.Evaluate(
                allocated, ctx.Catalog.ByHash(offered.Item.TypeHash), ctx.Catalog, uniques, ctx.Random);
            if (rewards.Count == 0) continue;
            (allRewards ??= []).AddRange(rewards);
        }

        if (allRewards is { Count: > 0 })
            ctx.AddRewards(allRewards, "Crucible Sell Bonus");
    }

    /// <summary>Locates an item by <c>(inventoryId, itemId)</c> across player inventories and stash tabs.</summary>
    public static bool TryLocateItem(
        PlayerInventories items,
        AccountStash stash,
        uint inventoryId,
        uint itemId,
        out int? stashTab,
        out byte row,
        out InventoryItem found)
    {
        stashTab = stash.TabOf(inventoryId);
        row = 0;
        found = null!;
        if (stashTab is int tab)
        {
            var match = stash.Inventory(tab).Items.FirstOrDefault(i => i.Id == itemId);
            if (match is null) return false;
            found = match;
            return true;
        }

        if (PlayerInventories.Row(inventoryId) is byte directRow
            && items.Items(directRow).FirstOrDefault(i => i.Id == itemId) is { } direct)
        {
            row = directRow;
            found = direct;
            return true;
        }
        return false;
    }

    public static bool IsEquipmentRow(byte row) =>
        row is PlayerInventories.Weapon1 or PlayerInventories.Offhand1
            or PlayerInventories.Weapon2 or PlayerInventories.Offhand2
            or PlayerInventories.Helmet or PlayerInventories.BodyArmour;
}
