using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.ForbiddenCrafting;

/// <summary>
/// Forbidden Crafting: crafting currencies built on Exciting Items' effects, Siphon Orb's transfer, the Necropolis
/// league's haunted modifiers, the Settlers league's runesmithing enchantments and the Scourge league's beneficial modifiers.
/// The items are registered whatever the settings, so ones already owned stay valid when a currency
/// is turned off; the settings decide only whether it drops and works.
/// </summary>
public sealed class ForbiddenCraftingMod : IMod
{
    public sealed record Choices(
        bool EnableEmpowerment, double EmpowermentDropChance, int EmpowermentMinAreaLevel,
        bool EnableAwakening, double AwakeningDropChance, int AwakeningMinAreaLevel,
        bool EnableImplicitSiphoning, double ImplicitSiphoningDropChance, int ImplicitSiphoningMinAreaLevel,
        int[] EmpowermentPercent, int EmpowermentMaxPerItem, bool EmpowermentReroll, string[] EmpowermentRarities,
        string AwakeningMode, bool AwakeningRarityWeights, int AwakeningMaxImplicits, string AwakeningAtLimit, string[] AwakeningRarities, string[] AwakeningItems,
        int ImplicitSiphoningMaxImplicits, bool ImplicitSiphoningCoreImplicits,
        bool EnableNecropolis, double NecropolisDropChance, int NecropolisMinAreaLevel, string[] NecropolisExcluded,
        bool EnableRune, double RuneDropChance, int RuneMinAreaLevel, string RuneMode, string[] RuneExcluded,
        bool EnableLabyrinth, double LabyrinthDropChance, int LabyrinthMinAreaLevel, string[] LabyrinthExcluded,
        bool EnableScourge, double ScourgeDropChance, int ScourgeMinAreaLevel, string ScourgeMode, int ScourgeMaxMods, string ScourgeAtLimit,
        string[] ScourgeExcluded, bool EmpowermentScourge,
        bool EnableUniqueSiphoning, double UniqueSiphoningDropChance, int UniqueSiphoningMinAreaLevel, string UniqueSiphoningMode,
        int UniqueSiphoningMaxMods, string UniqueSiphoningAtLimit, string[] UniqueSiphoningExcluded, string[] UniqueSiphoningItems,
        bool EnableSiphon = true, bool SiphonDrops = true, double SiphonDropWeight = 25, int SiphonMinAreaLevel = 45, int SiphonMaxAreaLevel = 0,
        string[]? SiphonSources = null, string[]? SiphonMonsterRarity = null, bool SiphonCrossSlot = true, bool SiphonExactValues = true,
        bool AllowGiveCommand = false, bool EmpowermentReselect = false);

    public void Load(IModContext mod)
    {
        string id = mod.Manifest.Id;
        var choices = mod.Settings<Choices>();
        if (choices.EnableEmpowerment && choices.EmpowermentReroll && choices.EmpowermentReselect)
            mod.Log($"Empowerment: reroll modifier and percent at limit {choices.EmpowermentMaxPerItem}");
        foreach (var c in Currencies.All)
        {
            RegisterCurrencyOverlay(id, c, mod.Log);
        }
        if (SiphonDrop(choices) is { } siphonDrop)
        {
            DropDataProvider.Default.RegisterOverlay(id, siphonDrop);
            mod.Log($"drops: {Currencies.Siphon.Name} weight {siphonDrop.Weight} from area level {siphonDrop.MinAreaLevel}" + (siphonDrop.MaxAreaLevel is int max and > 0 ? $" to {max}" : ""));
        }

        var drops = DropEntries(choices);
        if (drops.Count > 0) DropPoolOverlays.RegisterRange(id, drops);
        mod.Log("drops: " + (drops.Count == 0 ? "none" : string.Join(", ", drops.Select(d =>
            $"{Currencies.All.First(c => c.Id == d.ItemId).Name} {d.Chance:0.####%} from area level {d.MinAreaLevel}"))));

        // Every use of the mod's currency comes here first. Without an answer the server would fall back to the stock
        // effect of the client action the item borrows (a Divine Orb's reroll), so a currency that is off or not built
        // yet refuses: nothing is spent and the item stays as it was.
        GameEvents.CurrencyUse.Add(id, async ctx =>
        {
            if (Currencies.Of(ctx.Currency.TypeHash) is not { } c) return;
            string? refusal = null;
            if (!Enabled(c, choices)) refusal = $"{c.Name} is turned off";
            else if (c == Currencies.Empowerment)
            {
                var outcome = Empowerment.Apply(ctx.Target, Game.ItemsFor(ctx.Player).Mods, Game.UniquesFor(ctx.Player).RollsOf(ctx.Target),
                    EmpowermentRules(choices), ctx.Random);
                if (outcome.Item is { } done)
                {
                    ctx.Result = done;
                    if (!ctx.Preview) { mod.Log($"{c.Name}: {outcome.Message}"); await ctx.ModPlayer.Tell($"{c.Name}: {outcome.Message}"); }
                    return;
                }
                refusal = $"{c.Name}: {outcome.Message}";
            }
            else if (c == Currencies.Awakening)
            {
                var outcome = Awakening.Apply(ctx.Target, Game.ItemsFor(ctx.Player), Game.UniquesFor(ctx.Player), Game.DropsFor(ctx.Player),
                    AwakeningRules(choices), ctx.Random);
                if (outcome.Item is { } done)
                {
                    ctx.Result = done;
                    if (!ctx.Preview) { mod.Log($"{c.Name}: {outcome.Message}"); await ctx.ModPlayer.Tell($"{c.Name}: {outcome.Message}"); }
                    return;
                }
                refusal = $"{c.Name}: {outcome.Message}";
            }
            else if (c == Currencies.Necropolis)
            {
                var outcome = Necropolis.Apply(ctx.Target, Game.ItemsFor(ctx.Player), Game.RollsFor(ctx.Player), NecropolisRules(choices), ctx.Random);
                if (outcome.Item is { } done)
                {
                    ctx.Result = done;
                    if (!ctx.Preview) { mod.Log($"{c.Name}: {outcome.Message}"); await ctx.ModPlayer.Tell($"{c.Name}: {outcome.Message}"); }
                    return;
                }
                refusal = $"{c.Name}: {outcome.Message}";
            }
            else if (c == Currencies.Labyrinth)
            {
                var outcome = Labyrinth.Apply(ctx.Target, Game.ItemsFor(ctx.Player), LabyrinthRules(choices), ctx.Random);
                if (outcome.Item is { } done)
                {
                    ctx.Result = done;
                    if (!ctx.Preview) { mod.Log($"{c.Name}: {outcome.Message}"); await ctx.ModPlayer.Tell($"{c.Name}: {outcome.Message}"); }
                    return;
                }
                refusal = $"{c.Name}: {outcome.Message}";
            }
            else if (c == Currencies.Rune || c == Currencies.Scourge)
            {
                var outcome = c == Currencies.Rune ? Rune.Apply(ctx.Target, Game.ItemsFor(ctx.Player), RuneRules(choices), ctx.Random)
                    : Scourge.Apply(ctx.Target, Game.ItemsFor(ctx.Player), ScourgeRules(choices), ctx.Random);
                if (outcome.Item is { } done)
                {
                    ctx.Result = done;
                    if (!ctx.Preview) { mod.Log($"{c.Name}: {outcome.Message}"); await ctx.ModPlayer.Tell($"{c.Name}: {outcome.Message}"); }
                    return;
                }
                refusal = $"{c.Name}: {outcome.Message}";
            }
            else refusal = $"{c.Name} could not be used on this item";
            ctx.Refusal = refusal;
            if (!ctx.Preview) await ctx.ModPlayer.Tell(refusal + ". Nothing was spent.");
        });

        // The Orbs of Siphoning, Implicit and Unique Siphoning take their use packets themselves (it waits for a choice); see SiphonSessions.
        var sessions = new SiphonSessions(() => choices, mod.Log);
        GameEvents.Packet(InstanceItems.UseItemOnId).Add(id, sessions.OnUseItemOn);
        GameEvents.Packet(InstanceItems.UseItemTypeOnId).Add(id, sessions.OnUseItemTypeOn);
        // The picker window (the client half): its messages arrive on the LECE ruleset packet, as Siphon Orb's do.
        var bridge = new PickerBridge(sessions.PickFromWindow, sessions.CancelFromWindow, mod.Log);
        sessions.Bridge = bridge;
        GameEvents.Packet(InstanceRulesets.ActionId).Add(id, bridge.TryHandleRulesetActionAsync);
        GameEvents.PlayerLeaving.Add(id, async (player, _) =>
        {
            await sessions.OnLeaving(player);
            if (player.Closed) bridge.Remove(player);
        });

        GameEvents.Command(id, "fc", "/fc pick <number> | /fc cancel (Forbidden Crafting: siphoning choices)" + (choices.AllowGiveCommand
            ? " | /fc give <empowerment|awakening|siphoning|necropolis|rune|labyrinth|scourge|unique|siphon|all> [count] (test currency)" : ""),
            async (player, args) =>
            {
                var modPlayer = Program.PlayerOf(player);
                if (args.Length > 0 && args[0].Equals("pick", StringComparison.OrdinalIgnoreCase))
                {
                    await sessions.Pick(player, args.Length > 1 && int.TryParse(args[1], out int pick) ? pick : 0);
                    return;
                }
                if (args.Length > 0 && args[0].Equals("cancel", StringComparison.OrdinalIgnoreCase))
                {
                    await sessions.Cancel(player);
                    return;
                }
                if (args.Length == 0 || !args[0].Equals("give", StringComparison.OrdinalIgnoreCase))
                {
                    await modPlayer.Tell("Forbidden Crafting: /fc pick <number>, /fc cancel" + (choices.AllowGiveCommand
                        ? ", /fc give <empowerment|awakening|siphoning|necropolis|rune|labyrinth|scourge|unique|siphon|all> [count]" : ""));
                    return;
                }
                // Test currency is a dev tool: off unless the player turns it on (gm-commands is the usual way).
                if (!choices.AllowGiveCommand)
                {
                    await modPlayer.Tell("Forbidden Crafting: /fc give is off. Turn on \"Test command /fc give\" in the mod's settings.");
                    return;
                }
                if (!System.Net.IPEndPoint.TryParse(player.Connection.Remote, out var peer)
                    || !System.Net.IPAddress.IsLoopback(peer.Address))
                {
                    await modPlayer.Tell("Forbidden Crafting: test currency is available only on the server computer.");
                    return;
                }
                string what = args.Length > 1 ? args[1].ToLowerInvariant() : "all";
                int count = args.Length > 2 && int.TryParse(args[2], out int n) ? Math.Clamp(n, 1, 100) : 10;
                var which = what == "all" ? Currencies.All.Where(c => !c.HoldsMod) : Currencies.All.Where(c => !c.HoldsMod && c.Key == what);
                foreach (var c in which)
                {
                    int got = await Inventory.Grant(player, c, c.HoldsMod ? 1 : count);
                    await modPlayer.Tell($"Forbidden Crafting: {got}x {c.Name}" + (got == 0 ? " (no room in the inventory)" : ""));
                }
            });
    }

    // Verify via ClientTables (not MergedContentSnapshot) so this script compiles and runs on
    // LocalExile 0.8.0-beta as well as hosts with merged DAT catalogs.
    static bool IsMergedCurrencyRow(ItemCatalog.BaseType type, string visualIdentityId)
    {
        var baseTypes = ClientTables.TableOrNull("BaseItemTypes");
        if (baseTypes?.Row(type.Row) is not { } row
            || !string.Equals(row.TextOrNull("Id"), type.Id, StringComparison.Ordinal)
            || row.UIntOrNull("HASH32") != type.Hash)
            return false;

        int visualRow = row.IntOrNull("ItemVisualIdentity") ?? -1;
        var visuals = ClientTables.TableOrNull("ItemVisualIdentity");
        if (visuals?.Row(visualRow) is not { } visual
            || !string.Equals(visual.TextOrNull("Id"), visualIdentityId, StringComparison.Ordinal)
            || visual.IntOrNull("HASH16") is not int visHash
            || (ushort)visHash != type.VisualIdentity)
            return false;

        // Stock BaseItemTypes entries are listed in item_types; merged .datpatch appends are not.
        var itemTypes = ClientTables.TableOrNull("item_types");
        return itemTypes is not null && itemTypes.HasColumn("type") && itemTypes.First("type", type.Id) is null;
    }

    static void RegisterCurrencyOverlay(string owner, Currency c, Action<string> log)
    {
        var type = Currencies.BaseType(c);
        if (!type.Supported)
            throw new InvalidOperationException($"Unsupported currency: {c.Id}");

        ItemCatalog? items = Program.Items;
        var byId = items?.ById(c.Id);
        var byHash = items?.ByHash(c.TypeHash);
        if (byId is not null || byHash is not null)
        {
            // A merged table can already contain our currencies cloned from a plain stack.
            // Keep their merged rows and visuals, and restore stored-modifier components on charged orbs.
            if (byId is null || !ReferenceEquals(byId, byHash) || byId.Id != c.Id
                || byId.Hash != c.TypeHash || byId.Class != type.Class
                || byId.Width != type.Width || byId.Height != type.Height
                || byId.VisualIdentity != c.VisualHash16 || byId.MaxStack != c.MaxStack)
                throw new InvalidOperationException($"Conflicting currency: {c.Id}");
            if (!IsMergedCurrencyRow(byId, c.VisualId))
                throw new InvalidOperationException($"Unverified merged currency row: {c.Id}");
            if (byId.Components is not null && byId.Components.SequenceEqual(type.Components))
                return;
            var corrected = byId with { Components = type.Components };
            ItemCatalog.RegisterOverlay(owner, corrected, new ItemCatalog.BaseTypeOverlayOptions(
                VisualIdentityId: c.VisualId, CurrencyAction: c.Action));
            log($"Restored {c.Name} components on merged row {byId.Row}: {string.Join(", ", type.Components)}");
            return;
        }

        ItemCatalog.RegisterOverlay(owner, type, new ItemCatalog.BaseTypeOverlayOptions(
            VisualIdentityId: c.VisualId, CurrencyAction: c.Action));
    }

    public static Empowerment.Rules EmpowermentRules(Choices c)
    {
        int low = Math.Clamp(c.EmpowermentPercent?.ElementAtOrDefault(0) ?? 200, 1, 1000);
        int high = Math.Clamp(Math.Max(low, c.EmpowermentPercent?.ElementAtOrDefault(1) ?? 1000), low, 1000);
        return new(low, high, Math.Clamp(c.EmpowermentMaxPerItem, 1, 6), c.EmpowermentReroll,
            c.EmpowermentRarities is { Length: > 0 } r ? r : ["magic", "rare", "unique"], c.EmpowermentScourge,
            c.EmpowermentReselect);
    }

    public static Awakening.Rules AwakeningRules(Choices c) => new(
        c.AwakeningMode is "thematic" or "sanity" ? c.AwakeningMode : "wild", c.AwakeningRarityWeights,
        Math.Clamp(c.AwakeningMaxImplicits, 1, 3), c.AwakeningAtLimit != "refuse",
        c.AwakeningRarities is { Length: > 0 } r ? r : ["magic", "rare", "unique"],
        c.AwakeningItems is { Length: > 0 } i ? i : ["gear", "jewels"]);

    public static Siphoning.Rules SiphoningRules(Choices c) =>
        new(Math.Clamp(c.ImplicitSiphoningMaxImplicits, 1, 3), c.ImplicitSiphoningCoreImplicits);

    public static Necropolis.Rules NecropolisRules(Choices c) => new(c.NecropolisExcluded ?? []);

    public static Rune.Rules RuneRules(Choices c) => new(c.RuneMode ?? "classic", c.RuneExcluded ?? []);

    public static Labyrinth.Rules LabyrinthRules(Choices c) => new(c.LabyrinthExcluded ?? []);

    public static Scourge.Rules ScourgeRules(Choices c) =>
        new(c.ScourgeMode ?? "classic", Math.Clamp(c.ScourgeMaxMods, 1, 3), c.ScourgeAtLimit != "refuse", c.ScourgeExcluded ?? []);

    public static UniqueSiphoning.Rules UniqueSiphoningRules(Choices c) => new(
        c.UniqueSiphoningMode == "nolimit" ? "nolimit" : "classic", Math.Clamp(c.UniqueSiphoningMaxMods, 1, 3), c.UniqueSiphoningAtLimit != "refuse",
        c.UniqueSiphoningExcluded ?? [], c.UniqueSiphoningItems is { Length: > 0 } i ? i : UniqueSiphoning.AllFamilies);

    public static StandardSiphoning.Rules StandardSiphoningRules(Choices c) => new(c.SiphonCrossSlot, c.SiphonExactValues);

    /// <summary>Orb of Siphoning's drop, as Siphon Orb has it: a weight in the currency pool, with its sources, monster
    /// rarities and area levels.</summary>
    public static DropPoolEntry? SiphonDrop(Choices c)
    {
        if (!c.EnableSiphon || !c.SiphonDrops || !(c.SiphonDropWeight > 0)) return null;
        int min = Math.Clamp(c.SiphonMinAreaLevel, 1, 100);
        var sources = DropSourceMask.None;
        foreach (string s in c.SiphonSources ?? [])
            sources |= s?.Trim().ToLowerInvariant() switch
            {
                "monsterkill" => DropSourceMask.MonsterKill, "container" => DropSourceMask.Container, "strongbox" => DropSourceMask.Strongbox,
                "bossbonus" => DropSourceMask.BossBonus, "mapcurrency" => DropSourceMask.MapCurrency, "all" => DropSourceMask.All, _ => DropSourceMask.None,
            };
        var monsters = DropMonsterFilter.None;
        foreach (string r in c.SiphonMonsterRarity ?? [])
            monsters |= r?.Trim().ToLowerInvariant() switch
            {
                "normal" => DropMonsterFilter.Normal, "magic" => DropMonsterFilter.Magic, "rare" => DropMonsterFilter.Rare,
                "unique" => DropMonsterFilter.Unique, "boss" => DropMonsterFilter.Boss, "all" or "any" => DropMonsterFilter.Any, _ => DropMonsterFilter.None,
            };
        return new DropPoolEntry(DropPoolCategory.Currency, Currencies.Siphon.Id, Math.Clamp(c.SiphonDropWeight, 0.01, 100000.0))
        {
            MinAreaLevel = min,
            MaxAreaLevel = c.SiphonMaxAreaLevel <= 0 ? 0 : Math.Clamp(c.SiphonMaxAreaLevel, min, 100),
            Sources = sources == DropSourceMask.None ? DropSourceMask.All : sources,
            Monsters = monsters == DropMonsterFilter.None ? DropMonsterFilter.Any : monsters,
        };
    }

    public static bool Enabled(Currency c, Choices choices) => c.Key switch
    {
        "siphon" or "chargedsiphon" => choices.EnableSiphon,
        "unique" or "chargedunique" => choices.EnableUniqueSiphoning,
        "rune" => choices.EnableRune,
        "labyrinth" => choices.EnableLabyrinth,
        "scourge" => choices.EnableScourge,
        "empowerment" => choices.EnableEmpowerment,
        "awakening" => choices.EnableAwakening,
        "necropolis" => choices.EnableNecropolis,
        _ => choices.EnableImplicitSiphoning,
    };

    static DropPoolEntry Entry(Currency c, double chance, int minLevel) => new(DropPoolCategory.General, c.Id, 0)
    {
        Chance = Math.Clamp(chance, 0, 1),
        MinAreaLevel = Math.Clamp(minLevel, 1, 100),
        Sources = DropSourceMask.MonsterKill | DropSourceMask.Container | DropSourceMask.Strongbox,
    };

    /// <summary>One independent chance per currency and kill (times the kill's item quantity), chest or strongbox.</summary>
    public static List<DropPoolEntry> DropEntries(Choices c)
    {
        var list = new List<DropPoolEntry>();
        if (c.EnableEmpowerment && c.EmpowermentDropChance > 0) list.Add(Entry(Currencies.Empowerment, c.EmpowermentDropChance, c.EmpowermentMinAreaLevel));
        if (c.EnableAwakening && c.AwakeningDropChance > 0) list.Add(Entry(Currencies.Awakening, c.AwakeningDropChance, c.AwakeningMinAreaLevel));
        if (c.EnableImplicitSiphoning && c.ImplicitSiphoningDropChance > 0) list.Add(Entry(Currencies.ImplicitSiphoning, c.ImplicitSiphoningDropChance, c.ImplicitSiphoningMinAreaLevel));
        if (c.EnableNecropolis && c.NecropolisDropChance > 0) list.Add(Entry(Currencies.Necropolis, c.NecropolisDropChance, c.NecropolisMinAreaLevel));
        if (c.EnableRune && c.RuneDropChance > 0) list.Add(Entry(Currencies.Rune, c.RuneDropChance, c.RuneMinAreaLevel));
        if (c.EnableLabyrinth && c.LabyrinthDropChance > 0) list.Add(Entry(Currencies.Labyrinth, c.LabyrinthDropChance, c.LabyrinthMinAreaLevel));
        if (c.EnableScourge && c.ScourgeDropChance > 0) list.Add(Entry(Currencies.Scourge, c.ScourgeDropChance, c.ScourgeMinAreaLevel));
        if (c.EnableUniqueSiphoning && c.UniqueSiphoningDropChance > 0) list.Add(Entry(Currencies.UniqueSiphoning, c.UniqueSiphoningDropChance, c.UniqueSiphoningMinAreaLevel));
        return list;
    }
}
