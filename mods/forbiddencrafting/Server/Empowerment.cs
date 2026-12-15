// Derived from Exciting Items (excitingitems 1.1.0) by marshmellion, with fixes by evrydayjunglist and Wrathen,
// LocalExile-Mods commit cd5366c, mods/excitingitems/Server/ExcitingItems.cs. Licensed under the Apache License,
// Version 2.0.
// Modified by Gerden for Forbidden Crafting: the scaling and stat filters are Exciting Items'; the orb, its percent range,
// limit, Scourge option, ContentData record and the gem-level and granted-skill rules are new. See docs/PROVENANCE.md.
using GameServer.Core.Protocol.Instance;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalExile.Mods.ForbiddenCrafting;

/// <summary>
/// Orb of Empowerment: one explicit modifier (or, with <see cref="Rules.Scourge"/>, a Scourge one), every value of it times (1 + percent), as Exciting Items' empowered
/// modifier (its filters below are EI's own: no value that picks something, no switch, no downside). The new values
/// are the modifier's own, so they are saved with the item and moved by Siphon Orb as they are.
/// A modifier counts as empowered when a value is past what it can roll (an Exciting Items drop, or one moved here),
/// or when this orb empowered it (its values as they were and are now kept in the item's ContentData).
/// </summary>
public static class Empowerment
{
    public sealed record Rules(int Low, int High, int MaxPerItem, bool Reroll, string[] Rarities, bool Scourge = false,
        bool Reselect = false);

    /// <summary>One modifier this orb empowered: its hash, its values before and after.</summary>
    public sealed record Mark(ushort H, int[] O, int[] V);

    public const string Key = "forbiddencrafting.empowered";

    public sealed record Outcome(Item? Item, string Message);

    public static Outcome Apply(Item item, ModCatalog mods, UniqueCatalog.StatRoll? own, Rules rules, Random rng)
    {
        if (!rules.Rarities.Contains(item.Rarity.ToString(), StringComparer.OrdinalIgnoreCase))
            return new(null, "needs a " + string.Join(", ", rules.Rarities.OfType<string>().Select(r => r.ToLowerInvariant())) + " item");
        if (!item.Identified) return new(null, "the item is unidentified");
        if (item.Corrupted) return new(null, "the item is corrupted");

        var marks = MarksOf(item).Where(m => item.Mods.Any(x => Same(x, m))).ToList();
        var explicits = item.Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit || rules.Scourge && p.m.Section == ModSection.Scourge).ToList();
        bool IsEmpowered(ItemMod m) => marks.Any(k => Same(m, k)) || PastItsRange(m, mods, own);
        int empowered = explicits.Count(p => IsEmpowered(p.m));

        int percent = rng.Next(rules.Low, rules.High + 1);
        bool reselecting = false;
        if (empowered >= rules.MaxPerItem)
        {
            if (!rules.Reroll) return new(null, $"the item already has {empowered} empowered modifier{(empowered == 1 ? "" : "s")} (at most {rules.MaxPerItem})");
            // Reroll without stacking: one of this orb's modifiers gets a new percent on its values as they were.
            var ours = explicits.Where(p => marks.Any(k => Same(p.m, k))).ToList();
            if (ours.Count == 0) return new(null, "no empowered modifier of this orb to reroll");
            var (m, i) = ours[rng.Next(ours.Count)];
            var mark = marks.First(k => Same(m, k));
            marks.Remove(mark);
            if (!rules.Reselect)
            {
                var values = Scaled(mark.O, percent);
                marks.Add(mark with { V = values });
                return Done(item, i, m, values, marks, $"rerolled to +{percent}%", mods);
            }

            // Restore only on a candidate copy. A refusal must leave both the item and its mark intact.
            var original = m with { Values = mark.O };
            if (empowered > rules.MaxPerItem || ours.Count(p => Same(p.m, mark)) != 1
                || marks.Any(k => Same(m, k)) || !Scalable(original, mods, own) || PastItsRange(original, mods, own))
                return new(null, "cannot safely restore the previous empowered modifier");
            var restored = item.Mods.ToArray();
            restored[i] = original;
            item = item with { Mods = restored };
            // Include the restored modifier in the same pool as a first use, even if it is the only option.
            explicits[explicits.FindIndex(p => p.i == i)] = (original, i);
            reselecting = true;
        }

        var candidates = explicits.Where(p => !IsEmpowered(p.m) && Scalable(p.m, mods, own)).ToList();
        if (candidates.Count == 0) return new(null, "the item has no modifier that can be empowered");
        var (chosen, index) = candidates[rng.Next(candidates.Count)];
        var scaled = Scaled([.. chosen.Values], percent);
        marks.Add(new Mark(chosen.Hash, [.. chosen.Values], scaled));
        return Done(item, index, chosen, scaled, marks, reselecting ? $"rerolled to +{percent}%" : $"+{percent}%", mods);
    }

    static Outcome Done(Item item, int index, ItemMod before, int[] values, List<Mark> marks, string how, ModCatalog mods)
    {
        var changed = item.Mods.ToList();
        changed[index] = before with { Values = values };
        var data = item.ContentData is null ? new Dictionary<string, string>(StringComparer.Ordinal) : new Dictionary<string, string>(item.ContentData, StringComparer.Ordinal);
        data[Key] = JsonSerializer.Serialize(marks.Select(m => new Dictionary<string, object> { ["H"] = m.H, ["O"] = m.O, ["V"] = m.V }).ToArray());
        var after = item with { Mods = changed, ContentData = data };
        return new(after, $"empowered {how}: {ModText.Of(changed[index], mods)}");
    }

    /// <summary>Exciting Items' scaling: every value times (1 + percent), rounded away from zero, and at least one more.</summary>
    public static int[] Scaled(IReadOnlyList<int> values, int percent) => [.. values.Select(v => v == 0 ? 0
        : (int)Math.Clamp(Math.Round(v * (1 + percent / 100.0), MidpointRounding.AwayFromZero) is var x && x == v ? v + Math.Sign(v) : x, int.MinValue, int.MaxValue))];

    public static List<Mark> MarksOf(Item item)
    {
        if (item.ContentData?.GetValueOrDefault(Key) is not { Length: > 0 } json) return [];
        // Keep collectible mod types out of the framework serializer cache.
        try
        {
            var result = new List<Mark>();
            foreach (var row in JsonSerializer.Deserialize<Dictionary<string, JsonElement>?[]>(json) ?? [])
                if (row is not null && row.TryGetValue("H", out var h) && h.ValueKind == JsonValueKind.Number && h.TryGetUInt16(out var hash)
                    && row.TryGetValue("O", out var original) && original.Deserialize<int[]>() is { Length: > 0 } before
                    && row.TryGetValue("V", out var current) && current.Deserialize<int[]>() is { } after && before.Length == after.Length)
                    result.Add(new Mark(hash, before, after));
            return result;
        }
        catch (JsonException) { return []; }
    }

    static bool Same(ItemMod m, Mark k) => m.Hash == k.H && m.Values.SequenceEqual(k.V);

    /// <summary>A value past the modifier's range (the unique's own range on a unique).</summary>
    public static bool PastItsRange(ItemMod m, ModCatalog mods, UniqueCatalog.StatRoll? own)
    {
        // A value that picks something (a seed, a notable) is past any range; such a modifier is never empowered.
        if (mods.ByHash(m.Hash) is not { } mod || !Scalable(m, mods, own)) return false;
        for (int s = 0; s < m.Values.Count && s < mod.Stats.Count; s++)
        {
            var (min, max) = own?.Invoke(mod, m.Section, s) ?? mod.RangeAt(s);
            if (m.Values[s] > Math.Max(min, max) || m.Values[s] < Math.Min(min, max)) return true;
        }
        return false;
    }

    /// <summary>Exciting Items' choice: a modifier with a value, none of which picks something, is a switch, or is a
    /// downside (more of it is worse). A fixed 1 that counts something (<see cref="Countable"/>) is not a switch; a granted skill's
    /// shown level is never scaled.</summary>
    public static bool Scalable(ItemMod m, ModCatalog mods, UniqueCatalog.StatRoll? own)
    {
        if (mods.ByHash(m.Hash) is not { } mod || !m.Values.Any(v => v != 0)) return false;
        for (int s = 0; s < m.Values.Count; s++)
        {
            if (s >= mod.Stats.Count) return false;
            int v = m.Values[s];
            string stat = mod.Stats[s].Name;
            if (PicksSomething(stat)) return false;
            // A skill or support a modifier grants comes from its GrantedEffectsPerLevel rows, not this value: the
            // "level X" is only shown, so empowering it would change nothing (our addition to Exciting Items' rules).
            if (mod.GrantedEffectLevels.Count > 0 && stat.StartsWith("local_display_", StringComparison.Ordinal)) return false;
            if (Math.Abs(v) == 1 && !(v > 0 && Countable.IsMatch(stat)) && (own?.Invoke(mod, m.Section, s) ?? mod.RangeAt(s)) is var (min, max) && min == max) return false;
            if (v != 0 && (v > 0) == LessIsBetter(stat)) return false;
        }
        return true;
    }

    // ---- Exciting Items' stat rules, as it has them ----

    static bool PicksSomething(string stat) => stat.Contains("_index", StringComparison.Ordinal)
        || stat.StartsWith("local_unique_jewel_alternate_tree_", StringComparison.Ordinal)
        || stat.StartsWith("unique_jewel_grants_notable_hash_part_", StringComparison.Ordinal)
        || stat is "local_jewel_variable_ring_radius_value" or "veiled_mod_seed";

    static bool LessIsBetter(string stat) => LowerIsBetter.IsMatch(stat) && !OnEnemies.IsMatch(stat);

    static readonly Regex LowerIsBetter = new(
        @"damage_taken_(from_hits_|over_time_|from_crit_)?\+|_cost_\+|charges_used_\+|requirements?_\+"
        + @"|^(local_)?self_.*(duration|effect)_\+%|(curse|chill|shocked)_effect(iveness)?_on_self_\+%|ailment_on_self_duration_\+%"
        + @"|against_self|^self_.*damage_on_.*skill_use|life_taken_per_minute|reservation_efficiency_-2%_per_1|^-%_of_your",
        RegexOptions.CultureInvariant);

    /// <summary>A fixed 1 that is a count, not a switch (our addition to Exciting Items' rules): gem levels, additional
    /// projectiles, chains, pierces, curses, totems, traps, mines and minions allowed, and maximum charges.</summary>
    static readonly Regex Countable = new(
        @"gem_level_\+|num(ber)?_of_additional_|num_additional_|additional_\w*_allowed$|^base_(total_)?number_of_\w+_allowed$"
        + @"|number_of_targets_to_pierce$|^number_of_chains$|^max_(endurance|frenzy|power)_charges|^maximum_frenzy_power_endurance_charges$"
        + @"|^maximum_\w+_charges_\+",
        RegexOptions.CultureInvariant);

    static readonly Regex OnEnemies = new(@"enem(y|ies).*damage_taken|ailment_types|chilling_areas", RegexOptions.CultureInvariant);
}
