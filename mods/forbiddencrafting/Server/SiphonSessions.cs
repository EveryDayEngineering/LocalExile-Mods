// Derived from Orb of Siphoning (siphon-orb 1.1.1) by mrnamwen, LocalExile-Mods commit cd5366c,
// mods/siphon-orb/Server/SiphonOrbMod.cs (use packets, choice in chat, picker flow). Licensed under the Apache License,
// Version 2.0. Modified by Gerden for Forbidden Crafting: shared sessions for its siphoning orbs, one save transaction,
// a choice checked against the item at the pick. See docs/SIPHON_ORIGIN.md.
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.ForbiddenCrafting;

/// <summary>
/// The siphoning orbs in the game (Orb of Siphoning, of Implicit Siphoning, of Unique Siphoning), as Siphon Orb 1.1.1 does its own: the use packets of both orbs are taken
/// (0x0071, and 0x0072 for a stash's currency stack), so the server never runs the client action they borrow. A choice
/// waits in chat (/fc pick N, /fc cancel) and ends on leaving the area or the game. A pick finds the orb and the item
/// again and checks the chosen implicit is still there as it was; the orb, the item and the Charged Orb then change in
/// one save transaction. Nothing is spent until a pick succeeds.
/// </summary>
public sealed class SiphonSessions(Func<ForbiddenCraftingMod.Choices> choices, Action<string> log)
{
    /// <summary>Which orb: each has its own rules; the sessions, the window, the chat and the transaction are shared.</summary>
    public enum Kind { Implicit, Unique, Standard }

    sealed record Pending(string Token, Kind Kind, bool Imbue, uint CurrencyInventory, uint CurrencyId, uint TargetInventory, uint TargetId, Item Orb, Item Target, List<Siphoning.Option> Options);
    sealed class Slot { public Pending? Current; }

    readonly ConditionalWeakTable<Player, Slot> _pending = new();


    /// <summary>The picker window's messages; null until the mod has set it up.</summary>
    public PickerBridge? Bridge { get; set; }

    static string NextToken() => Guid.NewGuid().ToString("N");

    /// <summary>The outcome of a choice: in chat, and to the picker window when one is open.</summary>
    async Task Done(Player player, string? token, bool ok, string text, bool close = true)
    {
        await Tell(player, text);
        if (token is not null && Bridge is { } bridge && bridge.IsPluginReady(player))
            await bridge.SendResultAsync(player, new FcPickerResult(token, ok, text, close));
    }

    /// <summary>Offers a choice: the window (when the client has it) and the chat's numbered list, always.</summary>
    async Task Offer(Player player, Pending pending, Inventory.Location target, string title, string prompt, string? stored)
    {
        Set(player, pending);
        await Tell(player, $"{title}: {prompt} " + List(pending.Options) + " Type /fc pick <number> or /fc cancel" +
            (Bridge?.IsPluginReady(player) == true ? " (or choose in the window)." : "."));
        if (Bridge is not { } bridge || !bridge.IsPluginReady(player)) return;
        var type = Game.ItemsFor(player).ByHash(target.Item.TypeHash);
        string baseName = type?.Name ?? "Item";
        var mode = pending.Kind switch
        {
            Kind.Unique => pending.Imbue ? FcPickerMode.UniqueReplace : FcPickerMode.UniqueSiphon,
            Kind.Standard => pending.Imbue ? FcPickerMode.StandardReplace : FcPickerMode.StandardSiphon,
            _ => pending.Imbue ? FcPickerMode.Replace : FcPickerMode.Siphon,
        };
        await bridge.SendOpenPickerAsync(player, new FcOpenPicker(pending.Token, mode,
            ModText.ItemName(target.Item, baseName, Game.ItemsFor(player).Mods, Game.RollsFor(player)), baseName, target.Item.Rarity.ToString(), stored,
            [.. pending.Options.Take(FcProtocol.MaxPickerRows).Select((o, i) => new FcPickerOption(i, o.Text, o.Disabled is null, o.Disabled))], prompt));
    }

    /// <summary>The window's choice: row <paramref name="index"/> of the waiting choice, when its token is the one waiting.</summary>
    public async Task PickFromWindow(Player player, string token, int index)
    {
        if (Get(player) is not { } pending || pending.Token != token)
        {
            if (Bridge is { } bridge) await bridge.SendResultAsync(player, new FcPickerResult(token, false, "This choice has expired. Use the orb again."));
            return;
        }
        await Pick(player, index + 1);
    }

    public async Task CancelFromWindow(Player player, string token)
    {
        if (Get(player) is { } pending && pending.Token == token) { Clear(player); await Tell(player, "Forbidden Crafting: cancelled; nothing was spent."); }
    }

    Pending? Get(Player p) => _pending.TryGetValue(p, out var s) ? s.Current : null;
    void Set(Player p, Pending? v) => _pending.GetOrCreateValue(p).Current = v;
    public void Clear(Player p) { if (_pending.TryGetValue(p, out var s)) s.Current = null; }

    /// <summary>The player leaves the area or the game: the choice ends, and an open window is closed while it still exists.</summary>
    public async Task OnLeaving(Player p)
    {
        var pending = Get(p);
        Clear(p);
        if (pending is not null && !p.Closed && Bridge is { } bridge && bridge.IsPluginReady(p))
            await bridge.SendCloseOnLeavingAsync(p, pending.Token);
    }

    static Task Tell(Player p, string text) => p.Closed ? Task.CompletedTask : Program.PlayerOf(p).Tell(text);

    Siphoning.Rules Rules => ForbiddenCraftingMod.SiphoningRules(choices());
    UniqueSiphoning.Rules UniqueRules => ForbiddenCraftingMod.UniqueSiphoningRules(choices());
    StandardSiphoning.Rules StandardRules => ForbiddenCraftingMod.StandardSiphoningRules(choices());

    static Kind KindOf(uint hash) =>
        hash == Currencies.UniqueSiphoning.TypeHash || hash == Currencies.ChargedUniqueSiphoning.TypeHash ? Kind.Unique
        : hash == Currencies.Siphon.TypeHash || hash == Currencies.ChargedSiphon.TypeHash ? Kind.Standard
        : Kind.Implicit;

    static (Currency Orb, Currency Charged) CurrenciesOf(Kind kind) => kind switch
    {
        Kind.Unique => (Currencies.UniqueSiphoning, Currencies.ChargedUniqueSiphoning),
        Kind.Standard => (Currencies.Siphon, Currencies.ChargedSiphon),
        _ => (Currencies.ImplicitSiphoning, Currencies.ChargedImplicitSiphoning),
    };

    bool IsEnabled(Kind kind) => kind switch
    {
        Kind.Unique => choices().EnableUniqueSiphoning,
        Kind.Standard => choices().EnableSiphon,
        _ => choices().EnableImplicitSiphoning,
    };

    Siphoning.StealPlan PlanSteal(Kind kind, Player player, Item item)
    {
        var catalog = Game.ItemsFor(player);
        return kind switch
        {
            Kind.Unique => UniqueSiphoning.PlanSteal(item, catalog, UniqueRules),
            Kind.Standard => StandardSiphoning.PlanSteal(item, catalog),
            _ => Siphoning.PlanSteal(item, catalog, Game.UniquesFor(player), Awakening.Pool(catalog, Game.UniquesFor(player), Game.DropsFor(player)), Rules),
        };
    }

    Siphoning.ImplantPlan PlanImplant(Kind kind, Player player, Item item, ItemMod stored)
    {
        var catalog = Game.ItemsFor(player);
        return kind switch
        {
            Kind.Unique => UniqueSiphoning.PlanImplant(item, stored, catalog, Game.UniquesFor(player), UniqueRules),
            Kind.Standard => StandardSiphoning.PlanImplant(item, stored, catalog, StandardRules),
            _ => Siphoning.PlanImplant(item, stored, catalog, Game.UniquesFor(player), Awakening.Pool(catalog, Game.UniquesFor(player), Game.DropsFor(player)), Rules),
        };
    }

    static Siphoning.Option? Current(Kind kind, Item item, Siphoning.Option chosen, ItemCatalog catalog) => kind switch
    {
        Kind.Unique => UniqueSiphoning.Current(item, chosen, catalog),
        Kind.Standard => StandardSiphoning.Current(item, chosen, catalog),
        _ => Siphoning.Current(item, chosen, catalog),
    };

    public async Task<bool> OnUseItemOn(Player player, byte[] message)
    {
        if (message.Length < InstanceItems.UseItemOnLength) return false;
        var use = InstanceItems.ReadUseItemOn(message);
        if (Inventory.Locate(Game.ItemsOf(player), Game.StashOf(player), use.InventoryId, use.ItemId) is not { } currency) return false;
        if (!IsOurs(currency.Item.TypeHash)) return false;
        await Guarded(player, () => Use(player, currency.Item.TypeHash, use.InventoryId, use.ItemId, use.TargetInventoryId, use.TargetId));
        return true;
    }

    public async Task<bool> OnUseItemTypeOn(Player player, byte[] message)
    {
        if (message.Length < InstanceItems.UseItemTypeOnLength) return false;
        var use = InstanceItems.ReadUseItemTypeOn(message);
        if (!IsOurs(use.TypeHash)) return false;
        await Guarded(player, async () =>
        {
            if (Inventory.LocateStack(Game.ItemsOf(player), Inventory.CanUseStash(player) ? Game.StashOf(player) : null, use.TypeHash) is { } stack)
                await Use(player, use.TypeHash, stack.InventoryId, stack.ItemId, use.TargetInventoryId, use.TargetId);
        });
        return true;
    }

    static bool IsOurs(uint hash) => hash == Currencies.ImplicitSiphoning.TypeHash || hash == Currencies.ChargedImplicitSiphoning.TypeHash
        || hash == Currencies.UniqueSiphoning.TypeHash || hash == Currencies.ChargedUniqueSiphoning.TypeHash
        || hash == Currencies.Siphon.TypeHash || hash == Currencies.ChargedSiphon.TypeHash;

    async Task Guarded(Player player, Func<Task> run)
    {
        try { await run(); }
        catch (Exception e)
        {
            Clear(player);
            log($"Forbidden Crafting siphoning failed: {e}");
            await Tell(player, "Forbidden Crafting: craft interrupted. Check your inventory before retrying.");
        }
    }

    async Task Use(Player player, uint typeHash, uint curInv, uint curId, uint tgtInv, uint tgtId)
    {
        var kind = KindOf(typeHash);
        bool imbue = typeHash == CurrenciesOf(kind).Charged.TypeHash;
        string name = Currencies.Of(typeHash)!.Name;
        Clear(player);
        if (!IsEnabled(kind)) { await Tell(player, $"{name} is turned off. Nothing was spent."); return; }
        var items = Game.ItemsOf(player);
        var stash = Game.StashOf(player);
        var catalog = Game.ItemsFor(player);
        if (Inventory.Locate(items, stash, tgtInv, tgtId) is not { } target) { await Tell(player, $"{name}: the item could not be found."); return; }
        if (Inventory.Locate(items, stash, curInv, curId) is not { } orb || orb.Item.TypeHash != typeHash
            || !Inventory.Accessible(player, items, stash, orb) || !Inventory.Accessible(player, items, stash, target))
        { await Tell(player, $"{name}: use accessible inventory items or an open private stash tab."); return; }
        if (target.IsWorn) { await Tell(player, $"{name}: take the item off first. Nothing was spent."); return; }
        if (target.ItemId == curId && target.InventoryId == curInv) return;

        if (!imbue)
        {
            var plan = PlanSteal(kind, player, target.Item);
            if (plan.Refusal is { } why) { await Tell(player, $"{name}: {why}. Nothing was spent."); return; }
            string prompt = kind switch
            {
                Kind.Unique => "which unique modifier goes into the Charged Orb? (it leaves the item)",
                Kind.Standard => "which modifier goes into the Charged Orb? (it leaves the item)",
                _ => "which implicit goes into the Charged Orb?",
            };
            await Offer(player, new Pending(NextToken(), kind, false, curInv, curId, tgtInv, tgtId, orb.Item, target.Item, plan.Options), target, name, prompt, null);
            return;
        }

        if (Siphoning.Stored(orb.Item) is not { } stored)
        { await Tell(player, $"{name}: this orb holds no modifier."); return; }
        var implant = PlanImplant(kind, player, target.Item, stored);
        if (implant.Refusal is { } refusal) { await Tell(player, $"{name}: {refusal}. Nothing was spent."); return; }
        if (implant.Warning is { } warning) await Tell(player, $"{name}: warning, {warning}.");
        if (!implant.MustReplace) { await CommitImbue(player, null, kind, curInv, curId, tgtInv, tgtId, null); return; }
        string ask = kind switch
        {
            Kind.Unique => "which unique modifier should the stored one replace?",
            Kind.Standard => "which modifier should the stored one replace?",
            _ => "the item is at its limit; which implicit should the stored modifier replace?",
        };
        await Offer(player, new Pending(NextToken(), kind, true, curInv, curId, tgtInv, tgtId, orb.Item, target.Item, implant.Choices), target, name, ask, ModText.Of(stored, catalog.Mods));
    }

    static string List(List<Siphoning.Option> options) =>
        string.Join(" ", options.Select((o, i) => $"({i + 1}) {o.Text}" + (o.Disabled is { } why ? $" (locked: {why})." : ".")));

    public async Task Pick(Player player, int number)
    {
        if (Get(player) is not { } pending) { await Tell(player, "Forbidden Crafting: there is no choice waiting. Use the orb again."); return; }
        if (number < 1 || number > pending.Options.Count) { await Tell(player, $"Forbidden Crafting: pick 1 to {pending.Options.Count}."); return; }
        var items = Game.ItemsOf(player);
        var stash = Game.StashOf(player);
        if (Inventory.Locate(items, stash, pending.CurrencyInventory, pending.CurrencyId)?.Item != pending.Orb
            || Inventory.Locate(items, stash, pending.TargetInventory, pending.TargetId)?.Item != pending.Target)
        {
            Clear(player);
            await Done(player, pending.Token, false, "The orb or item changed. Use the orb again.");
            return;
        }
        var chosen = pending.Options[number - 1];
        // A locked row (Orb of Siphoning) stays a choice to make: the session and the window stay open.
        if (chosen.Disabled is { } locked) { await Done(player, pending.Token, false, $"Forbidden Crafting: that one cannot be chosen: {locked}.", close: false); return; }
        Clear(player);
        await Guarded(player, () => pending.Imbue
            ? CommitImbue(player, pending.Token, pending.Kind, pending.CurrencyInventory, pending.CurrencyId, pending.TargetInventory, pending.TargetId, chosen)
            : CommitSteal(player, pending.Token, pending.Kind, pending.CurrencyInventory, pending.CurrencyId, pending.TargetInventory, pending.TargetId, chosen));
    }

    public async Task Cancel(Player player)
    {
        var had = Get(player);
        Clear(player);
        if (had is not null && Bridge is { } bridge && bridge.IsPluginReady(player))
            await bridge.SendResultAsync(player, new FcPickerResult(had.Token, false, "Cancelled; nothing was spent."));
        await Tell(player, had is not null ? "Forbidden Crafting: cancelled; nothing was spent." : "Forbidden Crafting: there is no choice waiting.");
    }

    async Task CommitSteal(Player player, string? token, Kind kind, uint curInv, uint curId, uint tgtInv, uint tgtId, Siphoning.Option chosen)
    {
        var (orbCurrency, chargedCurrency) = CurrenciesOf(kind);
        string Name = orbCurrency.Name;
        var items = Game.ItemsOf(player);
        var stash = Game.StashOf(player);
        var catalog = Game.ItemsFor(player);
        var orb = Inventory.Locate(items, stash, curInv, curId);
        var target = Inventory.Locate(items, stash, tgtInv, tgtId);
        if (orb is null || orb.Item.TypeHash != orbCurrency.TypeHash || orb.Item.StackSize < 1)
        { await Done(player, token, false, $"{Name}: the orb is no longer there. Nothing was spent."); return; }
        if (target is null || target.IsWorn || !Inventory.Accessible(player, items, stash, orb)
            || !Inventory.Accessible(player, items, stash, target)) { await Done(player, token, false, $"{Name}: the item is no longer there. Nothing was spent."); return; }
        // The item as it is now must still offer this modifier (it may have changed since the choice).
        var plan = PlanSteal(kind, player, target.Item);
        var current = Current(kind, target.Item, chosen, catalog);
        if (current is not { } now || !plan.Options.Any(o => o.Index == now.Index && o.Disabled is null))
        { await Done(player, token, false, $"{Name}: the item changed; use the orb again. Nothing was spent."); return; }
        if (catalog.ByHash(chargedCurrency.TypeHash) is not { Supported: true } chargedType || chargedType.Id != chargedCurrency.Id)
        { await Done(player, token, false, $"{Name}: the Charged Orb is not registered."); return; }
        bool orbFrees = orb.Tab is null && orb.Row == PlayerInventories.MainInventory && orb.Item.StackSize <= 1;
        if (!orbFrees && items.FreeCell(PlayerInventories.MainInventory, 1, 1, i => Inventory.ShapeOf(catalog, i)) is null)
        { await Done(player, token, false, $"{Name}: the inventory needs a free cell for the Charged Orb. Nothing was spent."); return; }

        var without = Siphoning.Without(target.Item, now);
        var charged = Siphoning.Charged(chargedType, now);
        _ = without.Payload();
        _ = charged.Payload();
        InventoryItem? orbLeft = null, changed = null, added = null;
        bool ok = false;
        Inventory.RunAtomically(() =>
        {
            if (Inventory.Locate(items, stash, curInv, curId) != orb || Inventory.Locate(items, stash, tgtInv, tgtId) != target) return;
            var (consumed, left) = Inventory.ConsumeOne(items, stash, orb);
            if (!consumed) return;
            if (Inventory.Change(items, stash, target, without) is not { } c) throw new InvalidOperationException("the item could not be changed");
            if (items.FreeCell(PlayerInventories.MainInventory, 1, 1, i => Inventory.ShapeOf(catalog, i)) is not { } cell)
                throw new InvalidOperationException("no free cell for the Charged Orb");
            added = items.Add(PlayerInventories.MainInventory, cell.X, cell.Y, charged);
            orbLeft = left; changed = c; ok = true;
        });
        if (!ok || changed is null || added is null) { await Done(player, token, false, $"{Name}: the orb or the item moved; nothing was spent."); return; }
        await Inventory.SendDiffs(player, items, stash,
        [
            (orb.Tab, orb.Row, [orb.ItemId], orbLeft is not null ? [orbLeft] : []),
            (target.Tab, target.Row, [target.ItemId], [changed]),
            (null, PlayerInventories.MainInventory, [], [added]),
        ], "forbiddencrafting siphon");
        await Program.Send(player, InstanceItems.ItemUsed(orb.Item.TypeHash, curInv, curId), "0x0263 forbiddencrafting siphon used");
        log($"{Name}: siphoned \"{now.Text}\" into a Charged Orb");
        await Done(player, token, true, $"{Name}: siphoned \"{now.Text}\" into a {chargedCurrency.Name}.");
    }

    async Task CommitImbue(Player player, string? token, Kind kind, uint curInv, uint curId, uint tgtInv, uint tgtId, Siphoning.Option? replace)
    {
        var chargedCurrency = CurrenciesOf(kind).Charged;
        string Name = chargedCurrency.Name;
        var items = Game.ItemsOf(player);
        var stash = Game.StashOf(player);
        var catalog = Game.ItemsFor(player);
        var orb = Inventory.Locate(items, stash, curInv, curId);
        var target = Inventory.Locate(items, stash, tgtInv, tgtId);
        if (orb is null || orb.Item.StackSize != 1 || orb.Item.TypeHash != chargedCurrency.TypeHash || Siphoning.Stored(orb.Item) is not { } stored)
        { await Done(player, token, false, $"{Name}: the orb is no longer there. Nothing was spent."); return; }
        if (target is null || target.IsWorn || !Inventory.Accessible(player, items, stash, orb)
            || !Inventory.Accessible(player, items, stash, target)) { await Done(player, token, false, $"{Name}: the item is no longer there. Nothing was spent."); return; }
        var plan = PlanImplant(kind, player, target.Item, stored);
        if (plan.Refusal is { } why) { await Done(player, token, false, $"{Name}: {why}. Nothing was spent."); return; }
        Siphoning.Option? now = null;
        if (plan.MustReplace)
        {
            now = replace is null ? null : Current(kind, target.Item, replace, catalog);
            if (now is null || !plan.Choices.Any(o => o.Index == now.Index && o.Disabled is null))
            { await Done(player, token, false, $"{Name}: the item changed; use the orb again. Nothing was spent."); return; }
        }
        var implanted = kind switch
        {
            Kind.Unique => UniqueSiphoning.Implant(target.Item, stored, now),
            Kind.Standard => StandardSiphoning.Implant(target.Item, stored, now!, catalog, StandardRules, Random.Shared),
            _ => Siphoning.Implant(target.Item, stored, now),
        };
        _ = implanted.Payload();
        InventoryItem? orbLeft = null, changed = null;
        bool ok = false;
        Inventory.RunAtomically(() =>
        {
            if (Inventory.Locate(items, stash, curInv, curId) != orb || Inventory.Locate(items, stash, tgtInv, tgtId) != target) return;
            var (consumed, left) = Inventory.ConsumeOne(items, stash, orb);
            if (!consumed) return;
            if (Inventory.Change(items, stash, target, implanted) is not { } c) throw new InvalidOperationException("the item could not be changed");
            orbLeft = left; changed = c; ok = true;
        });
        if (!ok || changed is null) { await Done(player, token, false, $"{Name}: the orb or the item moved; nothing was spent."); return; }
        await Inventory.SendDiffs(player, items, stash,
        [
            (orb.Tab, orb.Row, [orb.ItemId], orbLeft is not null ? [orbLeft] : []),
            (target.Tab, target.Row, [target.ItemId], [changed]),
        ], "forbiddencrafting implant");
        await Program.Send(player, InstanceItems.ItemUsed(orb.Item.TypeHash, curInv, curId), "0x0263 forbiddencrafting charged used");
        string text = ModText.Of(stored, catalog.Mods);
        log($"{Name}: implanted \"{text}\"" + (now is null ? "" : $" replacing \"{now.Text}\""));
        await Done(player, token, true, $"{Name}: implanted \"{text}\"" + (now is null ? "." : $", replacing \"{now.Text}\"."));
    }
}
