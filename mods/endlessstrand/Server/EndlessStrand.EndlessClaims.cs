using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public sealed partial class EndlessStrandMod
{
    const string EndlessRewardsTab = "Endless Rewards";

    // Read pre-release snapshots only until this character has its own committed record.
    HashSet<string> ClaimsOf(Player player, string? receipt)
    {
        string? value = ReadSlot(player, "claims", receipt);
        if (value is null)
        {
            string path = Path.Combine(Path.GetDirectoryName(_savePath)!, "endlessstrand.claims.txt");
            string prefix = CharacterKey(player) + "|";
            try { value = File.ReadLines(path).SingleOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..]; }
            catch (FileNotFoundException) { }
        }
        var claims = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(value))
            foreach (string name in value.Split(';'))
                if (!EndlessUnlocks.Any(u => u.Name == name) || !claims.Add(name))
                    throw new InvalidDataException("Invalid Endless claim");
        return claims;
    }

    string EndlessClaimsJson(Player player)
    {
        try { return Saves.Atomically(() => "[" + string.Join(",", ClaimsOf(player, Receipt(player, "claims")).Select(J)) + "]"); }
        catch (Exception e)
        {
            _mod.Log($"endlessstrand: claims unavailable: {e.Message}");
            return "[" + string.Join(",", EndlessUnlocks.Select(u => J(u.Name))) + "]";
        }
    }

    async Task EndlessUnclaimDev(Player player)
    {
        Saves.Atomically(() => CommitSlot(player, "claims", Receipt(player, "claims"), ""));
        await Say(player, "Endless reward claims cleared (dev).", "Endless");
        await PushState(player);
    }

    sealed record ClaimDelivery(int Tab, bool NewTab, uint[] Removed, InventoryItem[] Updated);

    // AccountStash.AddTabs always appends a numbered suffix.
    static bool RewardTab(string name) => name == EndlessRewardsTab
        || name.StartsWith(EndlessRewardsTab + " ", StringComparison.Ordinal)
            && int.TryParse(name.AsSpan(EndlessRewardsTab.Length + 1), out int n) && n > 0;

    static ClaimDelivery DeliverClaim(Player player, Item item)
    {
        var items = Game.ItemsOf(player);
        const byte row = PlayerInventories.MainInventory;
        if (items.Fits(row, item, Game.ShapeOf))
        {
            var inv = items.AddStacked(row, item, Game.ShapeOf);
            if (!inv.Any || inv.Left != 0) throw new InvalidOperationException("Inventory changed during claim");
            return new(-1, false, [.. inv.RemovedIds], [.. inv.AddedItems]);
        }

        var stash = Game.PersonalStashOf(player);
        for (int t = 0; t <= stash.Count; t++)
        {
            bool made = t == stash.Count;
            if (made) t = stash.AddTabs(GearTabType, 1, EndlessRewardsTab, 0x8a, 0x5c, 0xd4)[0];
            else if (!ForgeTab(stash, t) || stash.TabType(t) != GearTabType || !RewardTab(stash.NameOf(t))) continue;
            var put = stash.AddStacked(t, item, Game.ShapeOf, out _);
            if (put is { Any: true, Left: 0 })
                return new(t, made, [.. put.Changed.Select(i => i.Id)], [.. put.Changed, .. put.Added]);
            if (made || put is { Any: true }) break;
        }
        throw new InvalidOperationException("No room in the rewards tab");
    }

    ClaimDelivery? ClaimOnce(Player player, (string Name, int Zone) reward, Func<ClaimDelivery> deliver) =>
        Saves.Atomically(() =>
        {
            if (EndlessBestOf(CharacterKey(player)) < reward.Zone) return null;
            string? previous = Receipt(player, "claims");
            var claims = ClaimsOf(player, previous);
            if (!claims.Add(reward.Name)) return null;
            var result = deliver();
            CommitSlot(player, "claims", previous, string.Join(";", claims));
            return result;
        });

    async Task EndlessClaimFromTracker(Player player, string want)
    {
        var u = EndlessUnlocks.FirstOrDefault(x => x.Name == want);
        if (u.Name is null || !Game.OwnHideout(player) || InEndless(player)) return;
        ClaimDelivery? delivery;
        try
        {
            delivery = ClaimOnce(player, u, () =>
            {
                var item = Game.UniquesFor(player).Create(u.Name, Random.Shared)
                    ?? throw new InvalidOperationException("Reward unavailable");
                return DeliverClaim(player, item);
            });
        }
        catch (Exception e)
        {
            _mod.Log($"endlessstrand {Name(player)}: claim failed: {e.Message}");
            await Say(player, "Could not deliver the reward. Check your inventory space and try again.", "Endless", "Warning");
            return;
        }
        // No network operation can roll back a delivered reward or reopen its claim.
        if (delivery is null) { await PushState(player); return; }
        var (tab, made, removed, updated) = delivery;
        if (tab < 0)
        {
            const byte row = PlayerInventories.MainInventory;
            await Program.PlayerOf(player).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(row),
                Game.ItemsOf(player).NextRevision(row), removed, updated), $"endless claim {u.Name}");
        }
        else if (!made) await Game.SendTabChange(player, Game.PersonalStashOf(player), tab, removed, updated, "Endless reward");
        string where = tab < 0 ? "your inventory" : made ? "a new Endless Rewards tab (visible on re-entry)" : "your Endless Rewards tab";
        await Say(player, $"{u.Name} claimed in {where}.", "Endless", "Success");
        await PushState(player);
        if (made && !player.Closed && !player.LeavingArea && player.PendingTransfer is null && !_stopping.IsCancellationRequested)
            await Game.WarpToHideout(player, "Endless Strand: new Endless Rewards tab");
    }
}
