using System.Net;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace LocalExile.Mods.TopTierOnly;

public sealed class TopTierOnlyMod : IMod
{
    sealed record ModBaseGroup(
        bool Enabled = true,
        bool CraftItems = true,
        bool ApplyToGroundDrops = false
    );

    sealed record MaxRollsGroup(
        bool MaxRollsCurrency = false,
        bool MaxRollsGroundDrops = false,
        bool PerfectCraftingBench = true,
        bool MaxUniqueRolls = true,
        bool MaxImplicitRolls = true,
        bool MaxBasePercentile = true
    );

    sealed record ExcludeGroup(
        bool ExcludeMaps = true
    );

    sealed record SettingsModel(ModBaseGroup ModBase, MaxRollsGroup MaxRolls, ExcludeGroup Exclude);

    readonly ConditionalWeakTable<Player, InventoryItem> _bench = new();
    readonly object _settingsLock = new();
    volatile SettingsModel _settings = null!;

    public void Load(IModContext mod)
    {
        _settings = mod.Settings<SettingsModel>();
        string id = mod.Manifest.Id;
        GameEvents.CurrencyCrafted.Add(id, ctx =>
        {
            var settings = _settings;
            if (!settings.ModBase.Enabled) return;
            string? currency = Game.ItemsFor(ctx.Player).ByHash(ctx.CurrencyTypeHash)?.Id;
            // Empowerment scales an existing roll and stores the exact result, even if still in range.
            if (currency == CurrencyEffects.HinekorasLock ||
                currency == "Metadata/Items/Currency/Mods/forbiddencrafting/OrbOfEmpowerment") return;
            ctx.Result = ProcessItem(ctx.Player, settings, ctx.Before, ctx.Result, ctx.Random, currency);
        });
        GameEvents.GroundItemPreparing.Add(id, (player, item) =>
        {
            var settings = _settings;
            return settings.ModBase.Enabled ? ProcessItem(player, settings, null, item, Random.Shared, null) : item;
        });
        GameEvents.MessagesHandled.Add(id, AfterMessages);

        GameEvents.Command(id, "tto", "/tto - Show Top Tier Only settings",
            (conn, _) => conn.Commands!.Reply(RenderStatus(_settings)));

        void Toggle(string name, string label, Func<SettingsModel, bool> get, Func<SettingsModel, bool, SettingsModel> set)
        {
            GameEvents.Command(id, name, $"/{name} - Toggle {label}", (conn, args) =>
            {
                if (args.Length != 0) return conn.Commands!.Reply($"Usage: /{name}");
                if (!IPEndPoint.TryParse(conn.Connection.Remote, out var remote) || !IPAddress.IsLoopback(remote.Address))
                    return conn.Commands!.Reply("Only a local connection can change server settings.");
                bool next;
                lock (_settingsLock)
                {
                    if (!mod.Lifetime.IsActive) return Task.CompletedTask;
                    next = !get(_settings);
                    var updated = set(_settings, next);
                    mod.SaveSettings(updated);
                    _settings = updated;
                }
                return conn.Commands!.Reply($"[Top Tier Only] {label} {(next ? "ON" : "OFF")}.");
            });
        }

        Toggle("tto_toggle", "Status", s => s.ModBase.Enabled,
            (s, value) => s with { ModBase = s.ModBase with { Enabled = value } });
        Toggle("tto_items", "Currency tiers", s => s.ModBase.CraftItems,
            (s, value) => s with { ModBase = s.ModBase with { CraftItems = value } });
        Toggle("tto_drops", "Ground tiers", s => s.ModBase.ApplyToGroundDrops,
            (s, value) => s with { ModBase = s.ModBase with { ApplyToGroundDrops = value } });
        Toggle("tto_maxroll", "Currency rolls", s => s.MaxRolls.MaxRollsCurrency,
            (s, value) => s with { MaxRolls = s.MaxRolls with { MaxRollsCurrency = value } });
        Toggle("tto_drops_maxroll", "Ground rolls", s => s.MaxRolls.MaxRollsGroundDrops,
            (s, value) => s with { MaxRolls = s.MaxRolls with { MaxRollsGroundDrops = value } });
        Toggle("tto_bench", "Crafting bench", s => s.MaxRolls.PerfectCraftingBench,
            (s, value) => s with { MaxRolls = s.MaxRolls with { PerfectCraftingBench = value } });
        Toggle("tto_uniques", "Uniques", s => s.MaxRolls.MaxUniqueRolls,
            (s, value) => s with { MaxRolls = s.MaxRolls with { MaxUniqueRolls = value } });
        Toggle("tto_implicits", "Implicits", s => s.MaxRolls.MaxImplicitRolls,
            (s, value) => s with { MaxRolls = s.MaxRolls with { MaxImplicitRolls = value } });
        Toggle("tto_base", "Base percentile", s => s.MaxRolls.MaxBasePercentile,
            (s, value) => s with { MaxRolls = s.MaxRolls with { MaxBasePercentile = value } });
        Toggle("tto_maps", "Exclude maps", s => s.Exclude.ExcludeMaps,
            (s, value) => s with { Exclude = s.Exclude with { ExcludeMaps = value } });
    }

    static string RenderStatus(SettingsModel s) => string.Join('\n',
        "Top Tier Only",
        $"Status {(s.ModBase.Enabled ? "ON" : "OFF")} (/tto_toggle)",
        $"Currency tiers {(s.ModBase.CraftItems ? "ON" : "OFF")} (/tto_items)",
        $"Ground tiers {(s.ModBase.ApplyToGroundDrops ? "ON" : "OFF")} (/tto_drops)",
        $"Currency rolls {(s.MaxRolls.MaxRollsCurrency ? "ON" : "OFF")} (/tto_maxroll)",
        $"Ground rolls {(s.MaxRolls.MaxRollsGroundDrops ? "ON" : "OFF")} (/tto_drops_maxroll)",
        $"Crafting bench {(s.MaxRolls.PerfectCraftingBench ? "ON" : "OFF")} (/tto_bench)",
        $"Uniques {(s.MaxRolls.MaxUniqueRolls ? "ON" : "OFF")} (/tto_uniques)",
        $"Implicits {(s.MaxRolls.MaxImplicitRolls ? "ON" : "OFF")} (/tto_implicits)",
        $"Base percentile {(s.MaxRolls.MaxBasePercentile ? "ON" : "OFF")} (/tto_base)",
        $"Exclude maps {(s.Exclude.ExcludeMaps ? "ON" : "OFF")} (/tto_maps)");

    // CraftId is also reported for refused crafts. Compare against the last observed bench
    // contents and only change newly rolled crafted mods on the same item.
    async Task AfterMessages(Player player, IReadOnlyList<ushort> ids)
    {
        var settings = _settings;
        if (!player.BenchOpen || !settings.ModBase.Enabled || !settings.MaxRolls.PerfectCraftingBench)
        {
            _bench.Remove(player);
            return;
        }
        var items = Game.ItemsOf(player);
        const byte row = PlayerInventories.CraftingBench;
        if (items.Items(row) is not [var target])
        {
            _bench.Remove(player);
            return;
        }
        _bench.TryGetValue(player, out var previous);
        _bench.AddOrUpdate(player, target);
        if (previous is null || previous.Id != target.Id || ReferenceEquals(previous.Item, target.Item)
            || !ids.Contains(InstanceBench.CraftId) || ids.Contains(InstanceBench.MoveId)) return;

        var catalog = Game.ItemsFor(player);
        var item = target.Item;
        if (item.Mirrored || item.Corrupted || item.Vestigial || item.TypeHash != previous.Item.TypeHash
            || catalog.ByHash(item.TypeHash) is not { } type || Excluded(settings, item, type)) return;
        var fractured = item.FracturedIndexes();
        ItemMod[]? mods = null;
        for (int i = 0; i < item.Mods.Count; i++)
        {
            var current = item.Mods[i];
            if (current.Section != ModSection.Explicit || fractured.Contains(i)
                || catalog.Mods.ByHash(current.Hash) is not { Domain: 9 } craft
                || previous.Item.Mods.Any(old => SameRoll(old, current))
                || OutsideRollRange(current, craft, null)) continue;
            var max = craft.MaxValues();
            if (!current.Values.SequenceEqual(max))
                (mods ??= item.Mods.ToArray())[i] = current with { Values = max };
        }
        if (mods is null) return;
        var perfected = item with { Mods = mods };
        var updated = items.Change(row, target.Id, live => ReferenceEquals(live, item) ? perfected : live);
        if (updated is null || !ReferenceEquals(updated.Item, perfected)) return;
        _bench.AddOrUpdate(player, updated);
        await Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row),
            items.NextRevision(row), [updated.Id], [updated]), $"Top Tier Only bench craft {updated.Id}");
    }

    static bool SameRoll(ItemMod a, ItemMod b) => ReferenceEquals(a, b)
        || (a.Section == b.Section && a.Hash == b.Hash && a.Values.SequenceEqual(b.Values));

    // Another mod may deliberately scale or transfer a roll beyond its natural range.
    // Preserve the whole modifier, including paired values, before selecting a new tier.
    static bool OutsideRollRange(ItemMod current, ModCatalog.Mod row, UniqueCatalog.StatRoll? uniqueRanges)
    {
        for (int i = 0; i < current.Values.Count && i < row.Stats.Count; i++)
        {
            var (min, max) = uniqueRanges?.Invoke(row, current.Section, i) ?? row.RangeAt(i);
            if (current.Values[i] < Math.Min(min, max) || current.Values[i] > Math.Max(min, max)) return true;
        }
        return false;
    }

    static bool Excluded(SettingsModel settings, Item item, ItemCatalog.BaseType type) =>
        settings.Exclude.ExcludeMaps && (type.Class == "MiscMapItem" || CurrencyEffects.IsMap(item, type));

    static Item ProcessItem(Player player, SettingsModel settings, Item? before, Item item, Random random, string? currency)
    {
        var catalog = Game.ItemsFor(player);
        if (item.Mirrored || item.Vestigial || catalog.ByHash(item.TypeHash) is not { } type
            || Excluded(settings, item, type)) return item;

        var max = settings.MaxRolls;
        bool ground = before is null;
        bool promote = ground ? settings.ModBase.ApplyToGroundDrops : settings.ModBase.CraftItems;
        bool maximize = ground ? max.MaxRollsGroundDrops : max.MaxRollsCurrency;
        if (max.MaxBasePercentile && (ground ? promote || maximize : currency == CurrencyEffects.SacredOrb)
            && type.Components.Contains("Armour") && item.DefenceBaseRoll < Item.MaximumDefenceBaseRoll)
            item = item with { DefenceBaseRoll = Item.MaximumDefenceBaseRoll };

        if (item.Mods.Count == 0 || !type.Components.Contains("Mods")) return item;
        bool unique = item.Rarity == ItemRarity.Unique;
        bool regular = item.Rarity is ItemRarity.Magic or ItemRarity.Rare;
        if (!max.MaxImplicitRolls && !(unique && max.MaxUniqueRolls) && !(regular && (promote || maximize))) return item;

        var fractured = item.FracturedIndexes();
        var uniqueRanges = unique ? Game.UniquesFor(player).RollsOf(item) : null;
        IReadOnlyList<(ModCatalog.Mod Mod, int Weight)>? pool = null;
        ItemMod[]? mods = null;
        for (int i = 0; i < item.Mods.Count; i++)
        {
            var current = item.Mods[i];
            if (fractured.Contains(i) || catalog.Mods.ByHash(current.Hash) is not { } row) continue;
            bool reroll = current.Section == ModSection.Implicit ? currency == CurrencyEffects.BlessedOrb
                : currency == CurrencyEffects.DivineOrb;
            if (before is not null && before.Mods.Any(old => ReferenceEquals(old, current)
                || (!reroll && SameRoll(old, current)))) continue;
            if (OutsideRollRange(current, row, uniqueRanges)) continue;

            var tier = row;
            bool perfect;
            if (current.Section == ModSection.Implicit) perfect = max.MaxImplicitRolls;
            else if (current.Section != ModSection.Explicit) continue;
            else if (unique) perfect = max.MaxUniqueRolls;
            else
            {
                if (!regular || row.GenerationType is not (1 or 2) || row.Domain == 9
                    || row.EssenceOnly || row.Families.Count == 0) continue;
                perfect = maximize;
                // Divine Orbs reroll values only. Use the same tier family as ItemRolls.ChangeAffixTiers.
                if (promote && !reroll)
                {
                    pool ??= Game.RollsFor(player).Pool(type, item);
                    if (pool.Any(entry => entry.Mod.Hash == row.Hash))
                        foreach (var (candidate, weight) in pool)
                            if (weight > 0 && candidate.Level > tier.Level && candidate.GenerationType == row.GenerationType
                                && candidate.ModType == row.ModType && candidate.Families.SequenceEqual(row.Families))
                                tier = candidate;
                }
            }
            if (perfect)
            {
                var values = tier.MaxValues();
                if (uniqueRanges is not null)
                    values = values.Select((v, n) => uniqueRanges(tier, current.Section, n) is { } range
                        ? Math.Max(range.Min, range.Max) : v).ToArray();
                if (tier.Hash != current.Hash || !current.Values.SequenceEqual(values))
                    (mods ??= item.Mods.ToArray())[i] = new ItemMod(current.Section, tier.Hash, values);
            }
            else if (tier.Hash != current.Hash)
                (mods ??= item.Mods.ToArray())[i] = tier.Roll(current.Section, random);
        }
        return mods is null ? item : item with { Mods = mods };
    }
}
