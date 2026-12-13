using System.Collections.Frozen;
using System.Globalization;
using GameServer.Core.Protocol.Instance;

namespace Necropolis;

/// <summary>
/// Per-grave multiplier breakdown produced by <see cref="NecropolisCraftingEngine.ComputeSummary"/>.
/// </summary>
public sealed record NecropolisGraveEffect(
    int SlotId,
    NecropolisCoffinData Coffin,
    double EffectMultiplier);

/// <summary>
/// Aggregated modifiers from all coffins buried in the 64-graveyard graph.
/// </summary>
public sealed record CraftSummary(
    int CorpseCount,
    int AverageCorpseLevel,
    int FinalItemLevel,
    int TargetCraftItemTypeRow,
    string TargetCraftItemTypeName,
    double StrRequirementDelta,
    double DexRequirementDelta,
    double IntRequirementDelta,
    int ExplicitModDelta,
    double GlobalTierRating,
    IReadOnlyDictionary<string, double> TagTierRating,
    IReadOnlyDictionary<string, double> TagWeightBonusPct,
    IReadOnlyDictionary<string, double> TagCondensingPct,
    double PrefixWeightBonusPct,
    double SuffixWeightBonusPct,
    int ExplicitValueRerolls,
    int BaseDefenceRerolls,
    int ImplicitRerolls,
    int SocketRerolls,
    int LinkRerolls,
    int MinLinkedSockets,
    int RollBaseHigherLevelCount,
    int QualityBonus,
    double FractureChancePct,
    double AdditionalCopyChancePct,
    double SplitChancePct,
    double MirrorChancePct,
    bool CorruptItem,
    double CorruptedImplicitChancePct,
    bool AddShaperOrElderInfluence,
    bool AddConquerorInfluence,
    double UniqueCraftChancePct,
    string? UniqueFamily,
    IReadOnlySet<string> SpecialBaseFlags,
    IReadOnlyList<NecropolisGraveEffect> GraveEffects,
    IReadOnlyDictionary<string, double> CorpseNotConsumedChancePct,
    double ExclusiveModRating,
    double ReplaceWithRandomModChancePct,
    bool AddSellPriceImplicit,
    int MaxMatchingMonsterCount);

/// <summary>
/// Preview entry for the top probable base item types.
/// </summary>
public sealed record BasePreviewEntry(
    ItemCatalog.BaseType BaseType,
    double ProbabilityPct);

/// <summary>
/// Result of executing a Necropolis craft.
/// </summary>
public sealed record NecropolisCraftResult(
    CraftSummary Summary,
    IReadOnlyList<Item> Items,
    IReadOnlySet<int> PreservedSlotIds);

/// <summary>
/// Pure headless Necropolis crafting engine: computes graveyard adjacency/row/column multipliers,
/// aggregates all 193 <c>NecropolisCraftingMods</c> effects into a <see cref="CraftSummary"/>,
/// previews top probable base types, and executes item generation + mutations.
/// </summary>
public static class NecropolisCraftingEngine
{
    enum TagStatKind { Weight, Rarer, Condensing }

    static readonly FrozenSet<string> CraftingStatTags = FrozenSet.Create(
        StringComparer.Ordinal,
        "physical", "fire", "cold", "lightning", "chaos",
        "life", "mana", "attack", "caster", "elemental",
        "defences", "critical", "speed", "attribute", "resistance",
        "gem", "minion");

    static readonly ItemInfluence[] ConquerorInfluences =
        [ItemInfluence.Crusader, ItemInfluence.Redeemer, ItemInfluence.Hunter, ItemInfluence.Warlord];

    static bool TryParseTagStat(string statId, out TagStatKind kind, out string tag)
    {
        const string prefix = "necropolis_";
        const string rarerPrefix = "necropolis_rarer_";
        const string rarerSuffix = "_mod_+%";
        const string weightSuffix = "_mod_weight_+%";
        const string condensingSuffix = "_mod_condensing_%";

        if (statId.StartsWith(prefix, StringComparison.Ordinal))
        {
            if (statId.EndsWith(weightSuffix, StringComparison.Ordinal))
            {
                string candidate = statId[prefix.Length..^weightSuffix.Length];
                if (CraftingStatTags.Contains(candidate))
                {
                    kind = TagStatKind.Weight;
                    tag = candidate;
                    return true;
                }
            }
            else if (statId.StartsWith(rarerPrefix, StringComparison.Ordinal) &&
                     statId.EndsWith(rarerSuffix, StringComparison.Ordinal))
            {
                string candidate = statId[rarerPrefix.Length..^rarerSuffix.Length];
                if (CraftingStatTags.Contains(candidate))
                {
                    kind = TagStatKind.Rarer;
                    tag = candidate;
                    return true;
                }
            }
            else if (statId.EndsWith(condensingSuffix, StringComparison.Ordinal) &&
                     statId.Length > prefix.Length + condensingSuffix.Length)
            {
                string candidate = statId[prefix.Length..^condensingSuffix.Length];
                if (CraftingStatTags.Contains(candidate))
                {
                    kind = TagStatKind.Condensing;
                    tag = candidate;
                    return true;
                }
            }
        }

        kind = default;
        tag = string.Empty;
        return false;
    }

    /// <summary>
    /// Computes the full <see cref="CraftSummary"/> for a graveyard layout (<c>SlotId 0..63</c>).
    /// </summary>
    public static CraftSummary ComputeSummary(
        IReadOnlyDictionary<int, NecropolisCoffinData> graves,
        NecropolisCatalogSnapshot catalog,
        string? overrideArchetype = null,
        double adjacencyEffectMultiplier = 1.0)
    {
        if (graves.Count == 0)
            throw new ArgumentException("At least one coffin must be buried in the graveyard.", nameof(graves));

        foreach (int slotId in graves.Keys)
        {
            if ((uint)slotId >= NecropolisGraveyardGraph.GraveCount)
                throw new ArgumentOutOfRangeException(nameof(graves), slotId, "Grave SlotId must be 0..63.");
        }

        // 1. Precompute row/column/adjacent effect multipliers per occupied grave.
        var bonusPctBySlot = new Dictionary<int, double>(graves.Count);
        foreach (int slotId in graves.Keys)
            bonusPctBySlot[slotId] = 0.0;

        double adjMult = double.IsFinite(adjacencyEffectMultiplier)
            ? Math.Clamp(adjacencyEffectMultiplier, 0.5, 2.0)
            : 1.0;

        foreach (var (slotId, coffin) in graves)
        {
            var node = NecropolisGraveyardGraph.GetNode(slotId);
            foreach (var sv in coffin.Stats)
            {
                if (!catalog.StatIdByRow.TryGetValue(sv.Stat, out string? statId))
                    continue;

                if (statId == "necropolis_row_effect_+%")
                {
                    foreach (int rowSlot in NecropolisGraveyardGraph.GetRowSlots(node.Row))
                    {
                        if (rowSlot != slotId && bonusPctBySlot.ContainsKey(rowSlot))
                            bonusPctBySlot[rowSlot] += sv.Value * adjMult;
                    }
                }
                else if (statId == "necropolis_column_effect_+%")
                {
                    foreach (int colSlot in NecropolisGraveyardGraph.GetColumnSlots(node.Column))
                    {
                        if (colSlot != slotId && bonusPctBySlot.ContainsKey(colSlot))
                            bonusPctBySlot[colSlot] += sv.Value * adjMult;
                    }
                }
                else if (TryMatchAdjacentCorpseStat(statId, out string? targetCorpseType))
                {
                    foreach (int adjSlot in node.AdjacentSlotIds)
                    {
                        if (graves.TryGetValue(adjSlot, out var neighbor) &&
                            string.Equals(neighbor.CorpseType, targetCorpseType, StringComparison.OrdinalIgnoreCase))
                        {
                            bonusPctBySlot[adjSlot] += sv.Value * adjMult;
                        }
                    }
                }
            }
        }

        // 2. Aggregate effects across all occupied graves.
        var graveEffects = new List<NecropolisGraveEffect>(graves.Count);
        long levelSum = 0;
        double itemLevelBonus = 0;
        double strDelta = 0, dexDelta = 0, intDelta = 0;
        double explicitDelta = 0;
        double globalTierRating = 0;
        var tagTierRating = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var tagWeightBonus = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var tagCondensing = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        double prefixWeightBonus = 0, suffixWeightBonus = 0;
        double explicitValueRerolls = 0, baseDefenceRerolls = 0, implicitRerolls = 0;
        double socketRerolls = 0, linkRerolls = 0, addedLinkedSockets = 0;
        int maxLinkedCap = 0;
        double rollBaseHigherLevel = 0;
        double qualityBonus = 0;
        double fractureChance = 0;
        double additionalCopyChance = 0;
        double splitChance = 0;
        double mirrorChance = 0;
        bool corruptItem = false;
        double corruptImplicitChance = 0;
        bool shaperOrElder = false;
        bool conqueror = false;
        var uniqueVotes = new Dictionary<string, double>(StringComparer.Ordinal);
        var archetypeVotes = new Dictionary<int, double>();
        var specialFlags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var corpseNotConsumedChance = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        double exclusiveModRating = 0;
        double replaceRandomModChance = 0;
        bool hasSellPriceMod = false;

        var corpseTypeCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, c) in graves)
            corpseTypeCounts[c.CorpseType] = corpseTypeCounts.GetValueOrDefault(c.CorpseType) + 1;
        int maxMatchingMonsterCount = corpseTypeCounts.Count > 0 ? corpseTypeCounts.Values.Max() : 0;

        foreach (var (slotId, coffin) in graves.OrderBy(kv => kv.Key))
        {
            double mult = Math.Max(0.0, 1.0 + bonusPctBySlot[slotId] / 100.0);
            graveEffects.Add(new NecropolisGraveEffect(slotId, coffin, mult));
            levelSum += coffin.CorpseLevel;

            var node = NecropolisGraveyardGraph.GetNode(slotId);
            NecropolisCraftingModEntry? modDef = null;
            if (catalog.CraftingModByRow.TryGetValue(coffin.CraftingModRow, out modDef))
            {
                if (modDef.CraftingItemType is int ctRow && ctRow >= 0 && ctRow <= 22)
                    AddVote(archetypeVotes, ctRow, mult);
                foreach (int ct in modDef.CraftingItemTypes)
                {
                    if (ct >= 0 && ct <= 22)
                        AddVote(archetypeVotes, ct, mult);
                }
            }

            bool matchedNotConsumed = false;
            bool matchedExclusive = false;
            bool matchedReplace = false;
            bool matchedSpecialBase = false;
            bool matchedSellPrice = false;

            foreach (var sv in coffin.Stats)
            {
                if (!catalog.StatIdByRow.TryGetValue(sv.Stat, out string? statId))
                    continue;

                double scaled = sv.Value * mult;

                if (TryParseTagStat(statId, out var kind, out string statTag))
                {
                    switch (kind)
                    {
                        case TagStatKind.Weight:
                            AddDict(tagWeightBonus, statTag, scaled);
                            break;
                        case TagStatKind.Rarer:
                            AddDict(tagTierRating, statTag, scaled);
                            break;
                        case TagStatKind.Condensing:
                            AddDict(tagCondensing, statTag, scaled);
                            break;
                    }
                }
                else if (TryMatchCorpseNotConsumedStat(statId, out string? preserveType))
                {
                    AddDict(corpseNotConsumedChance, preserveType!, sv.Value > 0 ? scaled : 20.0 * mult);
                    matchedNotConsumed = true;
                }
                else
                {
                    switch (statId)
                    {
                        case "necropolis_item_level_+":
                            itemLevelBonus += scaled;
                            break;
                        case "necropolis_num_explicit_modifiers_+":
                            explicitDelta += scaled;
                            break;
                        case "necropolis_base_has_str_requirement":
                            strDelta += scaled;
                            break;
                        case "necropolis_base_has_no_str_requirement":
                            strDelta -= scaled;
                            break;
                        case "necropolis_base_has_dex_requirement":
                            dexDelta += scaled;
                            break;
                        case "necropolis_base_has_no_dex_requirement":
                            dexDelta -= scaled;
                            break;
                        case "necropolis_base_has_int_requirement":
                            intDelta += scaled;
                            break;
                        case "necropolis_base_has_no_int_requirement":
                            intDelta -= scaled;
                            break;
                        case "necropolis_mod_condensing_%":
                            globalTierRating += scaled;
                            break;
                        case "necropolis_prefix_weighting_+%":
                            prefixWeightBonus += scaled;
                            break;
                        case "necropolis_suffix_weighting_+%":
                            suffixWeightBonus += scaled;
                            break;
                        case "necropolis_num_lucky_explicit_values_rerolls":
                            explicitValueRerolls += scaled;
                            break;
                        case "necropolis_reroll_base_defences_x_times":
                            baseDefenceRerolls += scaled;
                            break;
                        case "necropolis_reroll_implicits_x_times":
                            implicitRerolls += scaled;
                            break;
                        case "necropolis_reroll_sockets_x_times":
                            socketRerolls += scaled;
                            break;
                        case "necropolis_reroll_links_x_times":
                            linkRerolls += scaled;
                            break;
                        case "necropolis_minimum_linked_sockets_+_up_to_4":
                            addedLinkedSockets += scaled;
                            maxLinkedCap = Math.Max(maxLinkedCap, 4);
                            break;
                        case "necropolis_minimum_linked_sockets_+_up_to_5":
                            addedLinkedSockets += scaled;
                            maxLinkedCap = Math.Max(maxLinkedCap, 5);
                            break;
                        case "necropolis_minimum_linked_sockets_+_up_to_6":
                            addedLinkedSockets += scaled;
                            maxLinkedCap = Math.Max(maxLinkedCap, 6);
                            break;
                        case "necropolis_roll_base_x_times_for_highest_level":
                            rollBaseHigherLevel += scaled;
                            break;
                        case "necropolis_quality_+":
                            qualityBonus += scaled;
                            break;
                        case "necropolis_fracture_chance_%":
                            fractureChance += scaled;
                            break;
                        case "necropolis_additional_item_chance_%":
                            additionalCopyChance += scaled;
                            break;
                        case "necropolis_split_crafted_items_chance_%":
                            splitChance += scaled;
                            break;
                        case "necropolis_mirror_crafted_items_chance_%":
                            mirrorChance += scaled;
                            break;
                        case "necropolis_corrupt_item":
                            if (scaled > 0) corruptItem = true;
                            break;
                        case "necropolis_corrupted_item_implicit_chance_+%":
                            corruptImplicitChance += scaled;
                            break;
                        case "necropolis_add_elder_or_shaper_influence":
                            if (scaled > 0) shaperOrElder = true;
                            break;
                        case "necropolis_add_conqueror_influence":
                            if (scaled > 0) conqueror = true;
                            break;
                        default:
                            if (statId.StartsWith("necropolis_unique_", StringComparison.Ordinal))
                            {
                                string fam = ExtractUniqueFamily(statId);
                                AddDict(uniqueVotes, fam, 25.0 * mult);
                            }
                            else if (statId.Contains("exclusive", StringComparison.OrdinalIgnoreCase) ||
                                     statId.Contains("haunted", StringComparison.OrdinalIgnoreCase))
                            {
                                exclusiveModRating += sv.Value > 0 ? scaled : 50.0 * mult;
                                matchedExclusive = true;
                            }
                            else if (statId.Contains("replace_with_random_mod", StringComparison.OrdinalIgnoreCase))
                            {
                                double aoeMult = statId.Contains("aoe", StringComparison.OrdinalIgnoreCase) ||
                                                 (modDef?.Id.Contains("AOE", StringComparison.OrdinalIgnoreCase) ?? false)
                                    ? 1.0 + node.AdjacentSlotIds.Count(graves.ContainsKey) * 0.25
                                    : 1.0;
                                replaceRandomModChance += (sv.Value > 0 ? scaled : 100.0 * mult) * aoeMult;
                                matchedReplace = true;
                            }
                            else if (statId.Contains("sell_price", StringComparison.OrdinalIgnoreCase))
                            {
                                hasSellPriceMod = true;
                                matchedSellPrice = true;
                            }
                            else if (statId.StartsWith("necropolis_craft_is_", StringComparison.Ordinal) ||
                                     statId.Contains("matching_monster", StringComparison.OrdinalIgnoreCase))
                            {
                                specialFlags.Add(statId);
                                matchedSpecialBase = true;
                            }
                            break;
                    }
                }
            }

            // Fallback by CraftingMod Id when stat names vary or Stats array is empty.
            string mId = modDef?.Id ?? coffin.CraftingModId;
            if (!matchedNotConsumed && TryMatchCorpseNotConsumedModId(mId, out string? fallbackPreserve))
                AddDict(corpseNotConsumedChance, fallbackPreserve!, 20.0 * mult);
            if (!matchedExclusive && mId.StartsWith("ExclusiveMods", StringComparison.OrdinalIgnoreCase))
                exclusiveModRating += (mId.EndsWith("2", StringComparison.Ordinal) ? 100.0 : 50.0) * mult;
            if (!matchedReplace && mId.StartsWith("ReplaceWithRandomMod", StringComparison.OrdinalIgnoreCase))
            {
                double aoeMult = mId.Contains("AOE", StringComparison.OrdinalIgnoreCase)
                    ? 1.0 + node.AdjacentSlotIds.Count(graves.ContainsKey) * 0.25
                    : 1.0;
                replaceRandomModChance += 100.0 * mult * aoeMult;
            }
            if (!matchedSellPrice && mId.Equals("SellPriceImplicitIf2MatchingMonsters", StringComparison.OrdinalIgnoreCase))
                hasSellPriceMod = true;
            if (!matchedSpecialBase && IsSpecialBaseModId(mId))
                specialFlags.Add(mId);
        }

        int avgLevel = Math.Clamp((int)Math.Round((double)levelSum / graves.Count), 1, 100);
        int finalItemLevel = Math.Clamp(avgLevel + (int)Math.Round(itemLevelBonus), 1, 100);

        // 3. Resolve target archetype (explicit override > special flag > voted archetype > BodyArmour fallback).
        var (targetTypeRow, targetTypeName) = ResolveTargetArchetype(
            catalog, overrideArchetype, archetypeVotes, specialFlags);

        string? uniqueFamily = null;
        double uniqueChance = 0;
        if (uniqueVotes.Count > 0)
        {
            var bestUnique = uniqueVotes.OrderByDescending(kv => kv.Value).First();
            uniqueFamily = bestUnique.Key;
            uniqueChance = Math.Clamp(bestUnique.Value, 0.0, 100.0);
        }

        return new CraftSummary(
            CorpseCount: graves.Count,
            AverageCorpseLevel: avgLevel,
            FinalItemLevel: finalItemLevel,
            TargetCraftItemTypeRow: targetTypeRow,
            TargetCraftItemTypeName: targetTypeName,
            StrRequirementDelta: strDelta,
            DexRequirementDelta: dexDelta,
            IntRequirementDelta: intDelta,
            ExplicitModDelta: (int)Math.Round(explicitDelta),
            GlobalTierRating: globalTierRating,
            TagTierRating: tagTierRating,
            TagWeightBonusPct: tagWeightBonus,
            TagCondensingPct: tagCondensing,
            PrefixWeightBonusPct: prefixWeightBonus,
            SuffixWeightBonusPct: suffixWeightBonus,
            ExplicitValueRerolls: Math.Clamp((int)Math.Round(explicitValueRerolls), 0, 20),
            BaseDefenceRerolls: Math.Clamp((int)Math.Round(baseDefenceRerolls), 0, 20),
            ImplicitRerolls: Math.Clamp((int)Math.Round(implicitRerolls), 0, 20),
            SocketRerolls: Math.Clamp((int)Math.Round(socketRerolls), 0, 500),
            LinkRerolls: Math.Clamp((int)Math.Round(linkRerolls), 0, 500),
            MinLinkedSockets: maxLinkedCap > 0 ? Math.Clamp((int)Math.Round(addedLinkedSockets), 0, maxLinkedCap) : 0,
            RollBaseHigherLevelCount: Math.Clamp((int)Math.Round(rollBaseHigherLevel), 0, 20),
            QualityBonus: Math.Clamp((int)Math.Round(qualityBonus), 0, 30),
            FractureChancePct: Math.Max(0.0, fractureChance),
            AdditionalCopyChancePct: Math.Max(0.0, additionalCopyChance),
            SplitChancePct: Math.Clamp(splitChance, 0.0, 100.0),
            MirrorChancePct: Math.Clamp(mirrorChance, 0.0, 100.0),
            CorruptItem: corruptItem,
            CorruptedImplicitChancePct: corruptItem ? Math.Clamp(50.0 + corruptImplicitChance, 0.0, 100.0) : 0.0,
            AddShaperOrElderInfluence: shaperOrElder,
            AddConquerorInfluence: conqueror,
            UniqueCraftChancePct: uniqueChance,
            UniqueFamily: uniqueFamily,
            SpecialBaseFlags: specialFlags,
            GraveEffects: graveEffects,
            CorpseNotConsumedChancePct: corpseNotConsumedChance,
            ExclusiveModRating: exclusiveModRating,
            ReplaceWithRandomModChancePct: replaceRandomModChance,
            AddSellPriceImplicit: hasSellPriceMod && maxMatchingMonsterCount >= 2,
            MaxMatchingMonsterCount: maxMatchingMonsterCount);
    }

    /// <summary>
    /// Returns the top <paramref name="topN"/> most probable base item types with their percentage probabilities.
    /// </summary>
    public static IReadOnlyList<BasePreviewEntry> PreviewTopBases(
        CraftSummary summary,
        NecropolisCatalogSnapshot catalog,
        ItemCatalog itemCatalog,
        int topN = 5)
    {
        var weighted = BuildWeightedBasePool(summary, catalog, itemCatalog);
        if (weighted.Count == 0)
            return [];

        double total = weighted.Sum(w => w.Weight);
        if (total <= 0)
            return [];

        return weighted
            .OrderByDescending(w => w.Weight)
            .Take(Math.Max(1, topN))
            .Select(w => new BasePreviewEntry(w.BaseType, Math.Round(w.Weight * 100.0 / total, 2)))
            .ToArray();
    }

    public static int GetMaxPossibleSockets(IEnumerable<ItemCatalog.BaseType> baseTypes, int finalItemLevel)
    {
        int max = 0;
        byte ilvl = (byte)Math.Clamp(finalItemLevel, 1, 100);
        foreach (var baseType in baseTypes)
        {
            var dummy = ItemCatalog.Create(baseType) with { ItemLevel = ilvl };
            int cap = CurrencyEffects.MaximumSockets(dummy, baseType);
            if (cap > max) max = cap;
        }
        return max;
    }

    /// <summary>
    /// Executes the Necropolis craft and returns 1 or more generated <see cref="Item"/> instances.
    /// </summary>
    public static NecropolisCraftResult ExecuteCraft(
        IReadOnlyDictionary<int, NecropolisCoffinData> graves,
        NecropolisCatalogSnapshot catalog,
        ItemCatalog itemCatalog,
        ItemRolls itemRolls,
        UniqueCatalog uniqueCatalog,
        Random rng,
        string? overrideArchetype = null,
        double adjacencyEffectMultiplier = 1.0)
    {
        var summary = ComputeSummary(graves, catalog, overrideArchetype, adjacencyEffectMultiplier);
        var weightedBases = BuildWeightedBasePool(summary, catalog, itemCatalog);
        if (weightedBases.Count == 0)
            throw new InvalidOperationException($"No eligible base items found for archetype '{summary.TargetCraftItemTypeName}' at iLvl {summary.FinalItemLevel}.");

        int totalToMake = 1 + (int)(summary.AdditionalCopyChancePct / 100.0);
        if (rng.NextDouble() * 100.0 < (summary.AdditionalCopyChancePct % 100.0))
            totalToMake++;

        var output = new List<Item>(totalToMake * 2);
        for (int n = 0; n < totalToMake; n++)
        {
            var baseType = RollBaseType(weightedBases, summary.RollBaseHigherLevelCount, rng);

            Item? crafted = null;
            if (summary.UniqueCraftChancePct > 0 && rng.NextDouble() * 100.0 < summary.UniqueCraftChancePct)
            {
                crafted = TryCreateFamilyUnique(summary, uniqueCatalog, rng);
                if (crafted is not null && !crafted.Corrupted && itemCatalog.ByHash(crafted.TypeHash) is { } uniqueBase &&
                    (summary.MinLinkedSockets > 0 || summary.SocketRerolls > 0 || summary.LinkRerolls > 0))
                {
                    crafted = ApplySocketsAndLinks(crafted, uniqueBase, summary, itemCatalog, rng);
                }
            }

            crafted ??= CreateRareItem(baseType, summary, itemCatalog, itemRolls, rng);

            // Split mutation (only on non-corrupted, non-mirrored rares with >= 2 explicits).
            if (summary.SplitChancePct > 0 && !crafted.Corrupted && !crafted.Mirrored && !crafted.Split &&
                crafted.Rarity == ItemRarity.Rare && rng.NextDouble() * 100.0 < summary.SplitChancePct)
            {
                var (a, b) = SplitItem(crafted, itemRolls, baseType, rng);
                output.Add(a);
                if (b is not null) output.Add(b);

                if (summary.MirrorChancePct > 0 && !a.Corrupted && rng.NextDouble() * 100.0 < summary.MirrorChancePct)
                    output.Add(a with { Mirrored = true });
                continue;
            }

            output.Add(crafted);

            // Mirror mutation.
            if (summary.MirrorChancePct > 0 && !crafted.Corrupted && !crafted.Mirrored &&
                crafted.Rarity != ItemRarity.Unique && rng.NextDouble() * 100.0 < summary.MirrorChancePct)
            {
                output.Add(crafted with { Mirrored = true });
            }
        }

        var preservedSlots = new HashSet<int>();
        if (summary.CorpseNotConsumedChancePct.Count > 0)
        {
            foreach (var (slotId, coffin) in graves)
            {
                // A full set of preservation modifiers must not fund unlimited crafts.
                if (catalog.CraftingModByRow.GetValueOrDefault(coffin.CraftingModRow)?.CorpsesNotConsumed == true)
                    continue;
                if (summary.CorpseNotConsumedChancePct.TryGetValue(coffin.CorpseType, out double pct) &&
                    pct > 0 && rng.NextDouble() * 100.0 < Math.Clamp(pct, 0.0, 100.0))
                {
                    preservedSlots.Add(slotId);
                }
            }
        }

        return new NecropolisCraftResult(summary, output, preservedSlots);
    }

    /// <summary>
    /// Runs <paramref name="iterations"/> dry Monte Carlo craft simulations using the exact same
    /// base pool, mod pool weights, Tier Rating culling, Scarcer/Prefix/Suffix multipliers,
    /// Explicit Modifier Count, and ModGroup mutual-exclusion rules as <see cref="ExecuteCraft"/>,
    /// without creating items or touching the database.
    /// </summary>
    public static MorgueSimulationDto? SimulateCraft(
        CraftSummary summary,
        NecropolisCatalogSnapshot catalog,
        ItemCatalog itemCatalog,
        ItemRolls itemRolls,
        int iterations = 200)
    {
        if (summary.CorpseCount <= 0 || iterations <= 0)
            return null;

        var boostedTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var trackedTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (tag, bonus) in summary.TagWeightBonusPct)
        {
            if (bonus > 0.01) boostedTags.Add(tag);
            if (Math.Abs(bonus) > 0.01) trackedTags.Add(tag);
        }
        foreach (var (tag, tr) in summary.TagTierRating)
        {
            if (tr > 0.01)
            {
                boostedTags.Add(tag);
                trackedTags.Add(tag);
            }
        }
        foreach (var (tag, cond) in summary.TagCondensingPct)
        {
            if (cond > 0.01) trackedTags.Add(tag);
        }

        var weightedBases = BuildWeightedBasePool(summary, catalog, itemCatalog);
        if (weightedBases.Count == 0)
            return null;

        string[] tagList = trackedTags.ToArray();
        string[] normalizedTags = new string[tagList.Length];
        for (int t = 0; t < tagList.Length; t++)
            normalizedTags[t] = NormalizeCraftingTag(tagList[t]);

        int[] count1Plus = new int[tagList.Length];
        int[] count2Plus = new int[tagList.Length];
        int[] count3Plus = new int[tagList.Length];
        int[] baselineCount1Plus = new int[tagList.Length];
        int[] perIterCounts = new int[tagList.Length];
        long totalExplicitMods = 0;

        // Pre-allocate reusable buffers outside the 200-iteration simulation loop
        var chosenBuffer = new List<ModCatalog.Mod>(8);
        var usedHashesBuffer = new HashSet<uint>(8);
        var usedFamiliesBuffer = new HashSet<int>(16);

        var poolCache = new Dictionary<(int BaseRow, ItemInfluence Influences), (List<(ModCatalog.Mod Mod, double Weight)> Pool, int MaxPrefix, int MaxSuffix)>();
        var baselinePoolCache = new Dictionary<int, (List<(ModCatalog.Mod Mod, double Weight)> Pool, int MaxPrefix, int MaxSuffix)>();
        Dictionary<int, List<ModCatalog.Mod>>? extendedByBase = summary.ReplaceWithRandomModChancePct > 0
            ? new Dictionary<int, List<ModCatalog.Mod>>()
            : null;

        var emptyTagDict = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var baselineSummary = summary with
        {
            GlobalTierRating = 0,
            ExplicitModDelta = 0,
            PrefixWeightBonusPct = 0,
            SuffixWeightBonusPct = 0,
            ExclusiveModRating = 0,
            ReplaceWithRandomModChancePct = 0,
            AddShaperOrElderInfluence = false,
            AddConquerorInfluence = false,
            TagWeightBonusPct = emptyTagDict,
            TagTierRating = emptyTagDict,
            TagCondensingPct = emptyTagDict,
        };

        int seed = HashCode.Combine(
            summary.CorpseCount,
            summary.FinalItemLevel,
            summary.TargetCraftItemTypeRow,
            summary.ExplicitModDelta,
            summary.GlobalTierRating,
            tagList.Length,
            summary.GraveEffects.Count);
        var rng = new Random(seed);
        var baselineRng = new Random(seed ^ 0x51F1A5E);

        for (int iter = 0; iter < iterations; iter++)
        {
            var baseType = RollBaseType(weightedBases, summary.RollBaseHigherLevelCount, rng);

            ItemInfluence influences = RollInfluences(summary, rng);

            var cacheKey = (baseType.Row, influences);
            if (!poolCache.TryGetValue(cacheKey, out var cachedPool))
            {
                var dummy = ItemCatalog.Create(baseType) with
                {
                    ItemLevel = (byte)summary.FinalItemLevel,
                    Rarity = ItemRarity.Rare,
                    Identified = true,
                    Influences = influences,
                };
                var rawPool = itemRolls.Pool(baseType, summary.FinalItemLevel, influences);
                var weightedPool = ApplyModPoolModifiers(rawPool, summary, baseType, itemCatalog);
                var (maxPrefix, maxSuffix) = itemRolls.RareMaxAffixes(dummy);
                cachedPool = (weightedPool, maxPrefix, maxSuffix);
                poolCache[cacheKey] = cachedPool;
            }

            List<ModCatalog.Mod>? extendedMods = null;
            if (extendedByBase is not null && !extendedByBase.TryGetValue(baseType.Row, out extendedMods))
            {
                extendedMods = BuildExtendedDomainMods(itemCatalog, baseType, summary.FinalItemLevel);
                extendedByBase[baseType.Row] = extendedMods;
            }

            var chosen = RollExplicitModDefs(
                baseType,
                summary,
                itemCatalog,
                cachedPool.Pool,
                cachedPool.MaxPrefix,
                cachedPool.MaxSuffix,
                rng,
                extendedMods,
                chosenBuffer,
                usedHashesBuffer,
                usedFamiliesBuffer);

            totalExplicitMods += chosen.Count;
            Array.Clear(perIterCounts);
            for (int m = 0; m < chosen.Count; m++)
            {
                var mod = chosen[m];
                for (int t = 0; t < normalizedTags.Length; t++)
                {
                    if (ModHasNormalizedTag(mod, normalizedTags[t]))
                        perIterCounts[t]++;
                }
            }

            for (int t = 0; t < tagList.Length; t++)
            {
                int c = perIterCounts[t];
                if (c >= 1) count1Plus[t]++;
                if (c >= 2) count2Plus[t]++;
                if (c >= 3) count3Plus[t]++;
            }

            // Clean baseline roll (same base type, no coffin modifiers)
            if (!baselinePoolCache.TryGetValue(baseType.Row, out var baseCached))
            {
                var dummyBase = ItemCatalog.Create(baseType) with
                {
                    ItemLevel = (byte)summary.FinalItemLevel,
                    Rarity = ItemRarity.Rare,
                    Identified = true,
                    Influences = ItemInfluence.None,
                };
                var rawBasePool = itemRolls.Pool(baseType, summary.FinalItemLevel, ItemInfluence.None);
                var cleanPool = new List<(ModCatalog.Mod, double)>(rawBasePool.Count);
                foreach (var (m, w) in rawBasePool)
                {
                    if (w > 0) cleanPool.Add((m, w));
                }
                var (maxPrefix, maxSuffix) = itemRolls.RareMaxAffixes(dummyBase);
                baseCached = (cleanPool, maxPrefix, maxSuffix);
                baselinePoolCache[baseType.Row] = baseCached;
            }

            var baselineChosen = RollExplicitModDefs(
                baseType,
                baselineSummary,
                itemCatalog,
                baseCached.Pool,
                baseCached.MaxPrefix,
                baseCached.MaxSuffix,
                baselineRng,
                null,
                chosenBuffer,
                usedHashesBuffer,
                usedFamiliesBuffer);

            Array.Clear(perIterCounts);
            for (int m = 0; m < baselineChosen.Count; m++)
            {
                var mod = baselineChosen[m];
                for (int t = 0; t < normalizedTags.Length; t++)
                {
                    if (ModHasNormalizedTag(mod, normalizedTags[t]))
                        perIterCounts[t]++;
                }
            }
            for (int t = 0; t < tagList.Length; t++)
            {
                if (perIterCounts[t] >= 1) baselineCount1Plus[t]++;
            }
        }

        var tagOdds = new List<MorgueTagSimOddsDto>(tagList.Length);
        for (int t = 0; t < tagList.Length; t++)
        {
            tagOdds.Add(new MorgueTagSimOddsDto(
                Tag: tagList[t],
                Chance1PlusPct: Math.Round(count1Plus[t] * 100.0 / iterations, 1),
                Chance2PlusPct: Math.Round(count2Plus[t] * 100.0 / iterations, 1),
                Chance3PlusPct: Math.Round(count3Plus[t] * 100.0 / iterations, 1),
                BaselineChance1PlusPct: Math.Round(baselineCount1Plus[t] * 100.0 / iterations, 1)));
        }

        tagOdds.Sort((a, b) =>
        {
            int c1 = b.Chance1PlusPct.CompareTo(a.Chance1PlusPct);
            if (c1 != 0) return c1;
            int c2 = b.Chance2PlusPct.CompareTo(a.Chance2PlusPct);
            return c2 != 0 ? c2 : string.Compare(a.Tag, b.Tag, StringComparison.OrdinalIgnoreCase);
        });

        return new MorgueSimulationDto(
            Iterations: iterations,
            AvgExplicitMods: Math.Round(totalExplicitMods / (double)iterations, 1),
            TagOdds: tagOdds);
    }

    static List<ModCatalog.Mod> RollExplicitModDefs(
        ItemCatalog.BaseType baseType,
        CraftSummary summary,
        ItemCatalog itemCatalog,
        List<(ModCatalog.Mod Mod, double Weight)> weightedPool,
        int maxPrefix,
        int maxSuffix,
        Random rng,
        List<ModCatalog.Mod>? extendedModsCache = null,
        List<ModCatalog.Mod>? chosenBuffer = null,
        HashSet<uint>? usedHashesBuffer = null,
        HashSet<int>? usedFamiliesBuffer = null)
    {
        int baseCount = baseType.Class.Contains("Jewel", StringComparison.OrdinalIgnoreCase)
            ? (rng.NextDouble() < 0.65 ? 3 : 4)
            : (rng.NextDouble() < 0.667 ? 4 : rng.NextDouble() < 0.75 ? 5 : 6);
        int targetExplicits = Math.Clamp(baseCount + summary.ExplicitModDelta, 1, maxPrefix + maxSuffix);

        var chosen = chosenBuffer ?? new List<ModCatalog.Mod>(targetExplicits);
        chosen.Clear();
        var usedHashes = usedHashesBuffer ?? new HashSet<uint>();
        usedHashes.Clear();
        var usedFamilies = usedFamiliesBuffer ?? new HashSet<int>();
        usedFamilies.Clear();
        int prefixes = 0, suffixes = 0;

        bool Fits(ModCatalog.Mod mod)
        {
            if (mod.GenerationType == ItemRolls.Prefix ? prefixes >= maxPrefix : suffixes >= maxSuffix)
                return false;
            if (usedHashes.Contains(mod.Hash))
                return false;
            foreach (int fam in mod.Families)
                if (usedFamilies.Contains(fam))
                    return false;
            return true;
        }

        while (chosen.Count < targetExplicits)
        {
            double totalWeight = 0;
            for (int i = 0; i < weightedPool.Count; i++)
            {
                if (Fits(weightedPool[i].Mod))
                    totalWeight += weightedPool[i].Weight;
            }
            if (totalWeight <= 0) break;

            double pick = rng.NextDouble() * totalWeight;
            ModCatalog.Mod? picked = null;
            for (int i = 0; i < weightedPool.Count; i++)
            {
                var entry = weightedPool[i];
                if (!Fits(entry.Mod)) continue;
                picked = entry.Mod;
                if (pick < entry.Weight) break;
                pick -= entry.Weight;
            }
            if (picked is null) break;

            chosen.Add(picked);
            usedHashes.Add(picked.Hash);
            if (picked.GenerationType == ItemRolls.Prefix) prefixes++;
            else if (picked.GenerationType == ItemRolls.Suffix) suffixes++;
            foreach (int fam in picked.Families) usedFamilies.Add(fam);
        }

        // Replace With Random Mod (from extended mod pool ignoring tag restrictions)
        if (summary.ReplaceWithRandomModChancePct > 0 && chosen.Count > 0)
        {
            int replaceCount = (int)(summary.ReplaceWithRandomModChancePct / 100.0);
            if (rng.NextDouble() * 100.0 < (summary.ReplaceWithRandomModChancePct % 100.0))
                replaceCount++;
            replaceCount = Math.Min(replaceCount, chosen.Count);

            if (replaceCount > 0)
            {
                var extendedMods = extendedModsCache ?? BuildExtendedDomainMods(itemCatalog, baseType, summary.FinalItemLevel);

                for (int r = 0; r < replaceCount && extendedMods.Count > 0; r++)
                {
                    int idx = rng.Next(chosen.Count);
                    var oldMod = chosen[idx];
                    var candidates = extendedMods
                        .Where(m => m.GenerationType == oldMod.GenerationType &&
                                    !usedHashes.Contains(m.Hash) &&
                                    !m.Families.Any(f => usedFamilies.Contains(f) && !oldMod.Families.Contains(f)))
                        .ToList();
                    if (candidates.Count == 0)
                        continue;

                    long totalCandWeight = 0;
                    foreach (var c in candidates)
                        totalCandWeight += Math.Max(0, c.WeightFor(baseType.Tags));
                    if (totalCandWeight <= 0)
                        continue;

                    long pickCand = rng.NextInt64(totalCandWeight);
                    var replacement = candidates[0];
                    foreach (var c in candidates)
                    {
                        int cw = Math.Max(0, c.WeightFor(baseType.Tags));
                        if (pickCand < cw)
                        {
                            replacement = c;
                            break;
                        }
                        pickCand -= cw;
                    }
                    usedHashes.Remove(oldMod.Hash);
                    foreach (int fam in oldMod.Families) usedFamilies.Remove(fam);
                    chosen[idx] = replacement;
                    usedHashes.Add(replacement.Hash);
                    foreach (int fam in replacement.Families) usedFamilies.Add(fam);
                }
            }
        }

        return chosen;
    }

    static Item CreateRareItem(
        ItemCatalog.BaseType baseType,
        CraftSummary summary,
        ItemCatalog itemCatalog,
        ItemRolls itemRolls,
        Random rng)
    {
        var item = ItemCatalog.Create(baseType) with
        {
            ItemLevel = (byte)summary.FinalItemLevel,
            Rarity = ItemRarity.Rare,
            Identified = true,
        };

        // 1. Quality
        if (summary.QualityBonus > 0 && baseType.Components.Contains("Quality"))
            item = item with { Quality = (byte)Math.Clamp(summary.QualityBonus, 0, 30) };

        // 2. Base defence roll (lucky rerolls)
        if (baseType.Components.Contains("Armour"))
        {
            byte bestRoll = (byte)rng.Next(0, Item.MaximumDefenceBaseRoll + 1);
            for (int r = 0; r < summary.BaseDefenceRerolls; r++)
            {
                byte candidate = (byte)rng.Next(0, Item.MaximumDefenceBaseRoll + 1);
                if (candidate > bestRoll) bestRoll = candidate;
            }
            item = item with { DefenceBaseRoll = bestRoll };
        }

        // 3. Influence
        ItemInfluence influences = RollInfluences(summary, rng);
        item = item with { Influences = influences };

        // 4. Implicits (lucky rerolls if any)
        if (summary.ImplicitRerolls > 0 && baseType.Implicits is { Count: > 0 } implicitDefs)
        {
            var rerolledImplicits = new List<ItemMod>(implicitDefs.Count);
            foreach (var imp in implicitDefs)
                rerolledImplicits.Add(RollBestModValues(imp, ModSection.Implicit, summary.ImplicitRerolls, rng));
            var nonImplicits = item.Mods.Where(m => m.Section != ModSection.Implicit);
            item = item with { Mods = [.. rerolledImplicits, .. nonImplicits] };
        }

        // 4b. Sell price implicit if >= 2 matching monsters
        if (summary.AddSellPriceImplicit)
        {
            var sellImp = itemCatalog.Mods.All.FirstOrDefault(m =>
                m.GenerationType == 3 &&
                (m.Id.Contains("SellPrice", StringComparison.OrdinalIgnoreCase) ||
                 m.Id.Contains("VendorPrice", StringComparison.OrdinalIgnoreCase)));
            if (sellImp is not null)
            {
                var rolledImp = sellImp.Roll(ModSection.Implicit, rng);
                item = item with { Mods = [rolledImp, .. item.Mods] };
            }
        }

        // 5. Explicit affixes
        var rawPool = itemRolls.Pool(baseType, summary.FinalItemLevel, influences);
        var weightedPool = ApplyModPoolModifiers(rawPool, summary, baseType, itemCatalog);

        var (maxPrefix, maxSuffix) = itemRolls.RareMaxAffixes(item);
        var chosen = RollExplicitModDefs(baseType, summary, itemCatalog, weightedPool, maxPrefix, maxSuffix, rng);

        // Order prefixes first, then suffixes, and roll lucky values.
        var rolledExplicits = chosen
            .OrderBy(m => m.GenerationType)
            .Select(m => RollBestModValues(m, ModSection.Explicit, summary.ExplicitValueRerolls, rng))
            .ToList();

        // 6. Fractured modifiers (moved to the front of explicits)
        byte fracturedCount = 0;
        if (summary.FractureChancePct > 0 && rolledExplicits.Count > 0 && baseType.CanBeFractured)
        {
            int fracTarget = (int)(summary.FractureChancePct / 100.0);
            if (rng.NextDouble() * 100.0 < (summary.FractureChancePct % 100.0))
                fracTarget++;
            fracTarget = Math.Min(fracTarget, rolledExplicits.Count);

            if (fracTarget > 0)
            {
                for (int i = 0; i < fracTarget; i++)
                {
                    int swapIdx = rng.Next(i, rolledExplicits.Count);
                    (rolledExplicits[i], rolledExplicits[swapIdx]) = (rolledExplicits[swapIdx], rolledExplicits[i]);
                }
                fracturedCount = (byte)fracTarget;
            }
        }

        var existingNonExplicit = item.Mods.Where(m => m.Section != ModSection.Explicit);
        item = item with
        {
            Mods = [.. existingNonExplicit, .. rolledExplicits],
            FracturedCount = fracturedCount,
            NameWords = itemRolls.RareName(baseType, rng),
        };

        // 7. Sockets and Links
        item = ApplySocketsAndLinks(item, baseType, summary, itemCatalog, rng);

        // 8. Corruption
        if (summary.CorruptItem)
        {
            item = item with { Corrupted = true };
            if (rng.NextDouble() * 100.0 < summary.CorruptedImplicitChancePct &&
                itemRolls.RollCorruptedImplicit(baseType, summary.FinalItemLevel, rng) is { } corruptImp)
            {
                var withoutImp = item.Mods.Where(m => m.Section != ModSection.Implicit);
                item = item with { Mods = [corruptImp, .. withoutImp] };
            }
        }

        return item;
    }

    static string GetModGroupStem(string id)
    {
        int end = id.Length;
        while (end > 0 && id[end - 1] == '_')
            end--;
        while (end > 0 && char.IsAsciiDigit(id[end - 1]))
            end--;
        return end == id.Length ? id : id[..end];
    }

    static void ComputeFamilyTierCulling(
        IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> rawPool,
        CraftSummary summary,
        Action<List<ModCatalog.Mod>, int> onFamilyCulled)
    {
        if (summary.GlobalTierRating <= 0 && summary.TagTierRating.Count == 0)
            return;

        var byGroup = new Dictionary<(int GenType, int Family, string Stem), List<ModCatalog.Mod>>();
        foreach (var (mod, _) in rawPool)
        {
            int fam = mod.Families.Count > 0 ? mod.Families[0] : 0;
            var key = (mod.GenerationType, fam, GetModGroupStem(mod.Id));
            if (!byGroup.TryGetValue(key, out var list))
            {
                list = [];
                byGroup[key] = list;
            }
            list.Add(mod);
        }

        foreach (var list in byGroup.Values)
        {
            if (list.Count <= 1) continue;
            list.Sort((a, b) => a.Level.CompareTo(b.Level));

            double maxRating = summary.GlobalTierRating;
            foreach (var mod in list)
            {
                foreach (string tag in mod.Tags)
                {
                    if (summary.TagTierRating.TryGetValue(tag, out double tr) && tr > maxRating)
                        maxRating = tr;
                }
            }
            if (maxRating <= 0) continue;

            double cullFraction = Math.Clamp(maxRating / (maxRating + 200.0), 0.0, 0.85);
            int cullCount = (int)Math.Floor((list.Count - 1) * cullFraction);
            if (cullCount > 0)
                onFamilyCulled(list, cullCount);
        }
    }

    public static (string? GlobalHint, Dictionary<string, string> TagHints) ComputeTierCutHints(
        CraftSummary summary,
        IReadOnlyList<BasePreviewEntry> topBases,
        ItemCatalog itemCatalog,
        ItemRolls itemRolls)
    {
        var tagHints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (topBases.Count == 0 || (summary.GlobalTierRating <= 0 && summary.TagTierRating.Count == 0))
            return (null, tagHints);

        var influencesToCheck = new List<ItemInfluence> { ItemInfluence.None };
        if (summary.AddShaperOrElderInfluence)
        {
            influencesToCheck.Add(ItemInfluence.Shaper);
            influencesToCheck.Add(ItemInfluence.Elder);
        }
        if (summary.AddConquerorInfluence)
            influencesToCheck.AddRange(ConquerorInfluences);

        var globalThresholds = new List<int>();
        var tagThresholds = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in topBases)
        {
            foreach (var inf in influencesToCheck)
            {
                var rawPool = itemRolls.Pool(entry.BaseType, summary.FinalItemLevel, inf);
                var weightedPool = ApplyModPoolModifiers(rawPool, summary, entry.BaseType, itemCatalog);
                if (weightedPool.Count == 0)
                    continue;

                var survivingRaw = new List<(ModCatalog.Mod Mod, int Weight)>(weightedPool.Count);
                foreach (var (m, w) in weightedPool)
                    survivingRaw.Add((m, Math.Max(1, (int)Math.Round(w))));

                ComputeFamilyTierCulling(survivingRaw, summary, (list, cullCount) =>
                {
                    int bestCulledTier = list.Count - cullCount + 1;
                    globalThresholds.Add(bestCulledTier);

                    var familyTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var mod in list)
                    {
                        foreach (string tag in mod.Tags)
                            familyTags.Add(tag);
                    }

                    foreach (string tag in familyTags)
                    {
                        if (summary.GlobalTierRating <= 0 && !summary.TagTierRating.ContainsKey(tag))
                            continue;
                        if (!tagThresholds.TryGetValue(tag, out var set))
                        {
                            set = [];
                            tagThresholds[tag] = set;
                        }
                        set.Add(bestCulledTier);
                    }
                });
            }
        }

        string? globalHint = summary.GlobalTierRating > 0
            ? FormatGlobalTierCutRanges(globalThresholds, summary.GlobalTierRating)
            : null;
        foreach (var (tag, rating) in summary.TagTierRating)
        {
            if (rating <= 0.01) continue;
            tagHints[tag] = tagThresholds.TryGetValue(tag, out var set)
                ? FormatTagTierCutThreshold(set)
                : "cuts none";
        }
        return (globalHint, tagHints);
    }

    static string FormatTagTierCutThreshold(HashSet<int> thresholds)
    {
        if (thresholds.Count == 0)
            return "cuts none";

        int minT = int.MaxValue;
        int maxT = int.MinValue;
        foreach (int t in thresholds)
        {
            if (t < minT) minT = t;
            if (t > maxT) maxT = t;
        }
        return minT == maxT ? $"cuts up to T{minT}" : $"cuts up to T{minT}-T{maxT}";
    }

    static string FormatGlobalTierCutRanges(List<int> thresholds, double globalRating)
    {
        if (thresholds.Count == 0)
            return "cuts none";

        thresholds.Sort();
        int medianT = thresholds[thresholds.Count / 2];
        double pct = Math.Clamp(globalRating / (globalRating + 200.0), 0.0, 0.85) * 100.0;
        return $"cuts up to ~T{medianT} / ~{pct:0}% lowest tiers";
    }

    static List<(ModCatalog.Mod Mod, double Weight)> ApplyModPoolModifiers(
        IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> rawPool,
        CraftSummary summary,
        ItemCatalog.BaseType baseType,
        ItemCatalog itemCatalog)
    {
        // Group mods by primary family to apply Tier Rating culling of lowest tiers.
        var culledByTier = new HashSet<uint>();
        ComputeFamilyTierCulling(rawPool, summary, (list, cullCount) =>
        {
            for (int i = 0; i < cullCount; i++)
                culledByTier.Add(list[i].Hash);
        });

        var result = new List<(ModCatalog.Mod, double)>(rawPool.Count);
        foreach (var (mod, baseWeight) in rawPool)
        {
            if (baseWeight <= 0 || culledByTier.Contains(mod.Hash))
                continue;

            double w = baseWeight * ComputeModWeightMultiplier(mod, summary);
            if (w > 0.01)
                result.Add((mod, w));
        }

        // Inject Exclusive / Haunted mods when ExclusiveModRating > 0
        if (summary.ExclusiveModRating > 0)
        {
            var existingHashes = result.Select(r => r.Item1.Hash).ToHashSet();
            double exclusiveBoost = 1.0 + summary.ExclusiveModRating / 100.0;
            foreach (var mod in itemCatalog.Mods.All)
            {
                if (mod.Domain != baseType.ModDomain ||
                    mod.GenerationType is not (ItemRolls.Prefix or ItemRolls.Suffix) ||
                    mod.Level > summary.FinalItemLevel ||
                    mod.EssenceOnly ||
                    existingHashes.Contains(mod.Hash))
                {
                    continue;
                }

                if (mod.Id.Contains("Haunted", StringComparison.OrdinalIgnoreCase) ||
                    mod.Id.Contains("Necropolis", StringComparison.OrdinalIgnoreCase))
                {
                    int spawnWeight = mod.WeightFor(baseType.Tags);
                    if (spawnWeight <= 0)
                        continue;

                    double w = spawnWeight * exclusiveBoost * ComputeModWeightMultiplier(mod, summary);
                    if (w > 0.01)
                        result.Add((mod, w));
                }
            }
        }

        return result;
    }

    static double ComputeModWeightMultiplier(ModCatalog.Mod mod, CraftSummary summary)
    {
        double mult = 1.0;

        if (mod.GenerationType == ItemRolls.Prefix && summary.PrefixWeightBonusPct != 0)
            mult *= summary.PrefixWeightBonusPct >= 0
                ? (1.0 + summary.PrefixWeightBonusPct / 100.0)
                : (100.0 / (100.0 - summary.PrefixWeightBonusPct));
        else if (mod.GenerationType == ItemRolls.Suffix && summary.SuffixWeightBonusPct != 0)
            mult *= summary.SuffixWeightBonusPct >= 0
                ? (1.0 + summary.SuffixWeightBonusPct / 100.0)
                : (100.0 / (100.0 - summary.SuffixWeightBonusPct));

        double increasedPct = 0;
        double scarcerPct = 0;
        foreach (var (tag, bonus) in summary.TagWeightBonusPct)
        {
            if (!ModHasTag(mod, tag))
                continue;
            if (bonus >= 0)
                increasedPct += bonus;
            else
                scarcerPct += -bonus;
        }
        foreach (var (tag, condPct) in summary.TagCondensingPct)
        {
            if (condPct > 0 && ModHasTag(mod, tag))
                scarcerPct += condPct;
        }

        if (scarcerPct > 0 && (1.0 / (1.0 + scarcerPct / 100.0)) <= 0.05)
            return 0.0;

        if (increasedPct > 0 || scarcerPct > 0)
            mult *= (1.0 + increasedPct / 100.0) / (1.0 + scarcerPct / 100.0);

        return mult;
    }

    static bool ModHasTag(ModCatalog.Mod mod, string rawTag) =>
        ModHasNormalizedTag(mod, NormalizeCraftingTag(rawTag));

    static bool ModHasNormalizedTag(ModCatalog.Mod mod, string normalized)
    {
        if (mod.Tags.Contains(normalized))
            return true;
        foreach (string t in mod.Tags)
        {
            if (string.Equals(t, normalized, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    static ItemInfluence RollInfluences(CraftSummary summary, Random rng)
    {
        ItemInfluence influences = ItemInfluence.None;
        if (summary.AddShaperOrElderInfluence)
            influences |= rng.Next(2) == 0 ? ItemInfluence.Shaper : ItemInfluence.Elder;
        if (summary.AddConquerorInfluence)
            influences |= ConquerorInfluences[rng.Next(ConquerorInfluences.Length)];
        return influences;
    }

    static List<ModCatalog.Mod> BuildExtendedDomainMods(ItemCatalog itemCatalog, ItemCatalog.BaseType baseType, int finalItemLevel) =>
        itemCatalog.Mods.All
            .Where(m => m.Domain == baseType.ModDomain &&
                        m.GenerationType is ItemRolls.Prefix or ItemRolls.Suffix &&
                        m.Level <= finalItemLevel &&
                        !m.EssenceOnly &&
                        m.WeightFor(baseType.Tags) > 0)
            .ToList();

    static string NormalizeCraftingTag(string tag) => tag.Trim().ToLowerInvariant() switch
    {
        "crit" or "critical" => "critical",
        "def" or "defence" or "defences" or "defense" or "defenses" => "defences",
        "res" or "resist" or "resistance" => "resistance",
        "attr" or "attribute" => "attribute",
        "phys" or "physical" => "physical",
        "ele" or "elemental" => "elemental",
        var other => other,
    };

    static ItemMod RollBestModValues(ModCatalog.Mod mod, ModSection section, int extraRerolls, Random rng)
    {
        var best = mod.Roll(section, rng);
        if (extraRerolls <= 0 || mod.Stats.Count == 0)
            return best;

        double bestScore = ScoreModRoll(mod, best);
        for (int i = 0; i < extraRerolls; i++)
        {
            var candidate = mod.Roll(section, rng);
            double score = ScoreModRoll(mod, candidate);
            if (score > bestScore)
            {
                best = candidate;
                bestScore = score;
            }
        }
        return best;
    }

    static double ScoreModRoll(ModCatalog.Mod mod, ItemMod rolled)
    {
        double sum = 0;
        int count = Math.Min(mod.Stats.Count, rolled.Values.Count);
        for (int i = 0; i < count; i++)
        {
            var (min, max) = mod.RangeAt(i);
            if (max > min)
                sum += (double)(rolled.Values[i] - min) / (max - min);
            else
                sum += 1.0;
        }
        return sum;
    }

    static Item ApplySocketsAndLinks(
        Item item,
        ItemCatalog.BaseType baseType,
        CraftSummary summary,
        ItemCatalog itemCatalog,
        Random rng)
    {
        int maxSockets = CurrencyEffects.MaximumSockets(item, baseType);
        if (maxSockets <= 0)
            return item;

        int socketCount = RollSocketCount(maxSockets, rng);
        for (int i = 0; i < summary.SocketRerolls; i++)
        {
            int c = RollSocketCount(maxSockets, rng);
            if (c > socketCount) socketCount = c;
            if (socketCount == maxSockets) break;
        }
        socketCount = Math.Max(socketCount, Math.Min(maxSockets, summary.MinLinkedSockets));

        var reqs = itemCatalog.Requirements(baseType);
        var sockets = new ItemSocket[socketCount];
        for (int i = 0; i < socketCount; i++)
            sockets[i] = new ItemSocket(SocketColours.Roll(reqs, item.ItemLevel, item.Quality, rng));

        int bestLinkSize = 1;
        if (socketCount > 1)
        {
            bestLinkSize = RollMaxLinkSize(socketCount, rng);
            for (int i = 0; i < summary.LinkRerolls; i++)
            {
                int l = RollMaxLinkSize(socketCount, rng);
                if (l > bestLinkSize) bestLinkSize = l;
                if (bestLinkSize == socketCount) break;
            }
        }
        bestLinkSize = Math.Clamp(Math.Max(bestLinkSize, summary.MinLinkedSockets), 1, socketCount);

        IReadOnlyList<byte>? links = null;
        if (bestLinkSize >= 2)
        {
            var linkGroups = new List<byte> { (byte)bestLinkSize };
            int remaining = socketCount - bestLinkSize;
            while (remaining > 0)
            {
                linkGroups.Add(1);
                remaining--;
            }
            links = linkGroups;
        }

        return item with { Sockets = sockets, Links = links };
    }

    static int RollSocketCount(int maxSockets, Random rng)
    {
        if (maxSockets <= 1) return maxSockets;
        // Standard PoE-like weighted socket distribution
        double r = rng.NextDouble();
        int count = r switch
        {
            < 0.30 => 1,
            < 0.58 => 2,
            < 0.78 => 3,
            < 0.92 => 4,
            < 0.98 => 5,
            _ => 6,
        };
        return Math.Min(count, maxSockets);
    }

    static int RollMaxLinkSize(int socketCount, Random rng)
    {
        if (socketCount <= 1) return 1;
        int link = 1;
        for (int i = 1; i < socketCount; i++)
        {
            if (rng.NextDouble() < 0.45) link++;
            else break;
        }
        return Math.Min(link, socketCount);
    }

    static (Item First, Item? Second) SplitItem(
        Item item,
        ItemRolls itemRolls,
        ItemCatalog.BaseType baseType,
        Random rng)
    {
        var nonExplicits = item.Mods.Where(m => m.Section != ModSection.Explicit).ToList();
        var explicits = item.Mods.Where(m => m.Section == ModSection.Explicit).ToList();
        if (explicits.Count < 2)
            return (item, null);

        var frac = explicits.Take(item.FracturedCount).ToList();
        var rest = explicits.Skip(item.FracturedCount).ToList();
        for (int i = rest.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (rest[i], rest[j]) = (rest[j], rest[i]);
        }

        if (rest.Count == 0) return (item, null);
        int half = rest.Count / 2;
        var firstMods = new List<ItemMod>(nonExplicits);
        firstMods.AddRange(frac);
        firstMods.AddRange(rest.Take(half));

        var secondMods = new List<ItemMod>(nonExplicits);
        secondMods.AddRange(rest.Skip(half));

        var first = item with { Mods = firstMods, Split = true };
        var second = item with
        {
            Mods = secondMods,
            FracturedCount = 0,
            Split = true,
            NameWords = itemRolls.RareName(baseType, rng),
        };
        return (first, second);
    }

    static Item? TryCreateFamilyUnique(CraftSummary summary, UniqueCatalog uniqueCatalog, Random rng)
    {
        string? name = summary.UniqueFamily switch
        {
            "Perandus" => "The Perandus Pact",
            "Phrecia" => "The Hand of Phrecia",
            "Veruso" => "Veruso's Ambition",
            "Nevalius" => "Nevalius Inheritance",
            "Grattus" => "Grattus Signet",
            _ => null,
        };
        return name is not null && uniqueCatalog.Create(name, rng) is { } item
            ? item with { ItemLevel = (byte)summary.FinalItemLevel }
            : null;
    }

    static List<(ItemCatalog.BaseType BaseType, double Weight)> BuildWeightedBasePool(
        CraftSummary summary,
        NecropolisCatalogSnapshot catalog,
        ItemCatalog itemCatalog)
    {
        var list = new List<(ItemCatalog.BaseType BaseType, double Weight)>();

        foreach (var cb in catalog.CraftBases)
        {
            if (cb.BaseItemRow is not int baseRow)
                continue;
            if (cb.CraftItemTypeRow != summary.TargetCraftItemTypeRow)
                continue;
            if (itemCatalog.Row(baseRow) is not { } baseType)
                continue;
            if (baseType.DropLevel > summary.FinalItemLevel)
                continue;
            if (!baseType.Supported || !baseType.Components.Contains("Mods"))
                continue;

            var (str, dex, @int) = itemCatalog.Requirements(baseType);
            double weight = 100.0;

            if (summary.StrRequirementDelta > 0)
                weight *= str > 0 ? (1.0 + summary.StrRequirementDelta) : (1.0 / (1.0 + summary.StrRequirementDelta));
            else if (summary.StrRequirementDelta < 0)
                weight *= str == 0 ? (1.0 + (-summary.StrRequirementDelta)) : (1.0 / (1.0 + (-summary.StrRequirementDelta)));

            if (summary.DexRequirementDelta > 0)
                weight *= dex > 0 ? (1.0 + summary.DexRequirementDelta) : (1.0 / (1.0 + summary.DexRequirementDelta));
            else if (summary.DexRequirementDelta < 0)
                weight *= dex == 0 ? (1.0 + (-summary.DexRequirementDelta)) : (1.0 / (1.0 + (-summary.DexRequirementDelta)));

            if (summary.IntRequirementDelta > 0)
                weight *= @int > 0 ? (1.0 + summary.IntRequirementDelta) : (1.0 / (1.0 + summary.IntRequirementDelta));
            else if (summary.IntRequirementDelta < 0)
                weight *= @int == 0 ? (1.0 + (-summary.IntRequirementDelta)) : (1.0 / (1.0 + (-summary.IntRequirementDelta)));

            // Slightly favor higher drop-level bases within the eligible bracket.
            weight *= 1.0 + baseType.DropLevel / 100.0;

            if (summary.SpecialBaseFlags.Count > 0 && MatchesSpecialBase(baseType, summary.SpecialBaseFlags, summary.MaxMatchingMonsterCount))
                weight *= 100.0;

            list.Add((baseType, Math.Max(0.01, weight)));
        }

        // Include special bases from ItemCatalog if not already present in CraftBases for this archetype.
        if (summary.SpecialBaseFlags.Count > 0)
        {
            var seenRows = list.Select(e => e.BaseType.Row).ToHashSet();
            foreach (var baseType in itemCatalog.All)
            {
                if (seenRows.Contains(baseType.Row) ||
                    !baseType.Supported ||
                    !baseType.Components.Contains("Mods") ||
                    baseType.DropLevel > summary.FinalItemLevel)
                {
                    continue;
                }
                if (MatchesSpecialBase(baseType, summary.SpecialBaseFlags, summary.MaxMatchingMonsterCount))
                {
                    list.Add((baseType, 10000.0 * (1.0 + baseType.DropLevel / 100.0)));
                    seenRows.Add(baseType.Row);
                }
            }
        }

        // Fallback: if DropLevel filter was too strict (e.g. level 1), include lowest DropLevel bases of that type.
        if (list.Count == 0)
        {
            int lowestLevel = int.MaxValue;
            foreach (var cb in catalog.CraftBases)
            {
                if (cb.BaseItemRow is not int baseRow || cb.CraftItemTypeRow != summary.TargetCraftItemTypeRow)
                    continue;
                if (itemCatalog.Row(baseRow) is not { Supported: true } baseType ||
                    !baseType.Components.Contains("Mods") || baseType.DropLevel > lowestLevel)
                    continue;
                if (baseType.DropLevel < lowestLevel)
                {
                    lowestLevel = baseType.DropLevel;
                    list.Clear();
                }
                list.Add((baseType, 100.0));
            }
        }

        return list;
    }

    static ItemCatalog.BaseType RollBaseType(
        IReadOnlyList<(ItemCatalog.BaseType BaseType, double Weight)> weighted,
        int extraHigherLevelRolls,
        Random rng)
    {
        ItemCatalog.BaseType PickOnce()
        {
            double total = weighted.Sum(w => w.Weight);
            double pick = rng.NextDouble() * total;
            for (int i = 0; i < weighted.Count; i++)
            {
                if (pick < weighted[i].Weight)
                    return weighted[i].BaseType;
                pick -= weighted[i].Weight;
            }
            return weighted[^1].BaseType;
        }

        var best = PickOnce();
        for (int i = 0; i < extraHigherLevelRolls; i++)
        {
            var candidate = PickOnce();
            if (candidate.DropLevel > best.DropLevel)
                best = candidate;
        }
        return best;
    }

    static (int Row, string Name) ResolveTargetArchetype(
        NecropolisCatalogSnapshot catalog,
        string? overrideArchetype,
        Dictionary<int, double> votes,
        HashSet<string> specialFlags)
    {
        if (!string.IsNullOrWhiteSpace(overrideArchetype))
        {
            string norm = NormalizeArchetypeKey(overrideArchetype);
            foreach (var ct in catalog.CraftItemTypes)
            {
                if (ct.Row > 22) continue;
                if (string.Equals(NormalizeArchetypeKey(ct.Id), norm, StringComparison.Ordinal) ||
                    string.Equals(NormalizeArchetypeKey(ct.Name), norm, StringComparison.Ordinal))
                {
                    return (ct.Row, ct.Name);
                }
            }
        }

        if (specialFlags.Any(f => f.Contains("grasping_mail", StringComparison.OrdinalIgnoreCase) ||
                                  f.Contains("sacrificial_garb", StringComparison.OrdinalIgnoreCase) ||
                                  f.Contains("ritual_armour", StringComparison.OrdinalIgnoreCase) ||
                                  f.Contains("ward_armour", StringComparison.OrdinalIgnoreCase) ||
                                  f.Equals("GraspingMail", StringComparison.OrdinalIgnoreCase) ||
                                  f.Equals("SacrificialGarb", StringComparison.OrdinalIgnoreCase) ||
                                  f.Equals("RitualArmour", StringComparison.OrdinalIgnoreCase) ||
                                  f.Equals("WardArmour", StringComparison.OrdinalIgnoreCase)))
            return (1, "Body Armour");
        if (specialFlags.Any(f => f.Contains("stygian_vise", StringComparison.OrdinalIgnoreCase) ||
                                  f.Equals("StygianVise", StringComparison.OrdinalIgnoreCase)))
            return (5, "Belt");
        if (specialFlags.Any(f => f.Contains("talisman", StringComparison.OrdinalIgnoreCase)))
            return FindArchetype(catalog, "Amulet") ?? (6, "Amulet");
        if (specialFlags.Any(f => f.Contains("minion_wand", StringComparison.OrdinalIgnoreCase) ||
                                  f.Equals("MinionWand", StringComparison.OrdinalIgnoreCase)))
            return (22, "Wand");
        if (specialFlags.Any(f => f.Contains("heist_weapon", StringComparison.OrdinalIgnoreCase) ||
                                  f.Equals("HeistWeapon", StringComparison.OrdinalIgnoreCase)))
            return (17, "One-Handed Sword");
        if (specialFlags.Any(f => f.EndsWith("_ring", StringComparison.OrdinalIgnoreCase) ||
                                  f.EndsWith("Ring", StringComparison.OrdinalIgnoreCase) ||
                                  f.Contains("RingIfMatchingMonster", StringComparison.OrdinalIgnoreCase)))
            return (7, "Ring");

        if (votes.Count > 0)
        {
            int bestRow = votes.OrderByDescending(kv => kv.Value).First().Key;
            var match = catalog.CraftItemTypes.FirstOrDefault(ct => ct.Row == bestRow);
            if (match is not null)
                return (match.Row, match.Name);
        }

        return (1, "Body Armour");
    }

    static string NormalizeArchetypeKey(string value) =>
        value.Replace("_", "", StringComparison.Ordinal)
             .Replace("-", "", StringComparison.Ordinal)
             .Replace(" ", "", StringComparison.Ordinal)
             .ToLowerInvariant();

    static bool TryMatchAdjacentCorpseStat(string statId, out string? corpseType)
    {
        corpseType = statId switch
        {
            "necropolis_adjacent_beast_corpse_effect_+%" => "Beast",
            "necropolis_adjacent_undead_corpse_effect_+%" => "Undead",
            "necropolis_adjacent_humanoid_corpse_effect_+%" => "Humanoid",
            "necropolis_adjacent_construct_corpse_effect_+%" => "Construct",
            "necropolis_adjacent_demon_corpse_effect_+%" => "Demon",
            _ => null,
        };
        return corpseType is not null;
    }

    static string ExtractUniqueFamily(string statId)
    {
        // e.g., necropolis_unique_perandus_1 -> Perandus
        var parts = statId.Split('_');
        return parts.Length >= 3 ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(parts[2]) : "Unique";
    }

    static void AddVote(Dictionary<int, double> dict, int key, double value) =>
        dict[key] = dict.GetValueOrDefault(key) + value;

    static void AddDict(Dictionary<string, double> dict, string key, double value) =>
        dict[key] = dict.GetValueOrDefault(key) + value;

    static (int Row, string Name)? FindArchetype(NecropolisCatalogSnapshot catalog, string name)
    {
        var match = catalog.CraftItemTypes.FirstOrDefault(ct => ct.Row <= 22 && ct.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return match is not null ? (match.Row, match.Name) : null;
    }

    static bool TryMatchCorpseNotConsumedStat(string statId, out string? corpseType)
    {
        corpseType = null;
        if (!statId.Contains("corpses_not_consumed", StringComparison.OrdinalIgnoreCase))
            return false;
        if (statId.Contains("beast", StringComparison.OrdinalIgnoreCase)) corpseType = "Beast";
        else if (statId.Contains("undead", StringComparison.OrdinalIgnoreCase)) corpseType = "Undead";
        else if (statId.Contains("humanoid", StringComparison.OrdinalIgnoreCase)) corpseType = "Humanoid";
        else if (statId.Contains("construct", StringComparison.OrdinalIgnoreCase)) corpseType = "Construct";
        else if (statId.Contains("demon", StringComparison.OrdinalIgnoreCase)) corpseType = "Demon";
        return corpseType is not null;
    }

    static bool TryMatchCorpseNotConsumedModId(string modId, out string? corpseType)
    {
        corpseType = modId switch
        {
            "BeastCorpsesNotConsumed" => "Beast",
            "UndeadCorpsesNotConsumed" => "Undead",
            "HumanoidCorpsesNotConsumed" => "Humanoid",
            "ConstructCorpsesNotConsumed" => "Construct",
            "DemonCorpsesNotConsumed" => "Demon",
            _ => null,
        };
        return corpseType is not null;
    }

    static bool IsSpecialBaseModId(string modId) => modId is
        "BreachRing" or "StygianVise" or "Talisman" or "BoneRing" or "MinionWand" or
        "RitualArmour" or "WardArmour" or "HeistWeapon" or "GraspingMail" or "SacrificialGarb" or
        "VermillionRingIfMatchingMonster" or "SteelRingIfMatchingMonster" or "OpalRingIfMatchingMonster" or
        "IoliteRingIfMatchingMonster" or "CeruleanRingIfMatchingMonster";

    static bool MatchesSpecialBase(ItemCatalog.BaseType baseType, IReadOnlySet<string> flags, int maxMatchingMonsterCount)
    {
        string name = baseType.Name;
        string id = baseType.Id;
        bool hasMatchingMonsters = maxMatchingMonsterCount >= 2;

        foreach (string f in flags)
        {
            if ((f.Contains("breach_ring", StringComparison.OrdinalIgnoreCase) || f.Equals("BreachRing", StringComparison.OrdinalIgnoreCase)) &&
                name.Contains("Breach Ring", StringComparison.OrdinalIgnoreCase))
                return true;
            if ((f.Contains("stygian_vise", StringComparison.OrdinalIgnoreCase) || f.Equals("StygianVise", StringComparison.OrdinalIgnoreCase)) &&
                name.Contains("Stygian Vise", StringComparison.OrdinalIgnoreCase))
                return true;
            if ((f.Contains("talisman", StringComparison.OrdinalIgnoreCase)) &&
                (name.Contains("Talisman", StringComparison.OrdinalIgnoreCase) || id.Contains("Talisman", StringComparison.OrdinalIgnoreCase)))
                return true;
            if ((f.Contains("bone_ring", StringComparison.OrdinalIgnoreCase) || f.Equals("BoneRing", StringComparison.OrdinalIgnoreCase)) &&
                name.Contains("Bone Ring", StringComparison.OrdinalIgnoreCase))
                return true;
            if ((f.Contains("minion_wand", StringComparison.OrdinalIgnoreCase) || f.Equals("MinionWand", StringComparison.OrdinalIgnoreCase)) &&
                (name.Contains("Convoking Wand", StringComparison.OrdinalIgnoreCase) ||
                 name.Contains("Calling Wand", StringComparison.OrdinalIgnoreCase) ||
                 name.Contains("Convening Wand", StringComparison.OrdinalIgnoreCase)))
                return true;
            if ((f.Contains("grasping_mail", StringComparison.OrdinalIgnoreCase) || f.Equals("GraspingMail", StringComparison.OrdinalIgnoreCase)) &&
                name.Contains("Grasping Mail", StringComparison.OrdinalIgnoreCase))
                return true;
            if ((f.Contains("sacrificial_garb", StringComparison.OrdinalIgnoreCase) || f.Equals("SacrificialGarb", StringComparison.OrdinalIgnoreCase)) &&
                name.Contains("Sacrificial Garb", StringComparison.OrdinalIgnoreCase))
                return true;
            if ((f.Contains("ward_armour", StringComparison.OrdinalIgnoreCase) || f.Equals("WardArmour", StringComparison.OrdinalIgnoreCase)) &&
                (id.Contains("Expedition", StringComparison.OrdinalIgnoreCase) || name.Contains("Runic", StringComparison.OrdinalIgnoreCase)))
                return true;
            if ((f.Contains("ritual_armour", StringComparison.OrdinalIgnoreCase) || f.Equals("RitualArmour", StringComparison.OrdinalIgnoreCase)) &&
                id.Contains("Ritual", StringComparison.OrdinalIgnoreCase))
                return true;
            if ((f.Contains("heist_weapon", StringComparison.OrdinalIgnoreCase) || f.Equals("HeistWeapon", StringComparison.OrdinalIgnoreCase)) &&
                id.Contains("Heist", StringComparison.OrdinalIgnoreCase))
                return true;

            if (hasMatchingMonsters)
            {
                if (f.Contains("vermillion", StringComparison.OrdinalIgnoreCase) && name.Contains("Vermillion Ring", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (f.Contains("steel", StringComparison.OrdinalIgnoreCase) && name.Contains("Steel Ring", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (f.Contains("opal", StringComparison.OrdinalIgnoreCase) && name.Contains("Opal Ring", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (f.Contains("iolite", StringComparison.OrdinalIgnoreCase) && name.Contains("Iolite Ring", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (f.Contains("cerulean", StringComparison.OrdinalIgnoreCase) && name.Contains("Cerulean Ring", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }
}
